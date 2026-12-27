using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Voidstrap.Platform.Linux;

public sealed class LinuxMocktailInstaller
{
	private const string ApplicationId = LinuxMocktailRuntimeProvider.ApplicationId;
	private const string FlathubRemoteName = "flathub";
	private const string FlathubRemoteUrl = "https://dl.flathub.org/repo/flathub.flatpakrepo";
	private const string OfficialReferenceUrl = "https://mocktail.bigrat.space/mocktail.flatpakref";
	private const string ContinuousReleaseApiUrl = "https://api.github.com/repos/komaruworld/mocktail/releases/tags/continuous";
	private const string ManagedFileName = "mocktail.AppImage";
	private const string VersionStampFileName = "version";
	private const string DigestPrefix = "sha256:";
	private static readonly TimeSpan UpdateCheckTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(60);
	private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(30);
	private static readonly HttpClient Http = CreateHttpClient();
	private static readonly SemaphoreSlim UpdateGate = new(1, 1);

	private readonly IProcessService _processes;

	public LinuxMocktailInstaller(IProcessService processes)
	{
		_processes = processes ?? throw new ArgumentNullException(nameof(processes));
	}

	public static string ManagedRoot
	{
		get
		{
			string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
			if (string.IsNullOrWhiteSpace(dataHome) || !Path.IsPathRooted(dataHome))
				dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
			return Path.Combine(dataHome, "voidstrap", "mocktail");
		}
	}

	public static string ManagedExecutablePath => Path.Combine(ManagedRoot, ManagedFileName);

	private static string VersionStampPath => Path.Combine(ManagedRoot, VersionStampFileName);

	public static bool IsManagedExecutable(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return false;
		try
		{
			return string.Equals(Path.GetFullPath(path), Path.GetFullPath(ManagedExecutablePath), StringComparison.Ordinal);
		}
		catch (Exception)
		{
			return false;
		}
	}

	public async Task<OperationResult<string>> EnsureReadyAsync(
		RuntimeInstallation currentInstallation,
		bool forceReinstall,
		Action<string>? report = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(currentInstallation);
		cancellationToken.ThrowIfCancellationRequested();

		if (!LinuxMocktailRuntimeProvider.IsSupportedHost)
			return OperationResult<string>.Fail("MocktailUnsupported", "Mocktail requires Linux x86_64 or ARM64", CapabilityState.Unavailable);

		bool hasCustomExecutable = currentInstallation.Capability.IsAvailable
			&& !string.Equals(currentInstallation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal)
			&& !IsManagedExecutable(currentInstallation.Location);
		if (hasCustomExecutable)
			return OperationResult<string>.Success("Using the configured Mocktail executable");

		await UpdateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			bool flatpakAvailable = LinuxFlatpakHost.TryCreateCommand(_processes, [], out _);
			bool usingManagedAppImage = currentInstallation.Capability.IsAvailable && IsManagedExecutable(currentInstallation.Location);

			if (flatpakAvailable && !usingManagedAppImage)
			{
				OperationResult<string> flatpakResult = await EnsureFlatpakAsync(
					forceReinstall,
					report,
					cancellationToken).ConfigureAwait(false);
				if (flatpakResult.Succeeded)
					return flatpakResult;
			}

			return await EnsureManagedAppImageAsync(
				usingManagedAppImage,
				forceReinstall,
				report,
				cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			UpdateGate.Release();
		}
	}

