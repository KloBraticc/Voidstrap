using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public enum RosemaryApplication
{
	Player,
	Studio
}

public sealed record RosemaryRobloxOptions(string? Channel = null, bool ForceReinstall = false);

public static partial class LinuxRosemary
{
	public const string ProjectUrl = "https://github.com/microlift/rosemary";

	private const string LatestReleaseUrl = "https://api.github.com/repos/microlift/rosemary/releases/latest";
	private const string DownloadPrefix = "https://github.com/microlift/rosemary/releases/download/";
	private const string VersionFileName = "version";
	private const string RetiredPrefix = ".retired-";
	private const int MaximumReasonLength = 300;
	private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan StartupObservation = TimeSpan.FromSeconds(10);

	private static readonly string[] CdnHosts = ["https://setup.rbxcdn.com", "https://setup-aws.rbxcdn.com", "https://setup-ak.rbxcdn.com"];
	private static readonly string[] ClientSettingsHosts = ["https://clientsettingscdn.roblox.com", "https://clientsettings.roblox.com"];

	private static readonly HttpClient Http = CreateClient();
	private static readonly SemaphoreSlim RuntimeGate = new(1, 1);
	private static readonly SemaphoreSlim RobloxGate = new(1, 1);
	private static readonly object CookieStoreGate = new();
	private static volatile string? _runtimeActivity;
	private static volatile string? _robloxActivity;

	private static async Task EnterAsync(SemaphoreSlim gate, Func<string?> activity, string waiting, Action<string>? status, CancellationToken cancellationToken)
	{
		if (gate.Wait(0))
			return;
		string? shown = null;
		while (!await gate.WaitAsync(250, cancellationToken).ConfigureAwait(false))
		{
			string message = activity() ?? waiting;
			if (message == shown)
				continue;
			shown = message;
			status?.Invoke(message);
		}
	}

	public static bool IsSupportedHost => RuntimeInformation.OSArchitecture == Architecture.X64 && HostSystem.UsesLinuxHost;

	private const string NativeExecutableName = "rosemary";

