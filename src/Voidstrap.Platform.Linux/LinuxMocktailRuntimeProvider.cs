using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public sealed class LinuxMocktailRuntimeProvider : IRobloxRuntimeProvider
{
	public const string ApplicationId = "space.bigrat.mocktail";
	private const string MocktailProcessName = "mocktail";
	private const string LiveMocktailProbe = """
		for file in /proc/[0-9]*/comm; do
			IFS= read -r name 2>/dev/null < "$file" || continue
			if [ "$name" != mocktail ]; then
				matched=
				while IFS= read -r group; do
					case "$group" in *space.bigrat.mocktail*) matched=1; break ;; esac
				done 2>/dev/null < "${file%/comm}/cgroup"
				[ "$matched" = 1 ] || continue
				case "$(readlink "${file%/comm}/exe" 2>/dev/null)" in
					*/mocktail) ;;
					*) continue ;;
				esac
			fi
			IFS= read -r status 2>/dev/null < "${file%/comm}/stat" || continue
			case "${status##*) }" in Z*|X*) continue ;; esac
			printf 'running\n'
			exit 0
		done
		""";

	public static bool StartedInThisProcess { get; set; }

	public static bool ForceX11Session { get; set; }

	public static LinuxSoberLauncher LauncherCommand { get; set; } = LinuxSoberLauncher.Empty;

	public static IReadOnlyList<string> EffectLayerArguments { get; set; } = [];

	public static IReadOnlyList<string> NvidiaArguments { get; set; } = [];

	public static IReadOnlyDictionary<string, string> NativeEffectEnvironment { get; set; } = new Dictionary<string, string>();

	public static IReadOnlyDictionary<string, string> NativeNvidiaEnvironment { get; set; } = new Dictionary<string, string>();

	public static IReadOnlyDictionary<string, string> PerformanceEnvironment { get; set; } = new Dictionary<string, string>();

	public static string? ModAssetRootPath { get; set; }

	public static string? ModAssetContentPath { get; set; }

	public static string? ModAssetBasePath { get; set; }

	public static Func<CancellationToken, Task<OperationResult>>? RebuildModAssets { get; set; }

	public static Action<string>? StartupStatus { get; set; }

	public static Action<string>? StartupLog { get; set; }

	public static Action? UpdateStarted { get; set; }

	public static Func<string?, bool>? RetryAfterTimeout { get; set; }

	public static event Action? EffectLayersDisabled;

	public static FileStream? TryAcquireLaunchLease()
	{
		string directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && Path.IsPathRooted(runtime)
			? runtime
			: Path.GetTempPath();
		return LinuxLaunchLease.TryAcquire(directory, "voidstrap-mocktail-launch.lock");
	}

	public static bool IsInstalled(string? configuredPath = null)
	{
		if (!IsSupportedHost)
			return false;
		if (!string.IsNullOrWhiteSpace(configuredPath))
		{
			try
			{
				if (File.Exists(Path.GetFullPath(configuredPath.Trim())))
					return true;
			}
			catch (Exception)
			{
			}
		}

		SystemProcessService processes = new();
		if (processes.FindExecutable("mocktail") is { Length: > 0 } onPath && File.Exists(onPath))
			return true;
		if (File.Exists(LinuxMocktailInstaller.ManagedExecutablePath))
			return true;

		if (OperatingSystem.IsLinux())
		{
			string home = GetHome();
			string userFlatpak = Environment.GetEnvironmentVariable("FLATPAK_USER_DIR") is { Length: > 0 } custom
				? custom
				: Path.Combine(home, ".local", "share", "flatpak");
			if (Directory.Exists(Path.Combine(userFlatpak, "app", ApplicationId, "current", "active"))
				|| Directory.Exists(Path.Combine("/var", "lib", "flatpak", "app", ApplicationId, "current", "active")))
				return true;
			if (LinuxFlatpakHost.IsSandboxed)
			{
				(string Scope, string Reference)? flatpak = FindFlatpakSelectionAsync(processes, CancellationToken.None).GetAwaiter().GetResult();
				if (flatpak is not null)
					return true;
			}
		}

		return false;
	}

	public static async Task<(string Scope, string Reference)?> FindFlatpakSelectionAsync(IProcessService processes, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(processes);
		foreach (string[] args in new string[][] { ["info", "--user", ApplicationId], ["info", ApplicationId] })
		{
			if (!LinuxFlatpakHost.TryCreateCommand(processes, args, out ProcessCommand command))
				continue;
			OperationResult<ProcessExecution> result = await processes.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
			if (!result.Succeeded || result.Value is not { ExitCode: 0 } execution)
				continue;

			string scope = args.Contains("--user", StringComparer.Ordinal) ? "--user" : "--system";
			string? reference = null;
			foreach (string rawLine in execution.StandardOutput.Split('\n'))
			{
				string line = rawLine.Trim();
				if (line.StartsWith("Installation:", StringComparison.Ordinal))
				{
					string name = line["Installation:".Length..].Trim();
					if (name == "user")
						scope = "--user";
					else if (name == "system")
						scope = "--system";
					else if (name.StartsWith("system (", StringComparison.Ordinal) && name.EndsWith(')'))
					{
						string id = name["system (".Length..^1];
						if (id.Length is > 0 and <= 255 && !id.Any(char.IsControl))
							scope = "--installation=" + id;
					}
				}
				else if (line.StartsWith("Ref:", StringComparison.Ordinal))
				{
					string candidate = line["Ref:".Length..].Trim();
					if (candidate.StartsWith("app/" + ApplicationId + "/", StringComparison.Ordinal))
						reference = candidate;
				}
			}

			return (scope, reference ?? ApplicationId);
		}
		return null;
	}

	public static string? ResolveActivePayloadAssetsDirectory(bool flatpak)
	{
		string dataRoot = Path.GetFullPath(MocktailDataRoot(flatpak));
		string currentManifest = Path.Combine(dataRoot, "current.json");
		if (File.Exists(currentManifest))
		{
			try
			{
				using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(currentManifest));
				if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
					&& document.RootElement.TryGetProperty("payload_path", out System.Text.Json.JsonElement payloadElement)
					&& payloadElement.ValueKind == System.Text.Json.JsonValueKind.String
					&& payloadElement.GetString() is { Length: > 0 } payloadPath)
				{
					string assetsDir = Path.GetFullPath(Path.Combine(dataRoot, payloadPath, "assets"));
					if (assetsDir.StartsWith(dataRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Directory.Exists(assetsDir))
						return assetsDir;
				}
			}
			catch (Exception)
			{
			}
		}

		string payloadsRoot = Path.Combine(dataRoot, "payloads");
		if (Directory.Exists(payloadsRoot))
		{
			try
			{
				foreach (DirectoryInfo dir in new DirectoryInfo(payloadsRoot).EnumerateDirectories().OrderByDescending(static d => d.LastWriteTimeUtc))
				{
					string assetsDir = Path.Combine(dir.FullName, "assets");
					if (Directory.Exists(assetsDir))
						return assetsDir;
				}
			}
			catch (Exception)
			{
			}
		}

		string linkedAssets = Path.Combine(dataRoot, "rbx_bin", "assets");
		return Directory.Exists(linkedAssets) ? linkedAssets : null;
	}

	private readonly IProcessService _processes;
	private string _configuredExecutable = string.Empty;
	private bool _usesFlatpak;
	private bool _usesUserFlatpak;
	private bool _installationResolved;

	public LinuxMocktailRuntimeProvider(IProcessService processes)
	{
		_processes = processes ?? throw new ArgumentNullException(nameof(processes));
	}

	public RuntimeKind Kind => RuntimeKind.Player;

	public bool UsesFlatpak => _installationResolved ? _usesFlatpak : (_usesFlatpak || ShouldUseFlatpakData());

	public string CookieFilePath => MocktailCookiePath(UsesFlatpak);

	public string RobloxDataRoot => MocktailAndroidDataRoot(UsesFlatpak);

	public string RobloxAppDataRoot => Path.Combine(RobloxDataRoot, "files", "appData");

	public string RobloxCacheRoot => Path.Combine(MocktailCacheRoot(UsesFlatpak), "android");

	public string GlobalSettingsFilePath => Path.Combine(RobloxAppDataRoot, "GlobalBasicSettings_13.xml");

	public string LogsDirectory => MocktailLogDirectory(UsesFlatpak);

	public static bool IsSupportedHost => OperatingSystem.IsLinux()
		&& RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

	public void SetExecutablePath(string? path)
	{
		string normalized;
		try
		{
			normalized = string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFullPath(path.Trim());
		}
		catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
		{
			normalized = string.Empty;
		}

		if (!string.Equals(_configuredExecutable, normalized, StringComparison.Ordinal))
		{
			_configuredExecutable = normalized;
			_installationResolved = false;
		}
	}

	public async Task<RuntimeInstallation> FindInstallationAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (!IsSupportedHost)
			return Missing("Mocktail requires Linux x86_64 or ARM64.", CapabilityState.Unavailable);

		string? executable = ResolveExecutable();
		if (!string.IsNullOrWhiteSpace(executable))
		{
			_usesFlatpak = false;
			_usesUserFlatpak = false;
			_installationResolved = true;
			return new RuntimeInstallation(
				RuntimeKind.Player,
				"Mocktail",
				null,
				executable,
				MocktailDataRoot(false),
				new CapabilityDescriptor(FeatureId.RobloxPlayer, CapabilityState.Available, "Mocktail is installed"));
		}

		if (OperatingSystem.IsLinux())
		{
			RuntimeInstallation? userFlatpak = await TryFindFlatpakInstallationAsync(userOnly: true, cancellationToken).ConfigureAwait(false);
			if (userFlatpak is not null)
				return userFlatpak;

			RuntimeInstallation? systemFlatpak = await TryFindFlatpakInstallationAsync(userOnly: false, cancellationToken).ConfigureAwait(false);
			if (systemFlatpak is not null)
				return systemFlatpak;
		}

		string managedExecutable = LinuxMocktailInstaller.ManagedExecutablePath;
		if (File.Exists(managedExecutable))
		{
			_usesFlatpak = false;
			_usesUserFlatpak = false;
			_installationResolved = true;
			return new RuntimeInstallation(
				RuntimeKind.Player,
				"Mocktail",
				null,
				managedExecutable,
				MocktailDataRoot(false),
				new CapabilityDescriptor(FeatureId.RobloxPlayer, CapabilityState.Available, "Mocktail is installed"));
		}

		_usesFlatpak = false;
		_usesUserFlatpak = false;
		_installationResolved = false;

		return Missing("Install Mocktail or select its executable in Integrations.", CapabilityState.RequiresExternalRuntime);
	}

	private async Task<RuntimeInstallation?> TryFindFlatpakInstallationAsync(bool userOnly, CancellationToken cancellationToken)
	{
		IReadOnlyList<string> arguments = userOnly ? ["info", "--user", ApplicationId] : ["info", ApplicationId];
		if (!LinuxFlatpakHost.TryCreateCommand(_processes, arguments, out ProcessCommand command))
			return null;

		OperationResult<ProcessExecution> result = await _processes.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value?.ExitCode != 0)
			return null;

		_usesFlatpak = true;
		_usesUserFlatpak = userOnly;
		_installationResolved = true;
		string? version = ParseFlatpakVersion(result.Value.StandardOutput);
		return new RuntimeInstallation(
			RuntimeKind.Player,
			"Mocktail (Flatpak)",
			version,
			ApplicationId,
			MocktailDataRoot(true),
			new CapabilityDescriptor(FeatureId.RobloxPlayer, CapabilityState.Available,
				"Mocktail is installed", IsExperimental: RuntimeInformation.ProcessArchitecture == Architecture.Arm64));
	}

	private static string? ParseFlatpakVersion(string? output)
	{
		string? version = FlatpakApplicationInfo.ParseVersion(output);
		if (!string.IsNullOrWhiteSpace(version))
			return version;

		string? date = FlatpakApplicationInfo.ParseField(output, "Date");
		if (!string.IsNullOrWhiteSpace(date))
		{
			int space = date.IndexOf(' ');
			return space > 0 ? date[..space] : date;
		}

		string? commit = FlatpakApplicationInfo.ParseField(output, "Commit");
		return !string.IsNullOrWhiteSpace(commit) && commit.Length >= 8 ? commit[..8] : commit;
	}

	public async Task<OperationResult<LaunchSession>> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (request.Kind != RuntimeKind.Player
			|| !RobloxDeeplink.TryExtract(request.Deeplink.AbsoluteUri, out Uri? extracted)
			|| extracted is null
			|| RobloxDeeplink.GetRuntimeKind(extracted.AbsoluteUri) != RuntimeKind.Player)
			return OperationResult<LaunchSession>.Fail("RuntimeKindMismatch", "Mocktail only runs the Roblox player");

		RuntimeInstallation installation = await FindInstallationAsync(cancellationToken).ConfigureAwait(false);
		if (!installation.Capability.IsAvailable)
			return OperationResult<LaunchSession>.Fail("MocktailUnavailable", installation.Capability.Reason,
				installation.Capability.State);

		if (!await TryCloseMocktailAsync(cancellationToken).ConfigureAwait(false))
			return OperationResult<LaunchSession>.Fail("MocktailCloseFailed", "The current Mocktail session could not be closed before launching", CapabilityState.Experimental);

		Uri normalizedLink = SoberLaunchLink.Normalize(extracted);
		bool isHome = IsDefaultHomeRequest(normalizedLink) || SoberLaunchLink.IsHomeLaunch(normalizedLink);
		bool flatpak = string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal);
		if (flatpak)
		{
			await LinuxFlatpakHost.PrepareSessionEnvironmentAsync(_processes, cancellationToken).ConfigureAwait(false);
			await LinuxFlatpakNvidiaDriver.EnsureInstalledAsync(_processes, StartupStatus, null, cancellationToken).ConfigureAwait(false);
		}

		LinuxSoberLauncher launcher = LauncherCommand;
		bool hasEffects = flatpak
			? (EffectLayerArguments.Count > 0 || NvidiaArguments.Count > 0 || launcher.MangoHud)
			: (NativeEffectEnvironment.Count > 0 || NativeNvidiaEnvironment.Count > 0 || launcher.MangoHud);
		bool disableEffects = false;
		bool extractAppImage = false;
		int launcherProcessId = 0;
		try
		{
			while (true)
			{
				OperationResult<ProcessCommand> built = await BuildLaunchCommandAsync(
					installation, normalizedLink, isHome, flatpak, launcher, disableEffects, extractAppImage, cancellationToken).ConfigureAwait(false);
				if (!built.Succeeded || built.Value is null)
					return OperationResult<LaunchSession>.Fail(built.Failure?.Code ?? "MocktailLaunchFailed",
						built.Failure?.Message ?? "Mocktail command could not be created", built.Failure?.State ?? CapabilityState.Experimental);

				LinuxMocktailStartupMonitor monitor = new(MocktailLogDirectory(flatpak));
				OperationResult<ProcessStartResult> started = await _processes.StartAsync(built.Value, cancellationToken).ConfigureAwait(false);
				if (!started.Succeeded || started.Value is null)
					return OperationResult<LaunchSession>.Fail(started.Failure?.Code ?? "MocktailLaunchFailed",
						started.Failure?.Message ?? "Mocktail did not start", started.Failure?.State ?? CapabilityState.Experimental);

				StartedInThisProcess = true;
				launcherProcessId = started.Value.ProcessId;
				MocktailStartupResult startup = await monitor.WaitAsync(
					started.Value,
					launcher.HostPrefix.Count > 0,
					token => RefreshModAssetsAsync(flatpak, token),
					UpdateStarted,
					cancellationToken).ConfigureAwait(false);
				bool retry = false;
				if (startup.State == MocktailStartupState.TimedOut)
				{
					StartupLog?.Invoke("Mocktail did not finish starting in time, last completed step: " + (startup.Reason ?? "none"));
					retry = RetryAfterTimeout?.Invoke(startup.Reason) == true;
				}
				if (startup.State is MocktailStartupState.Started or MocktailStartupState.Ended
					|| (startup.State == MocktailStartupState.TimedOut && !retry))
				{
					return OperationResult<LaunchSession>.Success(new LaunchSession(
						RuntimeKind.Player,
						installation.Provider,
						started.Value.ProcessId,
						DateTimeOffset.UtcNow,
						installation,
						IsDirectProcess: !flatpak,
						ProcessCompletion: started.Value.Completion));
				}

				string reason = startup.Reason ?? "Mocktail closed before Roblox could start";
				if (!await TryCloseMocktailAsync(cancellationToken).ConfigureAwait(false))
					return OperationResult<LaunchSession>.Fail("MocktailCloseFailed", "Mocktail could not be closed before trying again", CapabilityState.Experimental);
				if (startup.State == MocktailStartupState.RestartRequired)
				{
					StartupLog?.Invoke("Mocktail switched to another Roblox version, restarting it with matching mod files");
					continue;
				}

				if (retry)
				{
					StartupLog?.Invoke("Starting Mocktail again after the timeout");
					continue;
				}

				StartupLog?.Invoke("Mocktail failed during startup: " + reason);
				bool runtimeFailure = startup.PayloadActive || startup.Reason is null || !startup.LogSeen;
				if (!startup.LogSeen && !flatpak && !extractAppImage && IsAppImage(installation.Location))
				{
					extractAppImage = true;
					StartupLog?.Invoke("Starting the Mocktail AppImage again without FUSE");
				}
				else if (runtimeFailure && hasEffects && !disableEffects)
				{
					disableEffects = true;
					StartupStatus?.Invoke("Mocktail stopped with Vulkan effects enabled. Restarting Roblox without effects for this session");
					EffectLayerArguments = [];
					NativeEffectEnvironment = new Dictionary<string, string>();
					EffectLayersDisabled?.Invoke();
				}
				else if (runtimeFailure && UsesOptionalX11Session(flatpak))
				{
					ForceX11Session = false;
					StartupLog?.Invoke("Starting Mocktail again on the native Wayland session");
				}
				else
				{
					return OperationResult<LaunchSession>.Fail("MocktailStartupFailed", reason, CapabilityState.Experimental);
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && launcherProcessId > 0)
		{
			StopProcess(launcherProcessId);
			await TryCloseMocktailAsync(CancellationToken.None).ConfigureAwait(false);
			throw;
		}
	}

	private static async Task<bool> RefreshModAssetsAsync(bool flatpak, CancellationToken cancellationToken)
	{
		if (RebuildModAssets is not { } rebuild
			|| ResolveActivePayloadAssetsDirectory(flatpak) is not { } activeAssets
			|| string.Equals(activeAssets, ModAssetBasePath, StringComparison.Ordinal))
			return false;

		bool usedOverlay = ModAssetContentPath is not null;
		OperationResult rebuilt = await rebuild(cancellationToken).ConfigureAwait(false);
		if (!rebuilt.Succeeded)
			StartupLog?.Invoke("Mod files could not be rebuilt for the active Roblox version: " + (rebuilt.Failure?.Message ?? "unknown error"));
		return usedOverlay || ModAssetContentPath is not null;
	}

	private static bool UsesOptionalX11Session(bool flatpak) =>
		ForceX11Session
		&& GetGraphicsLaunchOptions(flatpak, forceX11Session: true).ForceX11
		&& !GetGraphicsLaunchOptions(flatpak, forceX11Session: false).ForceX11;

	private static bool IsAppImage(string? path) =>
		string.Equals(Path.GetExtension(path), ".AppImage", StringComparison.OrdinalIgnoreCase);

	internal static void StopProcess(int processId)
	{
		try
		{
			using Process process = Process.GetProcessById(processId);
			if (!process.HasExited)
				process.Kill(true);
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
		{
		}
	}

	private async Task<OperationResult<ProcessCommand>> BuildLaunchCommandAsync(
		RuntimeInstallation installation,
		Uri normalizedLink,
		bool isHome,
		bool flatpak,
		LinuxSoberLauncher launcher,
		bool disableEffects,
		bool extractAppImage,
		CancellationToken cancellationToken)
	{
		(Dictionary<string, string> launchEnvironment, bool forceX11, bool unsetEglPlatform) = GetGraphicsLaunchOptions(flatpak, ForceX11Session);

		foreach (KeyValuePair<string, string> perf in PerformanceEnvironment)
		{
			if (!string.IsNullOrWhiteSpace(perf.Key) && !launchEnvironment.ContainsKey(perf.Key))
				launchEnvironment[perf.Key] = perf.Value;
		}

		if (!string.IsNullOrWhiteSpace(ModAssetContentPath) && Directory.Exists(ModAssetContentPath))
		{
			if (!string.IsNullOrWhiteSpace(ModAssetRootPath) && Directory.Exists(ModAssetRootPath))
				launchEnvironment["MOCKTAIL_ASSET_ROOT"] = ModAssetRootPath;
			launchEnvironment["MOCKTAIL_ASSET_PATH"] = ModAssetContentPath;
		}

		if (flatpak)
		{
			(string Scope, string Reference)? selected = await FindFlatpakSelectionAsync(_processes, cancellationToken).ConfigureAwait(false);
			string scope = selected?.Scope ?? (_usesUserFlatpak ? "--user" : "--system");
			string reference = selected?.Reference ?? ApplicationId;

			List<string> flatpakArguments = ["run", scope];
			flatpakArguments.AddRange(LinuxFlatpakHost.GetLaunchEnvironmentArguments());
			if (forceX11)
			{
				flatpakArguments.Add("--nosocket=wayland");
				flatpakArguments.Add("--socket=x11");
			}
			if (unsetEglPlatform)
				flatpakArguments.Add("--unset-env=EGL_PLATFORM");
			foreach (KeyValuePair<string, string> variable in launchEnvironment)
				flatpakArguments.Add("--env=" + variable.Key + "=" + variable.Value);

			if (!disableEffects)
			{
				foreach (string argument in EffectLayerArguments)
					flatpakArguments.Add(argument);
				foreach (string argument in NvidiaArguments)
					flatpakArguments.Add(argument);
			}

			launcher.AppendRunArguments(flatpakArguments, reference, isHome ? new Uri("roblox://experiences/start") : normalizedLink, disableEffects, MocktailProcessName, useLaunchUriFlag: true);

			if (!LinuxFlatpakHost.TryCreateCommand(_processes, flatpakArguments, out ProcessCommand command, false))
				return OperationResult<ProcessCommand>.Fail("FlatpakMissing", "Flatpak is unavailable to launch Mocktail", CapabilityState.RequiresExternalRuntime);

			string flatpakBinary = LinuxFlatpakHost.IsSandboxed ? "flatpak" : command.FileName;
			List<string> wrapped = [flatpakBinary, .. flatpakArguments];
			if (LinuxSoberResources.TryGetLaunchCpuList(out string cpuList))
				wrapped = ["taskset", "--cpu-list", cpuList, .. wrapped];
			if (launcher.HostPrefix.Count > 0)
				wrapped = [.. launcher.HostPrefix, .. wrapped];
			if (wrapped.Count > flatpakArguments.Count + 1
				&& LinuxFlatpakHost.TryCreateHostCommand(_processes, wrapped[0], wrapped.GetRange(1, wrapped.Count - 1), out ProcessCommand wrappedCommand, false))
				command = wrappedCommand;

			return OperationResult<ProcessCommand>.Success(command);
		}

		if (forceX11)
			launchEnvironment["WAYLAND_DISPLAY"] = string.Empty;
		if (unsetEglPlatform && !launchEnvironment.ContainsKey("EGL_PLATFORM"))
			launchEnvironment["EGL_PLATFORM"] = "x11";
		if (!disableEffects)
		{
			foreach (KeyValuePair<string, string> effect in NativeEffectEnvironment)
				launchEnvironment[effect.Key] = effect.Value;
			foreach (KeyValuePair<string, string> nvidia in NativeNvidiaEnvironment)
				launchEnvironment[nvidia.Key] = nvidia.Value;
		}
		launcher.ApplyToNativeEnvironment(launchEnvironment, disableEffects);
		if (extractAppImage)
			launchEnvironment["APPIMAGE_EXTRACT_AND_RUN"] = "1";

		List<string> nativeArgs = [];
		if (!isHome)
		{
			nativeArgs.Add("--launch-uri");
			nativeArgs.Add(normalizedLink.AbsoluteUri);
		}

		List<string> chain = [installation.Location!, .. nativeArgs];
		if (!disableEffects && launcher.MangoHud && !string.IsNullOrWhiteSpace(_processes.FindExecutable("mangohud")))
			chain = ["mangohud", .. chain];
		if (LinuxSoberResources.TryGetLaunchCpuList(out string nativeCpuList) && !string.IsNullOrWhiteSpace(_processes.FindExecutable("taskset")))
			chain = ["taskset", "--cpu-list", nativeCpuList, .. chain];
		if (launcher.HostPrefix.Count > 0)
			chain = [.. launcher.HostPrefix, .. chain];

		return OperationResult<ProcessCommand>.Success(new ProcessCommand(
			chain[0],
			chain.GetRange(1, chain.Count - 1),
			Environment: launchEnvironment,
			OutputFile: NativeOutputFile));
	}

	public static bool IsMocktailRunningNow()
	{
		if (!HostSystem.UsesLinuxHost)
			return false;
		if (GetMocktailProcessIds().Count > 0)
			return true;
		return LinuxFlatpakHost.IsSandboxed && IsRunningOnHost();
	}

	public static IReadOnlyList<int> GetMocktailProcessIds()
	{
		List<int> processIds = [];
		if (!HostSystem.UsesLinuxHost)
			return processIds;
		foreach (int processId in UnixSystem.ProcessIds())
		{
			if (!IsLiveMocktailProcess(processId))
				continue;
			processIds.Add(processId);
		}
		return processIds;
	}

	public static bool TryCloseMocktail()
	{
		try
		{
			return TryCloseMocktailAsync(CancellationToken.None).GetAwaiter().GetResult();
		}
		catch (Exception)
		{
			return false;
		}
	}

	public static async Task<bool> TryCloseMocktailAsync(CancellationToken cancellationToken = default)
	{
		if (!IsMocktailRunningNow())
			return true;

		bool flatpakRunning = LinuxFlatpakHost.IsSandboxed || HasMocktailFlatpakCgroup();
		if (flatpakRunning)
		{
			try
			{
				using Process? killProcess = LinuxFlatpakHost.Start(["kill", ApplicationId]);
				if (killProcess is not null)
				{
					using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
					timeout.CancelAfter(TimeSpan.FromSeconds(5));
					await killProcess.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
				}
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
			}
			catch (Exception)
			{
			}
		}

		foreach (int processId in GetMocktailProcessIds())
			StopProcess(processId);

		using CancellationTokenSource waitTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		waitTimeout.CancelAfter(TimeSpan.FromSeconds(5));
		try
		{
			while (!waitTimeout.IsCancellationRequested)
			{
				if (!IsMocktailRunningNow())
					return true;
				await Task.Delay(150, waitTimeout.Token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
		}

		return !IsMocktailRunningNow();
	}

	private static bool IsRunningOnHost()
	{
		try
		{
			SystemProcessService processes = new();
			if (!LinuxFlatpakHost.TryCreateHostCommand(processes, "sh", ["-c", LiveMocktailProbe], out ProcessCommand command))
				return false;
			using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
			OperationResult<ProcessExecution> result = Task.Run(() => processes.ExecuteAsync(command, timeout.Token)).GetAwaiter().GetResult();
			return result.Succeeded && result.Value is { ExitCode: 0 } && string.Equals(result.Value.StandardOutput.Trim(), "running", StringComparison.Ordinal);
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool HasMocktailFlatpakCgroup()
	{
		foreach (int processId in UnixSystem.ProcessIds())
		{
			if (IsMocktailCgroup(processId) && IsProcessAlive(processId))
				return true;
		}
		return false;
	}

	private static bool IsLiveMocktailProcess(int processId)
	{
		string? comm = UnixSystem.ReadProcFile(processId, "comm")?.Trim();
		if (string.Equals(comm, MocktailProcessName, StringComparison.OrdinalIgnoreCase))
			return IsProcessAlive(processId);
		if (!IsMocktailCgroup(processId) || !IsProcessAlive(processId))
			return false;
		try
		{
			string exe = "/proc/" + processId.ToString(CultureInfo.InvariantCulture) + "/exe";
			string? target = new FileInfo(exe).LinkTarget;
			return !string.IsNullOrWhiteSpace(target)
				&& string.Equals(Path.GetFileName(target), MocktailProcessName, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception)
		{
			return false;
		}
	}

	internal static bool IsProcessAlive(int processId)
	{
		string? status = UnixSystem.ReadProcFile(processId, "stat");
		if (status is null)
			return false;
		int state = status.LastIndexOf(')') + 2;
		return state >= 2 && state < status.Length && status[state] is not ('Z' or 'X');
	}

	private static bool IsMocktailCgroup(int processId) =>
		UnixSystem.ReadProcFile(processId, "cgroup")?.Contains(ApplicationId, StringComparison.OrdinalIgnoreCase) == true;

	private static (Dictionary<string, string> Environment, bool ForceX11, bool UnsetEglPlatform) GetGraphicsLaunchOptions(bool flatpak, bool forceX11Session)
	{
		Dictionary<string, string> variables = new(StringComparer.Ordinal);
		bool hasWayland = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
		bool hasDisplay = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
		string? explicitDriver = Environment.GetEnvironmentVariable("SDL_VIDEODRIVER");
		if (string.IsNullOrWhiteSpace(explicitDriver))
			explicitDriver = Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER");

		bool nvidiaActive = IsProprietaryNvidiaActive();
		bool forceX11 = false;

		if (forceX11Session && hasWayland && hasDisplay && string.IsNullOrWhiteSpace(explicitDriver))
		{
			variables["SDL_VIDEODRIVER"] = "x11";
			forceX11 = true;
		}

		if (nvidiaActive && hasWayland)
		{
			if (string.IsNullOrWhiteSpace(explicitDriver) && !forceX11)
			{
				if (hasDisplay)
				{
					variables["SDL_VIDEODRIVER"] = "x11";
					forceX11 = true;
				}
				else
				{
					variables["SDL_VIDEODRIVER"] = "wayland";
				}
			}

			if (Environment.GetEnvironmentVariable("__NV_DISABLE_EXPLICIT_SYNC") is null)
				variables["__NV_DISABLE_EXPLICIT_SYNC"] = "1";
		}

		bool usingX11 = forceX11
			|| string.Equals(explicitDriver, "x11", StringComparison.OrdinalIgnoreCase)
			|| (!hasWayland && hasDisplay);
		bool unsetEglPlatform = forceX11
			|| (usingX11 && string.Equals(Environment.GetEnvironmentVariable("EGL_PLATFORM"), "wayland", StringComparison.OrdinalIgnoreCase));

		string backend = ResolveConfiguredGraphicsBackend(flatpak);
		bool usesEglBackend = !string.Equals(backend, "direct-vulkan", StringComparison.OrdinalIgnoreCase);

		if (nvidiaActive
			&& usesEglBackend
			&& string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("__EGL_VENDOR_LIBRARY_FILENAMES"))
			&& string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MOCKTAIL_EGL_LIBRARY"))
			&& string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MOCKTAIL_ANGLE_LIB_DIR")))
		{
			string? mesaVendorFile = ResolveMesaEglVendorFile(flatpak);
			if (!string.IsNullOrWhiteSpace(mesaVendorFile))
			{
				variables["__EGL_VENDOR_LIBRARY_FILENAMES"] = mesaVendorFile;
				if (usingX11
					&& HasVulkanIcd(flatpak)
					&& string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MESA_LOADER_DRIVER_OVERRIDE"))
					&& string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GALLIUM_DRIVER")))
				{
					variables["MESA_LOADER_DRIVER_OVERRIDE"] = "zink";
					variables["GALLIUM_DRIVER"] = "zink";
				}
			}
		}

		return (variables, forceX11, unsetEglPlatform);
	}

	private static bool IsProprietaryNvidiaActive()
	{
		if (!HasProprietaryNvidiaDriver())
			return false;
		bool hasNonNvidiaGpu = LinuxGpuCatalog.Cards.Any(static card =>
			!string.Equals(card.VendorId, "10de", StringComparison.OrdinalIgnoreCase));
		if (!hasNonNvidiaGpu)
			return true;
		if (string.Equals(Environment.GetEnvironmentVariable("__NV_PRIME_RENDER_OFFLOAD"), "1", StringComparison.Ordinal)
			|| string.Equals(Environment.GetEnvironmentVariable("__GLX_VENDOR_LIBRARY_NAME"), "nvidia", StringComparison.OrdinalIgnoreCase))
			return true;
		return LinuxGpuCatalog.Cards.Any(static card =>
			card.IsPrimary && string.Equals(card.VendorId, "10de", StringComparison.OrdinalIgnoreCase));
	}

	private static bool HasProprietaryNvidiaDriver()
	{
		try
		{
			if (!Directory.Exists("/sys/class/drm"))
				return false;
			foreach (string cardDirectory in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
			{
				string name = Path.GetFileName(cardDirectory);
				if (name.Length <= 4 || name.Contains('-'))
					continue;
				string driverLink = Path.Combine(cardDirectory, "device", "driver");
				string? target = new DirectoryInfo(driverLink).LinkTarget;
				if (!string.IsNullOrWhiteSpace(target)
					&& string.Equals(Path.GetFileName(target), "nvidia", StringComparison.OrdinalIgnoreCase))
					return true;
			}
		}
		catch (Exception)
		{
		}
		return false;
	}

	private static string ResolveConfiguredGraphicsBackend(bool flatpak)
	{
		string? envBackend = Environment.GetEnvironmentVariable("MOCKTAIL_GRAPHICS_BACKEND")?.Trim();
		if (!string.IsNullOrWhiteSpace(envBackend))
			return envBackend.ToLowerInvariant();
		try
		{
			string yamlPath = Path.Combine(MocktailConfigRoot(flatpak), "config.yaml");
			if (!File.Exists(yamlPath))
				return "direct-vulkan";
			bool inGraphics = false;
			foreach (string rawLine in File.ReadLines(yamlPath))
			{
				string trimmed = rawLine.Trim();
				if (trimmed.Length == 0 || trimmed.StartsWith('#'))
					continue;
				int indent = 0;
				while (indent < rawLine.Length && rawLine[indent] == ' ')
					indent++;
				if (indent == 0)
				{
					inGraphics = string.Equals(trimmed, "graphics:", StringComparison.Ordinal);
					continue;
				}
				if (!inGraphics || indent != 2 || !trimmed.StartsWith("backend:", StringComparison.Ordinal))
					continue;
				string value = trimmed["backend:".Length..].Trim();
				int commentIndex = value.IndexOf('#');
				if (commentIndex >= 0)
					value = value[..commentIndex].Trim();
				value = value.Trim('"', '\'').Trim();
				if (value.Length > 0)
					return value.ToLowerInvariant();
			}
		}
		catch (Exception)
		{
		}
		return "direct-vulkan";
	}

	private static string? ResolveMesaEglVendorFile(bool flatpak)
	{
		if (flatpak)
		{
			string triplet = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
				? "aarch64-linux-gnu"
				: "x86_64-linux-gnu";
			return "/usr/lib/" + triplet + "/GL/glvnd/egl_vendor.d/50_mesa.json";
		}

		string[] directories = ["/usr/share/glvnd/egl_vendor.d", "/etc/glvnd/egl_vendor.d"];
		foreach (string directory in directories)
		{
			string preferred = Path.Combine(directory, "50_mesa.json");
			if (File.Exists(preferred))
				return preferred;
		}
		foreach (string directory in directories)
		{
			try
			{
				if (!Directory.Exists(directory))
					continue;
				foreach (string file in Directory.EnumerateFiles(directory, "*mesa*.json").OrderBy(static p => p, StringComparer.Ordinal))
					return file;
			}
			catch (Exception)
			{
			}
		}
		return null;
	}

	private static bool HasVulkanIcd(bool flatpak)
	{
		if (flatpak)
			return true;
		string[] directories = ["/usr/share/vulkan/icd.d", "/etc/vulkan/icd.d", "/usr/local/share/vulkan/icd.d"];
		foreach (string directory in directories)
		{
			try
			{
				if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.json").Any())
					return true;
			}
			catch (Exception)
			{
			}
		}
		return false;
	}

	public static string MocktailFlatpakRoot() => Path.Combine(GetHome(), ".var", "app", ApplicationId);

	public static string MocktailConfigRoot(bool flatpak)
	{
		string home = GetHome();
		if (flatpak)
			return Path.Combine(home, ".var", "app", ApplicationId, "config", "mocktail");
		string configHome = GetXdgHome("XDG_CONFIG_HOME", Path.Combine(home, ".config"));
		return Path.Combine(configHome, "mocktail");
	}

	public static string? GetInstalledRobloxVersion(bool flatpak)
	{
		try
		{
			string current = Path.Combine(MocktailDataRoot(flatpak), "current.json");
			if (!File.Exists(current))
				return null;
			using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(current));
			return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
				&& document.RootElement.TryGetProperty("version_name", out System.Text.Json.JsonElement version)
				&& version.ValueKind == System.Text.Json.JsonValueKind.String
				&& !string.IsNullOrWhiteSpace(version.GetString())
				? version.GetString()
				: null;
		}
		catch (Exception)
		{
			return null;
		}
	}

	public static string MocktailDataRoot(bool flatpak)
	{
		string home = GetHome();
		if (flatpak)
			return Path.Combine(home, ".var", "app", ApplicationId, "data", "mocktail");
		string dataHome = GetXdgHome("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
		return Path.Combine(dataHome, "mocktail");
	}

	public static string MocktailCacheRoot(bool flatpak)
	{
		string home = GetHome();
		if (flatpak)
			return Path.Combine(home, ".var", "app", ApplicationId, "cache", "mocktail");
		string cacheHome = GetXdgHome("XDG_CACHE_HOME", Path.Combine(home, ".cache"));
		return Path.Combine(cacheHome, "mocktail");
	}

	public static string MocktailCookiePath(bool flatpak) => Path.Combine(MocktailDataRoot(flatpak), "auth", "roblox.cookie");

	public static string MocktailAndroidDataRoot(bool flatpak) => Path.Combine(MocktailDataRoot(flatpak), "android", "data");

	public static string MocktailGlobalSettingsPath(bool flatpak) =>
		Path.Combine(MocktailAndroidDataRoot(flatpak), "files", "appData", "GlobalBasicSettings_13.xml");

	public static IReadOnlyList<string> MocktailLogDirectories()
	{
		string home = GetHome();
		string stateHome = GetXdgHome("XDG_STATE_HOME", Path.Combine(home, ".local", "state"));
		return
		[
			Path.Combine(stateHome, "mocktail", "logs"),
			Path.Combine(home, ".var", "app", ApplicationId, ".local", "state", "mocktail", "logs"),
		];
	}

	private static string NativeOutputFile => Path.Combine(
		GetXdgHome("XDG_STATE_HOME", Path.Combine(GetHome(), ".local", "state")),
		"voidstrap",
		"runtime",
		"mocktail-output.txt");

	public static string MocktailLogDirectory(bool flatpak)
	{
		string home = GetHome();
		if (flatpak)
			return Path.Combine(home, ".var", "app", ApplicationId, ".local", "state", "mocktail", "logs");
		string stateHome = GetXdgHome("XDG_STATE_HOME", Path.Combine(home, ".local", "state"));
		return Path.Combine(stateHome, "mocktail", "logs");
	}

	private string? ResolveExecutable()
	{
		if (!string.IsNullOrWhiteSpace(_configuredExecutable) && File.Exists(_configuredExecutable))
			return _configuredExecutable;
		string? fromPath = _processes.FindExecutable("mocktail");
		return !string.IsNullOrWhiteSpace(fromPath) && File.Exists(fromPath) ? fromPath : null;
	}

	private bool ShouldUseFlatpakData()
	{
		if (ResolveExecutable() is not null)
			return false;
		string home = GetHome();
		string userFlatpak = Environment.GetEnvironmentVariable("FLATPAK_USER_DIR") is { Length: > 0 } custom
			? custom
			: Path.Combine(home, ".local", "share", "flatpak");
		if (Directory.Exists(Path.Combine(userFlatpak, "app", ApplicationId, "current", "active"))
			|| Directory.Exists(Path.Combine("/var", "lib", "flatpak", "app", ApplicationId, "current", "active")))
			return true;
		if (File.Exists(LinuxMocktailInstaller.ManagedExecutablePath))
			return false;
		return Directory.Exists(Path.Combine(home, ".var", "app", ApplicationId));
	}

	private static string GetHome()
	{
		string? home = Environment.GetEnvironmentVariable("HOME");
		return !string.IsNullOrWhiteSpace(home) && Path.IsPathFullyQualified(home)
			? home
			: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
	}

	private static string GetXdgHome(string name, string fallback)
	{
		string? value = Environment.GetEnvironmentVariable(name);
		return !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value) ? value : fallback;
	}

	private static bool IsDefaultHomeRequest(Uri uri)
	{
		if (!uri.Scheme.Equals("roblox", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(uri.Query))
			return false;

		string path = uri.AbsolutePath.TrimEnd('/');
		return (uri.Host.Equals("experiences", StringComparison.OrdinalIgnoreCase)
				&& path.Equals("/start", StringComparison.OrdinalIgnoreCase))
			|| (string.IsNullOrEmpty(uri.Host)
				&& path.Equals("/experiences/start", StringComparison.OrdinalIgnoreCase));
	}

	private static RuntimeInstallation Missing(string reason, CapabilityState state) => new(
		RuntimeKind.Player,
		"Mocktail",
		null,
		null,
		MocktailDataRoot(false),
		new CapabilityDescriptor(FeatureId.RobloxPlayer, state, reason,
			"Install Mocktail from https://mocktail.bigrat.space/", IsExperimental: state == CapabilityState.Experimental));
}