	private async Task<OperationResult<string>> EnsureFlatpakAsync(
		bool forceReinstall,
		Action<string>? report,
		CancellationToken cancellationToken)
	{
		(bool userInstalled, string? userOrigin, string? userCommit) = await QueryFlatpakInfoAsync(userOnly: true, cancellationToken).ConfigureAwait(false);
		(bool anyInstalled, string? anyOrigin, _) = userInstalled
			? (true, userOrigin, userCommit)
			: await QueryFlatpakInfoAsync(userOnly: false, cancellationToken).ConfigureAwait(false);

		bool userFromFlathub = userInstalled && IsFlathubOrigin(userOrigin);
		bool onlySystemInstalled = !userInstalled && anyInstalled;

		if (userInstalled && !userFromFlathub)
		{
			report?.Invoke(forceReinstall ? "Updating Mocktail" : "Checking for Mocktail updates");
			if (!forceReinstall)
			{
				string? latestCommit = await QueryLatestCommitAsync(userOrigin, cancellationToken).ConfigureAwait(false);
				if (latestCommit is null)
					return OperationResult<string>.Success("Mocktail update check did not answer, continuing with the installed build");
				if (string.Equals(latestCommit, userCommit, StringComparison.Ordinal))
					return OperationResult<string>.Success("Mocktail is up to date");
				report?.Invoke("Updating Mocktail");
			}

			OperationResult updated = forceReinstall
				? await InstallOfficialFlatpakAsync(reinstall: true, cancellationToken).ConfigureAwait(false)
				: await RunFlatpakAsync(
					["update", "--user", "--assumeyes", "--noninteractive", ApplicationId],
					"MocktailUpdateFailed",
					"Mocktail could not be updated",
					cancellationToken).ConfigureAwait(false);

			if (!updated.Succeeded)
				return await ContinueWithInstalledAsync(updated.Failure, cancellationToken).ConfigureAwait(false);

			(_, _, string? updatedCommit) = await QueryFlatpakInfoAsync(userOnly: true, cancellationToken).ConfigureAwait(false);
			return OperationResult<string>.Success(
				!string.IsNullOrWhiteSpace(updatedCommit) && !string.Equals(updatedCommit, userCommit, StringComparison.Ordinal)
					? "Updated Mocktail from the official Flatpak repository"
					: "Mocktail is up to date");
		}

		if (userFromFlathub || onlySystemInstalled)
		{
			report?.Invoke("Updating Mocktail from the official repository");
			OperationResult upgraded = await InstallOfficialFlatpakAsync(reinstall: userFromFlathub, cancellationToken).ConfigureAwait(false);
			if (upgraded.Succeeded)
			{
				string source = IsFlathubOrigin(anyOrigin) ? "Flathub" : "the previous installation";
				return OperationResult<string>.Success("Upgraded Mocktail from " + source + " to the official repository");
			}

			return await ContinueWithInstalledAsync(upgraded.Failure, cancellationToken).ConfigureAwait(false);
		}

		report?.Invoke("Installing Mocktail, this can take a while");
		OperationResult installed = await InstallOfficialFlatpakAsync(reinstall: false, cancellationToken).ConfigureAwait(false);
		if (installed.Succeeded)
			return OperationResult<string>.Success("Installed Mocktail from the official Flatpak repository");

		return FailInstall(installed.Failure);
	}

	private static OperationResult<string> FailInstall(OperationFailure? failure) => OperationResult<string>.Fail(
		failure?.Code ?? "MocktailInstallFailed",
		failure?.Message ?? "Mocktail could not be installed",
		failure?.State ?? CapabilityState.RequiresExternalRuntime);

	private async Task<OperationResult<string>> ContinueWithInstalledAsync(OperationFailure? failure, CancellationToken cancellationToken)
	{
		(bool installed, _, _) = await QueryFlatpakInfoAsync(userOnly: false, cancellationToken).ConfigureAwait(false);
		return installed
			? OperationResult<string>.Success(
				"Mocktail could not be updated right now, continuing with the installed build: " + (failure?.Message ?? "unknown error"))
			: FailInstall(failure);
	}

	private async Task<string?> QueryLatestCommitAsync(string? origin, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(origin)
			|| !LinuxFlatpakHost.TryCreateCommand(_processes, ["remote-info", "--user", "--show-commit", origin, ApplicationId], out ProcessCommand command))
			return null;