	private static string? FindNativeExecutable()
	{
		string bundled = Path.Combine(AppContext.BaseDirectory, NativeExecutableName, NativeExecutableName);
		if (File.Exists(bundled))
			return bundled;
		foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			string candidate = Path.Combine(directory, NativeExecutableName);
			if (Path.IsPathRooted(candidate) && File.Exists(candidate))
				return candidate;
		}
		return null;
	}

	public static string Root
	{
		get
		{
			string? data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
			if (string.IsNullOrWhiteSpace(data) || !Path.IsPathRooted(data))
				data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
			return Path.Combine(data, "voidstrap", "rosemary");
		}
	}

	public static string RuntimeRoot => Path.Combine(Root, "runtime");

	public static string PrefixPath => Path.Combine(Root, "prefix");

	public static string ApplicationsRoot => Path.Combine(Root, "apps");

	private static string PrefixHome => Path.Combine(PrefixPath, "root", "Users", string.IsNullOrWhiteSpace(Environment.UserName) ? "user" : Environment.UserName);

	private static string HostHome => Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home
		? home
		: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

	public static bool UsesHostHome => Environment.GetEnvironmentVariable("ROSEMARY_PREFIX_HOME") == "host"
		&& !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HOME"));

	public static string GuestHome => UsesHostHome ? HostHome : PrefixHome;

	public static string GuestRobloxRoot => Path.Combine(GuestHome, "Library", "Roblox");

	public static string GuestLogs => Path.Combine(GuestHome, "Library", "Logs", "Roblox");

	public static string GuestCookieStore => UsesHostHome ? HostCookieStore : PrefixCookieStore;

	public static string HostCookieStore => CookieStorePath(HostHome);

	public static string PrefixCookieStore => CookieStorePath(PrefixHome);

	private static string CookieStorePath(string home) => Path.Combine(home, "Library", "Cookies", "com.roblox.RobloxPlayer.cookies.tsv");

	public static string? ReadCookie(string name, string domain)
		=> ReadCookie(GuestCookieStore, name, domain);

	public static string? ReadHostCookie(string name, string domain)
		=> ReadCookie(HostCookieStore, name, domain);

	public static string? ReadPrefixCookie(string name, string domain)
		=> ReadCookie(PrefixCookieStore, name, domain);

	private static string? ReadCookie(string path, string name, string domain)
	{
		try
		{
			string? requestedDomain = domain?.TrimStart('.');
			if (string.IsNullOrWhiteSpace(requestedDomain) || !File.Exists(path))
				return null;
			long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			string? rootCookie = null;
			string? scopedCookie = null;
			foreach (string line in File.ReadLines(path))
			{
				string[] fields = line.Split('\t');
				if (!MatchesCookie(fields, name, requestedDomain)
					|| fields.Length < 6
					|| fields[1].Length == 0
					|| !TryReadCookieExpiry(fields[5], out long expiration)
					|| expiration <= now)
					continue;
				if (IsRootCookie(fields, requestedDomain))
					rootCookie = fields[1];
				else
					scopedCookie = fields[1];
			}
			return rootCookie ?? scopedCookie;
		}
		catch (IOException)
		{
			return null;
		}
		catch (UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static bool MatchesCookie(string[] fields, string name, string domain)
	{
		if (fields.Length < 3 || !string.Equals(fields[0], name, StringComparison.Ordinal))
			return false;
		string host = fields[2].TrimStart('.');
		return string.Equals(host, domain, StringComparison.OrdinalIgnoreCase)
			|| host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsRootCookie(string[] fields, string domain) =>
		string.Equals(fields[2].TrimStart('.'), domain, StringComparison.OrdinalIgnoreCase) && fields[3] is "" or "/";

	private static bool TryReadCookieExpiry(string value, out long expiry) =>
		long.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out expiry);

	public static bool WriteCookie(string name, string domain, string? value)
		=> WriteCookie(GuestCookieStore, name, domain, value);

	public static bool WriteHostCookie(string name, string domain, string? value)
		=> WriteCookie(HostCookieStore, name, domain, value);

	public static bool WritePrefixCookie(string name, string domain, string? value)
		=> WriteCookie(PrefixCookieStore, name, domain, value);

	private static bool WriteCookie(string path, string name, string domain, string? value)
	{
		string? requestedDomain = domain?.TrimStart('.');
		if (OperatingSystem.IsWindows()
			|| string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['\t', '\r', '\n']) >= 0
			|| string.IsNullOrWhiteSpace(requestedDomain) || requestedDomain.IndexOfAny(['\t', '\r', '\n']) >= 0
			|| value is not null && (value.Length == 0 || value.IndexOfAny(['\t', '\r', '\n']) >= 0))
			return false;

		lock (CookieStoreGate)
		{
			string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try
			{
				string[] lines = File.Exists(path) ? File.ReadAllLines(path) : [];
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				DateTimeOffset now = DateTimeOffset.UtcNow;
				long nowSeconds = now.ToUnixTimeSeconds();
				string expiration = now.AddYears(1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
				using (FileStream stream = new(temporary, new FileStreamOptions
				{
					Mode = FileMode.CreateNew,
					Access = FileAccess.Write,
					Share = FileShare.None,
					UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
				}))
				using (StreamWriter writer = new(stream))
				{
					bool written = false;
					foreach (string line in lines)
					{
						string[] fields = line.Split('\t');
						if (!MatchesCookie(fields, name, requestedDomain))
						{
							writer.WriteLine(line);
							continue;
						}

						if (value == null || written || fields.Length < 6 || !IsRootCookie(fields, requestedDomain))
							continue;
						fields[1] = value;
						fields[4] = "1";
						if (!TryReadCookieExpiry(fields[5], out long existingExpiry) || existingExpiry <= nowSeconds)
							fields[5] = expiration;
						writer.WriteLine(string.Join('\t', fields));
						written = true;
					}

					if (value != null && !written)
						writer.WriteLine(string.Join('\t', name, value, "." + requestedDomain, "/", "1", expiration));
					writer.Flush();
					stream.Flush(true);
				}

				File.Move(temporary, path, true);
				return string.Equals(ReadCookie(path, name, requestedDomain), value, StringComparison.Ordinal);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return false;
			}
			finally
			{
				try
				{
					if (File.Exists(temporary))
						File.Delete(temporary);
				}
				catch (IOException) { }
			}
		}
	}

	public static string ApplicationPath(RosemaryApplication application) =>
		Path.Combine(ApplicationsRoot, application == RosemaryApplication.Player ? "Roblox.app" : "RobloxStudio.app");

	public static string? InstalledRuntimeVersion => HostSystem.IsFreeBSD
		? FindInstalledRuntime().Version ?? NativeVersion.Value
		: FindInstalledRuntime().Version;

	private static readonly Lazy<string?> NativeVersion = new(ReadNativeVersion);

	private static string? ReadNativeVersion()
	{
		string? executable = FindNativeExecutable();
		if (executable == null)
			return null;
		try
		{
			ProcessStartInfo info = new(executable) { UseShellExecute = false, RedirectStandardOutput = true };
			info.ArgumentList.Add("--version");
			using Process? process = Process.Start(info);
			if (process == null)
				return NativeExecutableName;
			Task<string> reading = process.StandardOutput.ReadToEndAsync();
			if (!process.WaitForExit(3000))
				process.Kill(true);
			string output = reading.Wait(1000) ? reading.Result : "";
			string firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
			string? version = firstLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
			return string.IsNullOrWhiteSpace(version) ? NativeExecutableName : version;
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
		{
			return NativeExecutableName;
		}
	}

	private static (string? Version, string? Executable) FindInstalledRuntime()
	{
		string root = RuntimeRoot;
		string? version = ReadText(Path.Combine(root, VersionFileName));
		if (version != null && FindRuntimeExecutable(root, version) is { } current)
			return (version, current);
		if (!Directory.Exists(root))
			return (null, null);

		try
		{
			string? newest = null;
			Version? newestVersion = null;
			string? executable = null;
			foreach (string directory in Directory.EnumerateDirectories(root))
			{
				string candidate = Path.GetFileName(directory);
				if (Version.TryParse(candidate, out Version? parsed)
					&& (newestVersion == null || parsed > newestVersion)
					&& FindRuntimeExecutable(root, candidate) is { } path)
				{
					newest = candidate;
					newestVersion = parsed;
					executable = path;
				}
			}
			return (newest, executable);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return (null, null);
		}
	}

	private static string? FindRuntimeExecutable(string root, string version)
	{
		if (!VersionPattern().IsMatch(version))
			return null;
		if (HostSystem.IsFreeBSD)
		{
			string directory = Path.Combine(root, version);
			string[] candidates = [Path.Combine(directory, "bin", NativeExecutableName), Path.Combine(directory, NativeExecutableName)];
			foreach (string candidate in candidates)
			{
				if (IsExecutable(candidate))
					return candidate;
			}
			return null;
		}
		string path = Path.Combine(root, version, "AppRun");
		return IsExecutable(path) ? path : null;
	}

	private static bool IsExecutable(string path)
	{
		try
		{
			return File.Exists(path)
				&& (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	public static string? RuntimeExecutable => HostSystem.IsFreeBSD
		? FindInstalledRuntime().Executable ?? FindNativeExecutable()
		: FindInstalledRuntime().Executable;

	public static bool IsRuntimeInstalled => RuntimeExecutable != null;

	public static bool IsApplicationInstalled(RosemaryApplication application) =>
		IsApplicationBundle(ApplicationPath(application), application);

	public static async Task<bool> HasUpdateAsync(RosemaryApplication application, string? channel, CancellationToken cancellationToken = default)
	{
		if (!IsApplicationInstalled(application))
			return false;
		if (!HostSystem.IsFreeBSD && FindInstalledRuntime().Version is string runtimeVersion)
		{
			RuntimeRelease runtime = await GetLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
			if (!string.Equals(runtimeVersion, runtime.Version, StringComparison.Ordinal))
				return true;
		}
		(string version, string upload, _) = await GetLatestRobloxAsync(
			application == RosemaryApplication.Player ? "MacPlayer" : "MacStudio",
			channel,
			cancellationToken
		).ConfigureAwait(false);
		return !string.Equals(ReadRobloxStamp(ApplicationPath(application)), version + "|" + upload, StringComparison.Ordinal);
	}

	public static string? InstalledRobloxVersion(RosemaryApplication application) =>
		ReadRobloxStamp(ApplicationPath(application))?.Split('|')[0];

	private const string RobloxVersionFileName = ".voidstrap-version";

	private static string? ReadRobloxStamp(string bundle) =>
		ReadText(Path.Combine(bundle, RobloxVersionFileName)) ?? ReadText(bundle + ".version");

	private static bool IsApplicationBundle(string path, RosemaryApplication application)
	{
		if (!File.Exists(Path.Combine(path, "Contents", "Info.plist")))
			return false;
		string executables = Path.Combine(path, "Contents", "MacOS");
		return application == RosemaryApplication.Player
			? File.Exists(Path.Combine(executables, "RobloxPlayer"))
			: File.Exists(Path.Combine(executables, "RobloxStudio")) || File.Exists(Path.Combine(executables, "RobloxStudioBeta"));
	}

	public static IReadOnlyList<string> LogDirectories()
	{
		List<string> found = [];
		if (UsesHostHome && Directory.Exists(GuestLogs))
			found.Add(GuestLogs);
		string users = Path.Combine(PrefixPath, "root", "Users");
		try
		{
			if (Directory.Exists(users))
			{
				foreach (string user in Directory.EnumerateDirectories(users))
				{
					string logs = Path.Combine(user, "Library", "Logs", "Roblox");
					if (Directory.Exists(logs))
						found.Add(logs);
				}
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		return found;
	}

	public static async Task<OperationResult<string>> EnsureRuntimeAsync(Action<string>? status, CancellationToken cancellationToken = default)
	{
		if (!IsSupportedHost)
			return OperationResult<string>.Fail("RosemaryUnsupported", "Rosemary only runs on x86_64 Linux and FreeBSD, this machine is " + RuntimeInformation.OSArchitecture);
		await EnterAsync(RuntimeGate, () => _runtimeActivity, "Waiting for the Rosemary update running in the background", status, cancellationToken).ConfigureAwait(false);
		Action<string> report = message =>
		{
			_runtimeActivity = message;
			status?.Invoke(message);
		};
		try
		{
			(string? installedVersion, string? installed) = FindInstalledRuntime();
			if (HostSystem.IsFreeBSD && installed == null)
			{
				installed = FindNativeExecutable();
				installedVersion = installed != null ? NativeVersion.Value : null;
			}
			report("Checking for Rosemary updates");
			RuntimeRelease latest;
			try
			{
				latest = await GetLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				return installed != null
					? OperationResult<string>.Success(installed)
					: OperationResult<string>.Fail("RosemaryReleaseUnavailable", "Rosemary could not be updated automatically: " + ex.Message + ". You can also install Rosemary yourself and put the rosemary binary on PATH.");
			}

			if (installed != null && string.Equals(installedVersion, latest.Version, StringComparison.Ordinal))
			{
				RemoveOlderRuntimes(latest.Version);
				return OperationResult<string>.Success(installed);
			}

			try
			{
				string path = await InstallRuntimeAsync(latest, report, cancellationToken).ConfigureAwait(false);
				RemoveOlderRuntimes(latest.Version);
				return OperationResult<string>.Success(path);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				return installed != null
					? OperationResult<string>.Success(installed)
					: OperationResult<string>.Fail("RosemaryInstallFailed", "Rosemary could not be installed automatically: " + ex.Message + ". You can also install Rosemary yourself and put the rosemary binary on PATH.");
			}
		}
		finally
		{
			_runtimeActivity = null;
			RuntimeGate.Release();
		}
	}

	public static async Task<OperationResult<string>> EnsureRobloxAsync(RosemaryApplication application, RosemaryRobloxOptions options, Action<string>? status, CancellationToken cancellationToken = default)
	{
		bool player = application == RosemaryApplication.Player;
		string displayName = player ? "Roblox" : "Roblox Studio";
		string target = ApplicationPath(application);
		await EnterAsync(RobloxGate, () => _robloxActivity, "Waiting for the Roblox download running in the background", status, cancellationToken).ConfigureAwait(false);
		Action<string> report = message =>
		{
			_robloxActivity = message;
			status?.Invoke(message);
		};
		try
		{
			Directory.CreateDirectory(ApplicationsRoot);
			using FileStream installLock = new(target + ".install.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			string backup = target + ".previous";
			RestorePreviousBundle(target, backup);

			bool installed = IsApplicationInstalled(application);
			if (installed && RunningProcessIds(application).Count > 0)
				return RunningAppUpdateResult(target, options);

			report("Checking for " + displayName + " updates");
			(string Version, string Upload, string Channel) latest;
			try
			{
				latest = await GetLatestRobloxAsync(player ? "MacPlayer" : "MacStudio", options.Channel, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				return installed && !options.ForceReinstall
					? OperationResult<string>.Success(target)
					: OperationResult<string>.Fail("RobloxVersionUnavailable", "The latest macOS " + displayName + " version could not be checked: " + ex.Message);
			}

			string stamp = latest.Version + "|" + latest.Upload;
			if (installed && !options.ForceReinstall && string.Equals(ReadRobloxStamp(target), stamp, StringComparison.Ordinal))
				return OperationResult<string>.Success(target);

			string package = player ? "RobloxPlayer.zip" : "RobloxStudioApp.zip";
			string channelPath = IsProduction(latest.Channel) ? "" : "channel/" + latest.Channel.ToLowerInvariant() + "/";
			string relative = channelPath + "mac/" + latest.Upload + "-" + package;
			string transaction = Guid.NewGuid().ToString("N");
			string archive = Path.Combine(ApplicationsRoot, "." + transaction + "-" + package + ".part");
			string staging = Path.Combine(ApplicationsRoot, ".staging-" + transaction);
			try
			{
				await DownloadFromHostsAsync(relative, archive, displayName, report, cancellationToken).ConfigureAwait(false);
				report("Installing " + displayName);
				ExtractBundle(archive, staging, cancellationToken);
				string? bundle = Directory.EnumerateDirectories(staging, "*.app").FirstOrDefault(path => IsApplicationBundle(path, application));
				if (bundle == null)
					throw new InvalidDataException("the package holds no application bundle");

				if (installed && RunningProcessIds(application).Count > 0)
					return RunningAppUpdateResult(target, options);
				CopyClientSettings(target, bundle);
				File.WriteAllText(Path.Combine(bundle, RobloxVersionFileName), stamp);
				cancellationToken.ThrowIfCancellationRequested();
				ReplaceApplicationBundle(bundle, target, backup);
				return OperationResult<string>.Success(target);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				return installed && !options.ForceReinstall && IsApplicationInstalled(application)
					? OperationResult<string>.Success(target)
					: OperationResult<string>.Fail("RobloxInstallFailed", "macOS " + displayName + " could not be installed: " + ex.Message);
			}
			finally
			{
				TryDelete(archive);
				TryDelete(staging);
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return !options.ForceReinstall && IsApplicationInstalled(application)
				? OperationResult<string>.Success(target)
				: OperationResult<string>.Fail("RobloxInstallFailed", "macOS " + displayName + " could not be installed: " + ex.Message);
		}
		finally
		{
			_robloxActivity = null;
			RobloxGate.Release();
		}
	}

	private static void RestorePreviousBundle(string target, string backup)
	{
		if (!Directory.Exists(target) && Directory.Exists(backup))
			Directory.Move(backup, target);
	}

	private static OperationResult<string> RunningAppUpdateResult(string target, RosemaryRobloxOptions options) =>
		options.ForceReinstall
			? OperationResult<string>.Fail("RobloxRunning", "Roblox is still running")
			: OperationResult<string>.Success(target);

	private static void ReplaceApplicationBundle(string staged, string target, string backup)
	{
		bool hasOriginal = Directory.Exists(target);
		if (hasOriginal)
		{
			TryDelete(backup);
			Directory.Move(target, backup);
		}
		try
		{
			Directory.Move(staged, target);
		}
		catch
		{
			if (hasOriginal)
				Directory.Move(backup, target);
			throw;
		}
		TryDelete(backup);
	}

	public static ProcessStartInfo CreateLaunch(string runtime, RosemaryApplication application, string? launchUrl, IReadOnlyDictionary<string, string>? environment = null)
	{
		ProcessStartInfo info = new()
		{
			FileName = runtime,
			UseShellExecute = false,
			WorkingDirectory = Root
		};
		info.ArgumentList.Add("run");
		info.ArgumentList.Add(ApplicationPath(application));
		if (!string.IsNullOrWhiteSpace(launchUrl) && !IsPlaceholderLaunch(launchUrl))
		{
			info.ArgumentList.Add("-protocolString");
			info.ArgumentList.Add(launchUrl);
		}
		info.Environment["ROSEMARY_PREFIX"] = PrefixPath;
		info.Environment["ROSEMARY_PREFIX_SETUP"] = "download";
		info.Environment.Remove("LD_LIBRARY_PATH");
		info.Environment.Remove("LD_PRELOAD");
		if (environment != null)
		{
			foreach ((string name, string value) in environment)
			{
				if (name.StartsWith("ROSEMARY_", StringComparison.Ordinal) || name is "VK_DRIVER_FILES" or "SDL_VIDEO_DRIVER" or "VK_ADD_LAYER_PATH" or "VK_INSTANCE_LAYERS" or "VK_LOADER_LAYERS_ENABLE" or "VKBASALT_CONFIG_FILE" or "VOIDSTRAP_RESHADE_DIR" or "VOIDSTRAP_OVERLAY_SHM")
					info.Environment[name] = value;
			}
		}
		return info;
	}

	private static string LaunchLogPath => Path.Combine(Root, "launch.log");

	public static void CaptureErrors(ProcessStartInfo info)
	{
		try
		{
			File.WriteAllText(LaunchLogPath, string.Empty);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return;
		}
		string[] command = [info.FileName, .. info.ArgumentList];
		info.FileName = "/bin/sh";
		info.ArgumentList.Clear();
		info.ArgumentList.Add("-c");
		info.ArgumentList.Add("log=$0; exec \"$@\" 2>\"$log\"");
		info.ArgumentList.Add(LaunchLogPath);
		foreach (string argument in command)
			info.ArgumentList.Add(argument);
	}

	public static string? ReadLaunchError()
	{
		try
		{
			using FileStream stream = new(LaunchLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			stream.Seek(-Math.Min(stream.Length, 65536), SeekOrigin.End);
			using StreamReader reader = new(stream);
			string[] lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			string? reason = lines.LastOrDefault(static line => FailurePattern().IsMatch(line))
				?? lines.LastOrDefault(static line => line.StartsWith("rosemary: fault: ", StringComparison.Ordinal));
			reason = reason?.Replace(Root + Path.DirectorySeparatorChar, string.Empty, StringComparison.Ordinal);
			return reason?.Length > MaximumReasonLength ? reason[..MaximumReasonLength] : reason;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public static bool IsCrashExitCode(int exitCode) => exitCode is not (0 or 128 + 9 or 128 + 15);

	public static async Task WaitForStartupAsync(Process process, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(process);
		HashSet<string> previous = RobloxLogs();
		using CancellationTokenSource observation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		observation.CancelAfter(StartupObservation);
		Task exited = process.WaitForExitAsync(observation.Token);
		while (await Task.WhenAny(exited, Task.Delay(250, observation.Token)).ConfigureAwait(false) != exited
			&& !observation.IsCancellationRequested
			&& previous.IsSupersetOf(RobloxLogs()))
		{
		}
		cancellationToken.ThrowIfCancellationRequested();
	}

	private static HashSet<string> RobloxLogs()
	{
		HashSet<string> logs = new(StringComparer.Ordinal);
		foreach (string directory in LogDirectories())
		{
			try
			{
				logs.UnionWith(Directory.EnumerateFiles(directory, "*.log"));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}
		return logs;
	}

	public static bool IsPlaceholderLaunch(string url)
	{
		string trimmed = url.Trim().TrimEnd('/');
		return string.Equals(trimmed, "roblox://experiences/start", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, "roblox-studio://launch", StringComparison.OrdinalIgnoreCase);
	}

	private static readonly object RunningCacheGate = new();
	private static long _runningCheckedAt = long.MinValue;
	private static bool _playerRunning;

	public static bool IsPlayerRunning
	{
		get
		{
			if (OperatingSystem.IsWindows())
				return false;
			lock (RunningCacheGate)
			{
				long now = Environment.TickCount64;
				if (_runningCheckedAt == long.MinValue || now - _runningCheckedAt >= 1000)
				{
					_playerRunning = RunningProcessIds(RosemaryApplication.Player).Count > 0;
					_runningCheckedAt = now;
				}
				return _playerRunning;
			}
		}
	}

	public static async Task<bool> CloseAsync(RosemaryApplication application, CancellationToken cancellationToken = default)
	{
		IReadOnlyList<int> processIds = RunningProcessIds(application);
		if (processIds.Count == 0)
			return true;
		foreach (int processId in processIds)
			SendSignal(processId, 15);
		for (int attempt = 0; attempt < 30 && RunningProcessIds(application).Count > 0; attempt++)
			await Task.Delay(100, cancellationToken).ConfigureAwait(false);
		foreach (int processId in RunningProcessIds(application))
			SendSignal(processId, 9);
		for (int attempt = 0; attempt < 20 && RunningProcessIds(application).Count > 0; attempt++)
			await Task.Delay(100, cancellationToken).ConfigureAwait(false);
		lock (RunningCacheGate)
			_runningCheckedAt = long.MinValue;
		return RunningProcessIds(application).Count == 0;
	}

	private static void SendSignal(int processId, int signal)
	{
		try
		{
			_ = KillProcess(processId, signal);
		}
		catch (Exception)
		{
		}
	}

	[System.Runtime.InteropServices.LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
	private static partial int KillProcess(int processId, int signal);

	public static long? ReadMemory(RosemaryApplication application)
	{
		IReadOnlyList<int> processIds = RunningProcessIds(application);
		if (processIds.Count == 0)
			return null;
		long total = 0;
		foreach (int processId in processIds)
			total += UnixSystem.ResidentBytes(processId);
		return total > 0 ? total : null;
	}

	public static IReadOnlyList<int> RunningProcessIds(RosemaryApplication application)
	{
		if (!IsSupportedHost)
			return [];
		List<int> found = [];
		string bundle = ApplicationPath(application);
		foreach (int processId in UnixSystem.ProcessIds())
		{
			if (processId != Environment.ProcessId && IsApplicationCommandLine(UnixSystem.CommandLine(processId), bundle))
				found.Add(processId);
		}
		return found;
	}

	internal static bool IsApplicationCommandLine(string? commandLine, string bundle)
	{
		if (commandLine?.Contains(bundle, StringComparison.Ordinal) != true)
			return false;

		string[] arguments = commandLine.TrimEnd('\0').Split('\0');
		int launcher = 0;
		if (arguments.Length >= 5 && Path.GetFileName(arguments[0]).StartsWith("ld-linux", StringComparison.Ordinal)
			&& arguments[1] == "--argv0" && IsRuntimeLauncher(arguments[2]))
			launcher = 3;

		int target = launcher + 1;
		if (target >= arguments.Length || !IsRuntimeLauncher(arguments[launcher]))
			return false;
		if (arguments[target] == "run")
			target++;
		if (target >= arguments.Length)
			return false;

		string path = arguments[target];
		if (path == bundle)
			return true;
		string executableDirectory = Path.Combine(bundle, "Contents", "MacOS");
		if (!string.Equals(Path.GetDirectoryName(path), executableDirectory, StringComparison.Ordinal))
			return false;

		string name = Path.GetFileName(path);
		return Path.GetFileName(bundle) == "Roblox.app"
			? name == "RobloxPlayer"
			: name is "RobloxStudio" or "RobloxStudioBeta";
	}

	private static bool IsRuntimeLauncher(string path) =>
		Path.GetFileName(path) == NativeExecutableName
		|| (Path.GetFileName(path) == "AppRun" && path.StartsWith(RuntimeRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal));

	private sealed record RuntimeRelease(string Version, string ArchiveUrl, string ArchiveName, string? Digest, string? ChecksumsUrl);

	private static async Task<string> InstallRuntimeAsync(RuntimeRelease release, Action<string>? status, CancellationToken cancellationToken)
	{
		string root = RuntimeRoot;
		string version = release.Version;
		Directory.CreateDirectory(root);
		if (HostSystem.IsFreeBSD)
			return await InstallFreeBSDRuntimeAsync(release, status, cancellationToken).ConfigureAwait(false);
		if (FindRuntimeExecutable(root, version) is { } cached)
		{
			cancellationToken.ThrowIfCancellationRequested();
			PublishRuntimeVersion(root, version);
			return cached;
		}

		string download = Path.Combine(root, ".download-" + Guid.NewGuid().ToString("N"));
		string extract = Path.Combine(root, ".extract-" + Guid.NewGuid().ToString("N"));
		string final = Path.Combine(root, version);
		try
		{
			string expected = await ResolveChecksumAsync(release, cancellationToken).ConfigureAwait(false);

			await DownloadFileAsync(release.ArchiveUrl, download, "Rosemary " + version, status, cancellationToken).ConfigureAwait(false);
			string actual;
			using (FileStream stream = File.OpenRead(download))
				actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
			if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("the downloaded Rosemary archive does not match its published checksum");

			status?.Invoke("Installing Rosemary " + version);
			File.SetUnixFileMode(download, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			Directory.CreateDirectory(extract);
			ProcessStartInfo info = new()
			{
				FileName = download,
				UseShellExecute = false,
				WorkingDirectory = extract,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			info.ArgumentList.Add("--appimage-extract");
			info.Environment.Remove("LD_LIBRARY_PATH");
			info.Environment.Remove("LD_PRELOAD");
			cancellationToken.ThrowIfCancellationRequested();
			using (Process process = Process.Start(info) ?? throw new InvalidOperationException("the AppImage could not be unpacked"))
			{
				Task drain = Task.WhenAll(
					process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
					process.StandardError.BaseStream.CopyToAsync(Stream.Null));
				try
				{
					await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					try { process.Kill(entireProcessTree: true); }
					catch (InvalidOperationException) { }
					await process.WaitForExitAsync().ConfigureAwait(false);
					await drain.ConfigureAwait(false);
					throw;
				}
				await drain.ConfigureAwait(false);
				if (process.ExitCode != 0)
					throw new InvalidOperationException("the AppImage could not be unpacked, exit code " + process.ExitCode);
			}

			string unpacked = Path.Combine(extract, "squashfs-root");
			if (!IsExecutable(Path.Combine(unpacked, "AppRun")))
				throw new InvalidDataException("the AppImage holds no AppRun");
			cancellationToken.ThrowIfCancellationRequested();
			if (FindRuntimeExecutable(root, version) == null)
			{
				try
				{
					if (Directory.Exists(final))
						Directory.Move(final, Path.Combine(extract, "incomplete"));
					Directory.Move(unpacked, final);
				}
				catch (IOException) when (FindRuntimeExecutable(root, version) != null) { }
			}
			string executable = FindRuntimeExecutable(root, version) ?? throw new InvalidDataException("the AppImage holds no AppRun");
			PublishRuntimeVersion(root, version);
			return executable;
		}
		finally
		{
			TryDelete(download);
			TryDelete(extract);
		}
	}

	private static async Task<string> ResolveChecksumAsync(RuntimeRelease release, CancellationToken cancellationToken)
	{
		if (release.Digest != null)
			return release.Digest;
		if (release.ChecksumsUrl is { } checksumsUrl)
		{
			using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			deadline.CancelAfter(TimeSpan.FromSeconds(15));
			string checksums = await Http.GetStringAsync(checksumsUrl, deadline.Token).ConfigureAwait(false);
			string? expected = ParseChecksum(checksums, release.ArchiveName);
			if (expected != null)
				return expected;
		}
		throw new InvalidDataException("the release has no checksum for " + release.ArchiveName);
	}

	private static async Task<string> InstallFreeBSDRuntimeAsync(RuntimeRelease release, Action<string>? status, CancellationToken cancellationToken)
	{
		string root = RuntimeRoot;
		string version = release.Version;
		Directory.CreateDirectory(root);
		if (FindRuntimeExecutable(root, version) is { } cached)
		{
			cancellationToken.ThrowIfCancellationRequested();
			PublishRuntimeVersion(root, version);
			return cached;
		}

		string download = Path.Combine(root, ".download-" + Guid.NewGuid().ToString("N"));
		string extract = Path.Combine(root, ".extract-" + Guid.NewGuid().ToString("N"));
		string final = Path.Combine(root, version);
		try
		{
			string expected = await ResolveChecksumAsync(release, cancellationToken).ConfigureAwait(false);
			await DownloadFileAsync(release.ArchiveUrl, download, "Rosemary " + version, status, cancellationToken).ConfigureAwait(false);
			string actual;
			using (FileStream stream = File.OpenRead(download))
				actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
			if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("the downloaded Rosemary archive does not match its published checksum");

			status?.Invoke("Installing Rosemary " + version);
			Directory.CreateDirectory(extract);
			cancellationToken.ThrowIfCancellationRequested();
			await TarFile.ExtractToDirectoryAsync(download, extract, true, cancellationToken).ConfigureAwait(false);
			string? executable = Directory.EnumerateFiles(extract, NativeExecutableName, SearchOption.AllDirectories).FirstOrDefault();
			if (executable == null)
				throw new InvalidDataException("the FreeBSD archive holds no rosemary executable");

			string? directory = Path.GetDirectoryName(executable);
			string source = directory != null && string.Equals(Path.GetFileName(directory), "bin", StringComparison.Ordinal)
				? Path.GetDirectoryName(directory) ?? extract
				: extract;
			cancellationToken.ThrowIfCancellationRequested();
			if (Directory.Exists(final))
				TryDelete(final);
			Directory.Move(source, final);

			string installed = FindRuntimeExecutable(root, version) ?? throw new InvalidDataException("the FreeBSD archive holds no rosemary executable");
			File.SetUnixFileMode(installed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			PublishRuntimeVersion(root, version);
			return installed;
		}
		finally
		{
			TryDelete(download);
			TryDelete(extract);
		}
	}

	private static void RemoveOlderRuntimes(string currentVersion)
	{
		if (!Version.TryParse(currentVersion, out Version? current))
			return;
		string root = RuntimeRoot;
		_ = Task.Run(() =>
		{
			try
			{
				foreach (string directory in Directory.EnumerateDirectories(root))
				{
					string name = Path.GetFileName(directory);
					if (name.StartsWith(RetiredPrefix, StringComparison.Ordinal))
					{
						TryDelete(directory);
						continue;
					}
					if (!VersionPattern().IsMatch(name) || !Version.TryParse(name, out Version? version) || version >= current || IsRuntimeInUse(directory))
						continue;
					string retired = Path.Combine(root, RetiredPrefix + Guid.NewGuid().ToString("N"));
					Directory.Move(directory, retired);
					TryDelete(retired);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		});
	}

	private static bool IsRuntimeInUse(string directory)
	{
		string prefix = directory + Path.DirectorySeparatorChar;
		foreach (int processId in UnixSystem.ProcessIds())
		{
			if (UnixSystem.ExecutablePath(processId)?.StartsWith(prefix, StringComparison.Ordinal) == true
				|| UnixSystem.CommandLine(processId)?.Contains(prefix, StringComparison.Ordinal) == true)
				return true;
		}
		return false;
	}

	private static void PublishRuntimeVersion(string root, string version)
	{
		string marker = Path.Combine(root, VersionFileName);
		string temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			File.WriteAllText(temporary, version);
			File.Move(temporary, marker, overwrite: true);
		}
		finally
		{
			TryDelete(temporary);
		}
	}

	private static async Task<RuntimeRelease> GetLatestReleaseAsync(CancellationToken cancellationToken)
	{
		using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(TimeSpan.FromSeconds(15));
		using HttpRequestMessage request = new(HttpMethod.Get, LatestReleaseUrl);
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
		using HttpResponseMessage response = await Http.SendAsync(request, deadline.Token).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
		string tag = document.RootElement.GetProperty("tag_name").GetString() ?? "";
		string version = tag.TrimStart('v', 'V');
		if (!VersionPattern().IsMatch(version))
			throw new InvalidDataException("unexpected release tag " + tag);

		string archiveName = HostSystem.IsFreeBSD
			? "Rosemary-" + version + "-x86_64-freebsd.tar.gz"
			: "Rosemary-" + version + "-x86_64.AppImage";
		string? archiveUrl = null;
		string? digest = null;
		string? checksumsUrl = null;
		foreach (JsonElement asset in document.RootElement.GetProperty("assets").EnumerateArray())
		{
			string name = asset.GetProperty("name").GetString() ?? "";
			string url = asset.GetProperty("browser_download_url").GetString() ?? "";
			if (!string.Equals(url, DownloadPrefix + tag + "/" + name, StringComparison.Ordinal))
				continue;
			bool matches = HostSystem.IsFreeBSD
				? name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
					&& name.Contains("freebsd", StringComparison.OrdinalIgnoreCase)
					&& name.Contains("x86_64", StringComparison.OrdinalIgnoreCase)
				: name == archiveName;
			if (matches)
			{
				archiveName = name;
				archiveUrl = url;
				if (asset.TryGetProperty("digest", out JsonElement property)
					&& property.ValueKind == JsonValueKind.String
					&& property.GetString() is { } value && value.StartsWith("sha256:", StringComparison.Ordinal)
					&& value.Length == 71 && value[7..].All(Uri.IsHexDigit))
					digest = value[7..];
			}
			else if (name == "SHA256SUMS")
				checksumsUrl = url;
		}
		if (archiveUrl == null || (digest == null && checksumsUrl == null))
			throw new InvalidDataException("release " + tag + " has no " + (HostSystem.IsFreeBSD ? "FreeBSD archive" : "x86_64 AppImage") + " with checksums");
		return new(version, archiveUrl, archiveName, digest, checksumsUrl);
	}

	private static string? ParseChecksum(string checksums, string fileName)
	{
		foreach (string line in checksums.Split('\n'))
		{
			Match match = ChecksumPattern().Match(line.Trim());
			if (match.Success && match.Groups[2].Value == fileName)
				return match.Groups[1].Value;
		}
		return null;
	}

	private static bool IsProduction(string? channel) =>
		string.IsNullOrWhiteSpace(channel) || string.Equals(channel.Trim(), "production", StringComparison.OrdinalIgnoreCase);

	private static async Task<(string Version, string Upload, string Channel)> GetLatestRobloxAsync(string binaryType, string? channel, CancellationToken cancellationToken)
	{
		if (!IsProduction(channel))
		{
			try
			{
				return await GetRobloxFromHostsAsync(binaryType, channel!.Trim(), cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
			}
		}
		return await GetRobloxFromHostsAsync(binaryType, "production", cancellationToken).ConfigureAwait(false);
	}

	private static async Task<(string Version, string Upload, string Channel)> GetRobloxFromHostsAsync(string binaryType, string channel, CancellationToken cancellationToken)
	{
		string path = IsProduction(channel)
			? "/v2/client-version/" + binaryType
			: "/v2/client-version/" + binaryType + "/channel/" + Uri.EscapeDataString(channel);
		Exception? lastError = null;
		foreach (string host in ClientSettingsHosts)
		{
			try
			{
				using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				deadline.CancelAfter(VersionTimeout);
				using HttpResponseMessage response = await Http.GetAsync(host + path, deadline.Token).ConfigureAwait(false);
				response.EnsureSuccessStatusCode();
				using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
				string version = document.RootElement.GetProperty("version").GetString() ?? "";
				string upload = document.RootElement.GetProperty("clientVersionUpload").GetString() ?? "";
				if (!UploadPattern().IsMatch(upload))
					throw new InvalidDataException("Roblox returned an unexpected version: " + upload);
				return (version, upload, channel);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
				lastError = new TimeoutException("Roblox version services did not answer in time");
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				lastError = ex;
			}
		}
		throw lastError ?? new HttpRequestException("Roblox version services are unavailable");
	}

	private static async Task DownloadFromHostsAsync(string relativePath, string destination, string displayName, Action<string>? status, CancellationToken cancellationToken)
	{
		Exception? lastError = null;
		foreach (string host in CdnHosts)
		{
			try
			{
				await DownloadFileAsync(host + "/" + relativePath, destination, displayName, status, cancellationToken).ConfigureAwait(false);
				return;
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				lastError = ex is OperationCanceledException ? new TimeoutException("the server stopped answering") : ex;
				TryDelete(destination);
			}
		}
		throw new IOException(displayName + " could not be downloaded: " + lastError?.Message, lastError);
	}

	public static int DownloadSegments { get; set; } = 12;

	private const long SegmentThreshold = 8L << 20;
	private const long MinimumChunk = 4L << 20;
	private const int ChunkAttempts = 4;

	private static async Task DownloadFileAsync(string url, string destination, string displayName, Action<string>? status, CancellationToken cancellationToken)
	{
		int segments = Math.Clamp(DownloadSegments, 1, 16);
		(Uri location, long total, bool ranges) = await ProbeAsync(url, cancellationToken).ConfigureAwait(false);
		if (!ranges || segments == 1 || total < SegmentThreshold)
		{
			await DownloadSingleAsync(location, destination, displayName, status, cancellationToken).ConfigureAwait(false);
			return;
		}

		DownloadProgress progress = new(displayName, total, status);
		long chunk = Math.Max(MinimumChunk, total / (segments * 4));
		Queue<(long Start, long End)> pending = new();
		for (long offset = 0; offset < total; offset += chunk)
			pending.Enqueue((offset, Math.Min(total, offset + chunk) - 1));

		using Microsoft.Win32.SafeHandles.SafeFileHandle handle = File.OpenHandle(destination, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.Asynchronous, total);
		using CancellationTokenSource failure = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		Task[] workers = new Task[Math.Min(segments, pending.Count)];
		for (int index = 0; index < workers.Length; index++)
		{
			workers[index] = Task.Run(async () =>
			{
				byte[] buffer = new byte[1 << 20];
				while (true)
				{
					(long Start, long End) range;
					lock (pending)
					{
						if (pending.Count == 0)
							return;
						range = pending.Dequeue();
					}
					await DownloadRangeAsync(location, handle, range.Start, range.End, buffer, progress, failure.Token).ConfigureAwait(false);
				}
			}, failure.Token);
		}

		try
		{
			await Task.WhenAll(workers).ConfigureAwait(false);
		}
		catch
		{
			failure.Cancel();
			throw;
		}
		if (progress.Done != total)
			throw new IOException("the download stopped at " + progress.Done + " of " + total + " bytes");
	}

	private static async Task<(Uri Location, long Total, bool Ranges)> ProbeAsync(string url, CancellationToken cancellationToken)
	{
		using HttpRequestMessage request = new(HttpMethod.Get, url);
		request.Headers.Range = new RangeHeaderValue(0, 0);
		using CancellationTokenSource stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		stall.CancelAfter(DownloadStallTimeout);
		using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		Uri location = response.RequestMessage?.RequestUri ?? new Uri(url);
		if (response.StatusCode == System.Net.HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.Length is long length && length > 0)
			return (location, length, true);
		return (location, response.Content.Headers.ContentLength ?? 0, false);
	}

	private static async Task DownloadRangeAsync(Uri location, Microsoft.Win32.SafeHandles.SafeFileHandle handle, long start, long end, byte[] buffer, DownloadProgress progress, CancellationToken cancellationToken)
	{
		long position = start;
		for (int attempt = 1; ; attempt++)
		{
			try
			{
				using HttpRequestMessage request = new(HttpMethod.Get, location);
				request.Headers.Range = new RangeHeaderValue(position, end);
				using CancellationTokenSource stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				stall.CancelAfter(DownloadStallTimeout);
				using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
				if (response.StatusCode != System.Net.HttpStatusCode.PartialContent)
					throw new IOException("the server ignored a range request");
				await using Stream source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
				int read;
				while (position <= end && (read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - position + 1)), stall.Token).ConfigureAwait(false)) > 0)
				{
					stall.CancelAfter(DownloadStallTimeout);
					await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), position, cancellationToken).ConfigureAwait(false);
					position += read;
					progress.Add(read);
				}
				if (position > end)
					return;
				throw new IOException("a download segment ended early");
			}
			catch (Exception) when (attempt < ChunkAttempts && !cancellationToken.IsCancellationRequested)
			{
				await Task.Delay(250 * attempt, cancellationToken).ConfigureAwait(false);
			}
		}
	}

	private static async Task DownloadSingleAsync(Uri location, string destination, string displayName, Action<string>? status, CancellationToken cancellationToken)
	{
		using CancellationTokenSource stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		stall.CancelAfter(DownloadStallTimeout);
		using HttpResponseMessage response = await Http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		long? total = response.Content.Headers.ContentLength;
		DownloadProgress progress = new(displayName, total ?? 0, status);
		await using Stream source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
		await using FileStream target = new(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true);
		byte[] buffer = new byte[1 << 20];
		int read;
		while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
		{
			stall.CancelAfter(DownloadStallTimeout);
			await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
			progress.Add(read);
		}
		if (total.HasValue && progress.Done != total.Value)
			throw new IOException("the download stopped at " + progress.Done + " of " + total.Value + " bytes");
	}

	private sealed class DownloadProgress
	{
		private readonly string _name;
		private readonly long _total;
		private readonly Action<string>? _status;
		private readonly Stopwatch _clock = Stopwatch.StartNew();
		private long _done;
		private long _lastReport;

		public DownloadProgress(string name, long total, Action<string>? status)
		{
			_name = name;
			_total = total;
			_status = status;
		}

		public long Done => Interlocked.Read(ref _done);

		public void Add(int bytes)
		{
			long done = Interlocked.Add(ref _done, bytes);
			long now = _clock.ElapsedMilliseconds;
			long last = Interlocked.Read(ref _lastReport);
			if (_status == null || now - last < 250 && done < _total || Interlocked.CompareExchange(ref _lastReport, now, last) != last)
				return;
			double seconds = Math.Max(0.001, _clock.Elapsed.TotalSeconds);
			string speed = (done / seconds / (1 << 20)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB/s";
			_status(_total > 0
				? "Downloading " + _name + " " + (int)(done * 100 / _total) + "% at " + speed
				: "Downloading " + _name + " at " + speed);
		}
	}

	private static readonly int ExtractWorkers = Math.Clamp(Environment.ProcessorCount, 1, 8);

	private static void ExtractBundle(string archivePath, string destination, CancellationToken cancellationToken)
	{
		string root = Path.GetFullPath(destination);
		Directory.CreateDirectory(root);
		List<(string Name, string Path, int Mode)> files = [];
		using (ZipArchive archive = ZipFile.OpenRead(archivePath))
		{
			foreach (ZipArchiveEntry entry in archive.Entries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string name = entry.FullName.Replace('\\', '/');
				if (name.Length == 0 || name.StartsWith('/') || name.Contains('\0') || name.Split('/').Contains(".."))
					throw new InvalidDataException("the package holds an unsafe path: " + name);
				if (name.StartsWith("__MACOSX/", StringComparison.Ordinal))
					continue;

				string path = Path.GetFullPath(Path.Combine(root, name));
				if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && path != root)
					throw new InvalidDataException("the package holds an unsafe path: " + name);

				int mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
				int kind = mode & 0xF000;
				if (name.EndsWith('/') || kind == 0x4000)
				{
					Directory.CreateDirectory(path);
					continue;
				}

				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				if (kind == 0xA000)
				{
					string target;
					using (StreamReader reader = new(entry.Open()))
						target = reader.ReadToEnd();
					if (target.Length == 0 || target.StartsWith('/') || target.Contains('\0') || target.Split('/').Contains(".."))
						throw new InvalidDataException("the package holds an unsafe link: " + name);
					File.CreateSymbolicLink(path, target);
					continue;
				}

				files.Add((entry.FullName, path, mode));
			}
		}

		ParallelOptions options = new() { MaxDegreeOfParallelism = ExtractWorkers, CancellationToken = cancellationToken };
		int slice = (files.Count + ExtractWorkers - 1) / Math.Max(1, ExtractWorkers);
		Parallel.For(0, ExtractWorkers, options, worker =>
		{
			int first = worker * slice;
			int last = Math.Min(files.Count, first + slice);
			if (first >= last)
				return;
			using ZipArchive archive = ZipFile.OpenRead(archivePath);
			for (int index = first; index < last; index++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				(string name, string path, int mode) = files[index];
				ZipArchiveEntry entry = archive.GetEntry(name) ?? throw new InvalidDataException("the package lost an entry: " + name);
				entry.ExtractToFile(path, true);
				UnixFileMode permissions = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
				if ((mode & 0x49) != 0)
					permissions |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
				File.SetUnixFileMode(path, permissions);
			}
		});
	}

	private static void CopyClientSettings(string fromBundle, string toBundle)
	{
		string source = Path.Combine(fromBundle, "Contents", "MacOS", "ClientSettings");
		if (!Directory.Exists(source))
			return;
		string destination = Path.Combine(toBundle, "Contents", "MacOS", "ClientSettings");
		Directory.CreateDirectory(destination);
		foreach (string file in Directory.EnumerateFiles(source))
			File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
	}

	private static string? ReadText(string path)
	{
		try
		{
			return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
		}
		catch (IOException)
		{
			return null;
		}
		catch (UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, true);
			else if (File.Exists(path))
				File.Delete(path);
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	private static HttpClient CreateClient()
	{
		SocketsHttpHandler handler = new()
		{
			MaxConnectionsPerServer = 32,
			EnableMultipleHttp2Connections = true,
			AutomaticDecompression = System.Net.DecompressionMethods.None,
			PooledConnectionLifetime = TimeSpan.FromMinutes(10),
			ConnectTimeout = TimeSpan.FromSeconds(15)
		};
		HttpClient client = new(handler) { Timeout = TimeSpan.FromMinutes(30) };
		client.DefaultRequestHeaders.UserAgent.ParseAdd("Voidstrap");
		return client;
	}

	[GeneratedRegex(@"^rosemary: (?!webkit: |  |.*continuing anyway$)(?:/|.*\b(?:could not|couldn't|cannot|unable|failed|failure|error|truncated|not available|not supported|not found)\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
	private static partial Regex FailurePattern();

	[GeneratedRegex(@"^[0-9]+(\.[0-9]+)*$")]
	private static partial Regex VersionPattern();

	[GeneratedRegex(@"^version-[0-9a-f]+$")]
	private static partial Regex UploadPattern();

	[GeneratedRegex(@"^([0-9a-fA-F]{64})\s+\*?(.+)$")]
	private static partial Regex ChecksumPattern();
}
