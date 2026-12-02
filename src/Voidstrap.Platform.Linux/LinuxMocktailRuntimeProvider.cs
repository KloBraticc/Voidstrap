using System.Runtime.InteropServices;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public sealed class LinuxMocktailRuntimeProvider : IRobloxRuntimeProvider
{
	public const string ApplicationId = "space.bigrat.mocktail";
	private readonly IProcessService _processes;
	private string _configuredExecutable = string.Empty;
	private bool _usesFlatpak;

	public LinuxMocktailRuntimeProvider(IProcessService processes)
	{
		_processes = processes ?? throw new ArgumentNullException(nameof(processes));
	}

	public RuntimeKind Kind => RuntimeKind.Player;

	public bool UsesFlatpak => _usesFlatpak || ShouldUseFlatpakData();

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
		try
		{
			_configuredExecutable = string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFullPath(path.Trim());
		}
		catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
		{
			_configuredExecutable = string.Empty;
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
			return new RuntimeInstallation(
				RuntimeKind.Player,
				"Mocktail",
				null,
				executable,
				MocktailDataRoot(false),
				new CapabilityDescriptor(FeatureId.RobloxPlayer, CapabilityState.Available, "Mocktail is installed"));
		}

		if (OperatingSystem.IsLinux() && LinuxFlatpakHost.TryCreateCommand(_processes, ["info", ApplicationId], out ProcessCommand command))
		{
			OperationResult<ProcessExecution> result = await _processes.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
			if (result.Succeeded && result.Value?.ExitCode == 0)
			{
				_usesFlatpak = true;
				return new RuntimeInstallation(
					RuntimeKind.Player,
					"Mocktail (Flatpak)",
					null,
					ApplicationId,
					MocktailDataRoot(true),
					new CapabilityDescriptor(FeatureId.RobloxPlayer, HostSystem.IsFreeBSD ? CapabilityState.Experimental : CapabilityState.Available,
						"Mocktail is installed", IsExperimental: HostSystem.IsFreeBSD || RuntimeInformation.ProcessArchitecture == Architecture.Arm64));
			}
		}
		_usesFlatpak = false;

		return Missing("Install Mocktail or select its executable in Integrations.", CapabilityState.RequiresExternalRuntime);
	}

	public async Task<OperationResult<LaunchSession>> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (request.Kind != RuntimeKind.Player || RobloxDeeplink.GetRuntimeKind(request.Deeplink.AbsoluteUri) != RuntimeKind.Player)
			return OperationResult<LaunchSession>.Fail("RuntimeKindMismatch", "Mocktail only runs the Roblox player");

		RuntimeInstallation installation = await FindInstallationAsync(cancellationToken).ConfigureAwait(false);
		if (!installation.Capability.IsAvailable)
			return OperationResult<LaunchSession>.Fail("MocktailUnavailable", installation.Capability.Reason,
				installation.Capability.State);

		List<string> arguments = [];
		if (!IsDefaultHomeRequest(request.Deeplink))
		{
			arguments.Add("--launch-uri");
			arguments.Add(request.Deeplink.AbsoluteUri);
		}

		ProcessCommand command;
		(Dictionary<string, string> launchEnvironment, bool forceX11) = GetNvidiaWaylandLaunchOptions();
		if (string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal))
		{
			List<string> flatpakArguments = ["run"];
			if (forceX11)
			{
				flatpakArguments.Add("--nosocket=wayland");
				flatpakArguments.Add("--socket=x11");
			}
			foreach (KeyValuePair<string, string> variable in launchEnvironment)
				flatpakArguments.Add("--env=" + variable.Key + "=" + variable.Value);
			flatpakArguments.Add(ApplicationId);
			flatpakArguments.AddRange(arguments);
			if (!LinuxFlatpakHost.TryCreateCommand(_processes, flatpakArguments, out command))
				return OperationResult<LaunchSession>.Fail("FlatpakMissing", "Flatpak is unavailable to launch Mocktail", CapabilityState.RequiresExternalRuntime);
		}
		else
		{
			command = new ProcessCommand(installation.Location!, arguments, Environment: launchEnvironment);
		}

		OperationResult<ProcessStartResult> started = await _processes.StartAsync(command, cancellationToken).ConfigureAwait(false);
		if (!started.Succeeded || started.Value is null)
			return OperationResult<LaunchSession>.Fail(started.Failure?.Code ?? "MocktailLaunchFailed",
				started.Failure?.Message ?? "Mocktail did not start", started.Failure?.State ?? CapabilityState.Experimental);

		return OperationResult<LaunchSession>.Success(new LaunchSession(
			RuntimeKind.Player,
			installation.Provider,
			started.Value.ProcessId,
			DateTimeOffset.UtcNow,
			installation,
			IsDirectProcess: !string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal),
			ProcessCompletion: started.Value.Completion));
	}

	private static (Dictionary<string, string> Environment, bool ForceX11) GetNvidiaWaylandLaunchOptions()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
			|| !LinuxGpuCatalog.Cards.Any(static card => string.Equals(card.VendorId, "10de", StringComparison.OrdinalIgnoreCase)))
		{
			return ([], false);
		}

		Dictionary<string, string> variables = new(StringComparer.Ordinal);
		bool hasExplicitDriver = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SDL_VIDEODRIVER"))
			|| !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER"));
		bool forceX11 = false;

		if (!hasExplicitDriver)
		{
			// libEGL_nvidia segfaults on Wayland when Roblox destroys/recreates RenderView; prefer XWayland when available.
			if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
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

		return (variables, forceX11);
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