		OperationResult<ProcessExecution>? result = await ExecuteWithTimeoutAsync(command, UpdateCheckTimeout, cancellationToken).ConfigureAwait(false);
		if (result is not { Succeeded: true, Value: { ExitCode: 0 } execution })
			return null;
		string commit = execution.StandardOutput.Trim();
		return commit.Length > 0 ? commit : null;
	}

	private async Task<OperationResult<ProcessExecution>?> ExecuteWithTimeoutAsync(ProcessCommand command, TimeSpan limit, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(limit);
		try
		{
			OperationResult<ProcessExecution> result = await _processes.ExecuteAsync(command, timeout.Token).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			return timeout.IsCancellationRequested && !result.Succeeded ? null : result;
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return null;
		}
	}

	private static async Task<bool> IsOfficialSourceReachableAsync(CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(UpdateCheckTimeout);
		try
		{
			using HttpResponseMessage response = await Http.GetAsync(OfficialReferenceUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
			return response.IsSuccessStatusCode;
		}
		catch (Exception) when (!cancellationToken.IsCancellationRequested)
		{
			return false;
		}
	}

	private async Task<OperationResult> InstallOfficialFlatpakAsync(bool reinstall, CancellationToken cancellationToken)
	{
		_ = await RunFlatpakAsync(
			["remote-add", "--if-not-exists", "--user", FlathubRemoteName, FlathubRemoteUrl],
			"FlathubRemoteFailed",
			"The Flathub repository could not be added",
			cancellationToken).ConfigureAwait(false);

		List<string> arguments = ["install", "--user", "--assumeyes", "--noninteractive", "--from"];
		arguments.Add(reinstall ? "--reinstall" : "--or-update");
		arguments.Add(OfficialReferenceUrl);
		OperationResult result = await RunFlatpakAsync(arguments, "MocktailInstallFailed", "Mocktail could not be installed", cancellationToken).ConfigureAwait(false);
		if (result.Succeeded || !reinstall)
			return result;

		(bool userInstalled, string? userOrigin, _) = await QueryFlatpakInfoAsync(userOnly: true, cancellationToken).ConfigureAwait(false);
		if (!userInstalled || !IsFlathubOrigin(userOrigin) || !await IsOfficialSourceReachableAsync(cancellationToken).ConfigureAwait(false))
			return result;

		OperationResult removed = await RunFlatpakAsync(
			["uninstall", "--user", "--assumeyes", "--noninteractive", ApplicationId],
			"MocktailUninstallFailed",
			"The previous Mocktail Flatpak could not be replaced",
			cancellationToken).ConfigureAwait(false);
		if (!removed.Succeeded)
			return result;

		OperationResult replaced = await RunFlatpakAsync(
			["install", "--user", "--assumeyes", "--noninteractive", "--from", "--or-update", OfficialReferenceUrl],
			"MocktailInstallFailed",
			"Mocktail could not be installed",
			cancellationToken).ConfigureAwait(false);
		if (!replaced.Succeeded)
		{
			_ = await RunFlatpakAsync(
				["install", "--user", "--assumeyes", "--noninteractive", FlathubRemoteName, ApplicationId],
				"MocktailRestoreFailed",
				"The previous Mocktail Flatpak could not be restored",
				cancellationToken).ConfigureAwait(false);
		}
		return replaced;
	}

	private async Task<(bool Installed, string? Origin, string? Commit)> QueryFlatpakInfoAsync(bool userOnly, CancellationToken cancellationToken)
	{
		IReadOnlyList<string> arguments = userOnly ? ["info", "--user", ApplicationId] : ["info", ApplicationId];
		if (!LinuxFlatpakHost.TryCreateCommand(_processes, arguments, out ProcessCommand command))
			return (false, null, null);

		OperationResult<ProcessExecution> result = await _processes.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null || result.Value.ExitCode != 0)
			return (false, null, null);

		string output = result.Value.StandardOutput;
		return (true, FlatpakApplicationInfo.ParseField(output, "Origin"), FlatpakApplicationInfo.ParseField(output, "Commit"));
	}

	private static bool IsFlathubOrigin(string? origin) =>
		string.Equals(origin?.Trim(), FlathubRemoteName, StringComparison.OrdinalIgnoreCase);

	private async Task<OperationResult<string>> EnsureManagedAppImageAsync(
		bool alreadyAvailable,
		bool forceReinstall,
		Action<string>? report,
		CancellationToken cancellationToken)
	{
		bool hasFile = File.Exists(ManagedExecutablePath);
		report?.Invoke(hasFile ? "Checking for Mocktail updates" : "Downloading Mocktail");
		try
		{
			string assetName = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
				? "mocktail-nightly-aarch64.AppImage"
				: "mocktail-nightly.AppImage";

			using CancellationTokenSource checkTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			checkTimeout.CancelAfter(UpdateCheckTimeout);
			using HttpResponseMessage response = await Http.GetAsync(ContinuousReleaseApiUrl, HttpCompletionOption.ResponseHeadersRead, checkTimeout.Token).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
			{
				return hasFile || alreadyAvailable
					? OperationResult<string>.Success("Mocktail update check failed, continuing with the installed build")
					: OperationResult<string>.Fail("MocktailReleaseUnavailable", "The latest Mocktail release could not be checked");
			}

			using Stream jsonStream = await response.Content.ReadAsStreamAsync(checkTimeout.Token).ConfigureAwait(false);
			using JsonDocument document = await JsonDocument.ParseAsync(jsonStream, cancellationToken: checkTimeout.Token).ConfigureAwait(false);
			string? downloadUrl = null;
			string? stamp = null;
			string? digest = null;
			if (document.RootElement.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement asset in assets.EnumerateArray())
				{
					string? name = asset.TryGetProperty("name", out JsonElement nameElement) ? nameElement.GetString() : null;
					if (!string.Equals(name, assetName, StringComparison.Ordinal))
						continue;
					downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement urlElement) ? urlElement.GetString() : null;
					string updated = asset.TryGetProperty("updated_at", out JsonElement updatedElement) ? updatedElement.GetString() ?? string.Empty : string.Empty;
					string id = asset.TryGetProperty("id", out JsonElement idElement) ? idElement.ToString() : string.Empty;
					stamp = updated + "|" + id;
					digest = asset.TryGetProperty("digest", out JsonElement digestElement) ? digestElement.GetString() : null;
					break;
				}
			}

			if (string.IsNullOrWhiteSpace(downloadUrl) || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? parsedUri)
				|| !string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
			{
				return hasFile || alreadyAvailable
					? OperationResult<string>.Success("Mocktail update asset was not found, continuing with the installed build")
					: OperationResult<string>.Fail("MocktailAssetMissing", "No Mocktail AppImage was found for this architecture");
			}

			string? installedStamp = hasFile && File.Exists(VersionStampPath)
				? (await File.ReadAllTextAsync(VersionStampPath, cancellationToken).ConfigureAwait(false)).Trim()
				: null;
			if (hasFile && !forceReinstall && !string.IsNullOrWhiteSpace(stamp) && string.Equals(installedStamp, stamp, StringComparison.Ordinal))
				return OperationResult<string>.Success("Mocktail AppImage is up to date");

			if (digest?.StartsWith(DigestPrefix, StringComparison.OrdinalIgnoreCase) != true)
			{
				return hasFile || alreadyAvailable
					? OperationResult<string>.Success("The Mocktail update has no checksum to verify, continuing with the installed build")
					: OperationResult<string>.Fail("MocktailChecksumMissing", "The Mocktail download has no checksum to verify");
			}

			report?.Invoke(hasFile ? "Updating Mocktail" : "Downloading Mocktail");
			Directory.CreateDirectory(ManagedRoot);
			string tempPath = ManagedExecutablePath + ".part";
			try
			{
				using CancellationTokenSource stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				stall.CancelAfter(DownloadStallTimeout);
				using HttpResponseMessage download = await Http.GetAsync(parsedUri, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
				download.EnsureSuccessStatusCode();
				using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
				await using (Stream source = await download.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
				await using (FileStream destination = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
				{
					byte[] buffer = new byte[81920];
					int count;
					while ((count = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
					{
						stall.CancelAfter(DownloadStallTimeout);
						hash.AppendData(buffer, 0, count);
						await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
					}
				}

				if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), digest[DigestPrefix.Length..], StringComparison.OrdinalIgnoreCase))
					throw new InvalidDataException("the download did not match its published checksum");

				if (OperatingSystem.IsLinux())
				{
					File.SetUnixFileMode(
						tempPath,
						UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
							| UnixFileMode.GroupRead | UnixFileMode.GroupExecute
							| UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
				}

				File.Move(tempPath, ManagedExecutablePath, overwrite: true);
				if (!string.IsNullOrWhiteSpace(stamp))
					await File.WriteAllTextAsync(VersionStampPath, stamp, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				try
				{
					if (File.Exists(tempPath))
						File.Delete(tempPath);
				}
				catch (IOException)
				{
				}
			}

			return OperationResult<string>.Success(hasFile ? "Updated Mocktail AppImage" : "Downloaded Mocktail AppImage");
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return hasFile || alreadyAvailable
				? OperationResult<string>.Success("Mocktail update failed, continuing with the installed build: " + ex.Message)
				: OperationResult<string>.Fail("MocktailDownloadFailed", "Mocktail could not be downloaded: " + ex.Message);
		}
	}

	private async Task<OperationResult> RunFlatpakAsync(
		IReadOnlyList<string> arguments,
		string failureCode,
		string failureMessage,
		CancellationToken cancellationToken)
	{
		if (!LinuxFlatpakHost.TryCreateCommand(_processes, arguments, out ProcessCommand command))
			return OperationResult.Fail("FlatpakMissing", "Flatpak is not installed", CapabilityState.RequiresExternalRuntime);

		OperationResult<ProcessExecution>? result = await ExecuteWithTimeoutAsync(command, InstallTimeout, cancellationToken).ConfigureAwait(false);
		if (result is null)
			return OperationResult.Fail(failureCode, failureMessage + ": Flatpak took too long to answer");
		if (!result.Succeeded || result.Value is null)
		{
			return result.Failure is null
				? OperationResult.Fail(failureCode, failureMessage)
				: OperationResult.Fail(failureCode, failureMessage + ": " + result.Failure.Message, result.Failure.State);
		}

		if (result.Value.ExitCode != 0)
		{
			string detail = string.IsNullOrWhiteSpace(result.Value.StandardError)
				? result.Value.StandardOutput
				: result.Value.StandardError;
			return string.IsNullOrWhiteSpace(detail)
				? OperationResult.Fail(failureCode, failureMessage)
				: OperationResult.Fail(failureCode, failureMessage + ": " + detail.Trim());
		}

		return OperationResult.Success();
	}

	private static HttpClient CreateHttpClient()
	{
		HttpClient client = new() { Timeout = TimeSpan.FromMinutes(10) };
		client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Voidstrap", "2.0"));
		client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
		return client;
	}
}
