using System.Net.Http.Headers;
using System.Runtime.InteropServices;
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
		bool allowUpdates,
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
					currentInstallation.Capability.IsAvailable,
					allowUpdates,
					forceReinstall,
					report,
					cancellationToken).ConfigureAwait(false);
				if (flatpakResult.Succeeded || currentInstallation.Capability.IsAvailable)
					return flatpakResult;
			}

			if (!currentInstallation.Capability.IsAvailable || usingManagedAppImage)
			{
				return await EnsureManagedAppImageAsync(
					currentInstallation.Capability.IsAvailable,
					allowUpdates,
					forceReinstall,
					report,
					cancellationToken).ConfigureAwait(false);
			}

			return OperationResult<string>.Success("Mocktail is ready");
		}
		finally
		{
			UpdateGate.Release();
		}
	}

	private async Task<OperationResult<string>> EnsureFlatpakAsync(
		bool alreadyAvailable,
		bool allowUpdates,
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
			if (!allowUpdates && !forceReinstall)
				return OperationResult<string>.Success("Mocktail is already installed from the official repository");

			report?.Invoke(forceReinstall ? "Updating Mocktail" : "Checking for Mocktail updates");
			OperationResult updated = forceReinstall
				? await InstallOfficialFlatpakAsync(reinstall: true, cancellationToken).ConfigureAwait(false)
				: await RunFlatpakAsync(
					["update", "--user", "--assumeyes", "--noninteractive", ApplicationId],
					"MocktailUpdateFailed",
					"Mocktail could not be updated",
					cancellationToken).ConfigureAwait(false);

			if (!updated.Succeeded)
			{
				return OperationResult<string>.Success(
					"Mocktail update check skipped, continuing with the installed build: " + (updated.Failure?.Message ?? "unknown error"));
			}

			(_, _, string? updatedCommit) = await QueryFlatpakInfoAsync(userOnly: true, cancellationToken).ConfigureAwait(false);
			return OperationResult<string>.Success(
				!string.IsNullOrWhiteSpace(updatedCommit) && !string.Equals(updatedCommit, userCommit, StringComparison.Ordinal)
					? "Updated Mocktail from the official Flatpak repository"
					: "Mocktail is up to date");
		}

		if (userFromFlathub || onlySystemInstalled)
		{
			if (!allowUpdates && !forceReinstall)
				return OperationResult<string>.Success("Using the installed Mocktail Flatpak");

			report?.Invoke("Updating Mocktail from the official repository");
			OperationResult upgraded = await InstallOfficialFlatpakAsync(reinstall: userFromFlathub, cancellationToken).ConfigureAwait(false);
			if (upgraded.Succeeded)
			{
				string source = IsFlathubOrigin(anyOrigin) ? "Flathub" : "the previous installation";
				return OperationResult<string>.Success("Upgraded Mocktail from " + source + " to the official repository");
			}

			return OperationResult<string>.Success(
				"Mocktail could not be upgraded right now, continuing with the installed build: " + (upgraded.Failure?.Message ?? "unknown error"));
		}

		report?.Invoke("Installing Mocktail, this can take a while");
		OperationResult installed = await InstallOfficialFlatpakAsync(reinstall: false, cancellationToken).ConfigureAwait(false);
		if (installed.Succeeded)
			return OperationResult<string>.Success("Installed Mocktail from the official Flatpak repository");

		return alreadyAvailable
			? OperationResult<string>.Success("Continuing with the installed Mocktail")
			: OperationResult<string>.Fail(
				installed.Failure?.Code ?? "MocktailInstallFailed",
				installed.Failure?.Message ?? "Mocktail could not be installed",
				installed.Failure?.State ?? CapabilityState.RequiresExternalRuntime);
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
		if (!userInstalled || !IsFlathubOrigin(userOrigin))
			return result;

		OperationResult removed = await RunFlatpakAsync(
			["uninstall", "--user", "--assumeyes", "--noninteractive", ApplicationId],
			"MocktailUninstallFailed",
			"The previous Mocktail Flatpak could not be replaced",
			cancellationToken).ConfigureAwait(false);
		if (!removed.Succeeded)
			return result;

		return await RunFlatpakAsync(
			["install", "--user", "--assumeyes", "--noninteractive", "--from", "--or-update", OfficialReferenceUrl],
			"MocktailInstallFailed",
			"Mocktail could not be installed",
			cancellationToken).ConfigureAwait(false);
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
		bool allowUpdates,
		bool forceReinstall,
		Action<string>? report,
		CancellationToken cancellationToken)
	{
		bool hasFile = File.Exists(ManagedExecutablePath);
		if (hasFile && !allowUpdates && !forceReinstall)
			return OperationResult<string>.Success("Using the installed Mocktail AppImage");

		report?.Invoke(hasFile ? "Checking for Mocktail updates" : "Downloading Mocktail");
		try
		{
			string assetName = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
				? "mocktail-nightly-aarch64.AppImage"
				: "mocktail-nightly.AppImage";

			using HttpRequestMessage request = new(HttpMethod.Get, ContinuousReleaseApiUrl);
			using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
			{
				return hasFile || alreadyAvailable
					? OperationResult<string>.Success("Mocktail update check failed, continuing with the installed build")
					: OperationResult<string>.Fail("MocktailReleaseUnavailable", "The latest Mocktail release could not be checked");
			}

			using Stream jsonStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			using JsonDocument document = await JsonDocument.ParseAsync(jsonStream, cancellationToken: cancellationToken).ConfigureAwait(false);
			string? downloadUrl = null;
			string? stamp = null;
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

			report?.Invoke(hasFile ? "Updating Mocktail" : "Downloading Mocktail");
			Directory.CreateDirectory(ManagedRoot);
			string tempPath = ManagedExecutablePath + ".part";
			try
			{
				using HttpResponseMessage download = await Http.GetAsync(parsedUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
				download.EnsureSuccessStatusCode();
				await using (Stream source = await download.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
				await using (FileStream destination = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
				{
					await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
				}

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

		OperationResult<ProcessExecution> result = await _processes.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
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
