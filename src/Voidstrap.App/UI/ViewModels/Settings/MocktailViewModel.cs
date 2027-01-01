using System.Globalization;
using System.Runtime.CompilerServices;
using Voidstrap.Platform.Linux;
using Voidstrap.Resources;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class MocktailViewModel : NotifyPropertyChangedViewModel
{
	public sealed record Choice(string Value, string Display);

	private static readonly string[] FrameRates = { "-1", "display", "unlimited", "30", "60", "90", "120", "144", "165", "240" };
	private static readonly string[] MemoryLimits = { "0", "4096", "6144", "8192", "12288", "16384" };

	private MocktailYaml _yaml = new(string.Empty);
	private string _configPath = string.Empty;

	public MocktailViewModel()
	{
		_ = LoadAsync();
	}

	public string ConfigPath
	{
		get => _configPath;
		private set => SetProperty(ref _configPath, value);
	}

	public bool HighPerformanceEngine
	{
		get => App.Settings.Prop.MocktailHighPerformanceEngine;
		set
		{
			if (App.Settings.Prop.MocktailHighPerformanceEngine == value)
				return;
			App.Settings.Prop.MocktailHighPerformanceEngine = value;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(HighPerformanceEngine));
			OnPropertyChanged(nameof(IsBuiltInPerformancePresetActive));
		}
	}

	public bool HighPerformancePowerBoost
	{
		get => App.Settings.Prop.MocktailHighPerformancePowerBoost;
		set
		{
			if (App.Settings.Prop.MocktailHighPerformancePowerBoost == value)
				return;
			App.Settings.Prop.MocktailHighPerformancePowerBoost = value;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(HighPerformancePowerBoost));
		}
	}

	public bool HighPerformanceDriverBoost
	{
		get => App.Settings.Prop.MocktailHighPerformanceDriverBoost;
		set
		{
			if (App.Settings.Prop.MocktailHighPerformanceDriverBoost == value)
				return;
			App.Settings.Prop.MocktailHighPerformanceDriverBoost = value;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(HighPerformanceDriverBoost));
		}
	}

	public bool HighPerformanceLowLatency
	{
		get => App.Settings.Prop.MocktailHighPerformanceLowLatency;
		set
		{
			if (App.Settings.Prop.MocktailHighPerformanceLowLatency == value)
				return;
			App.Settings.Prop.MocktailHighPerformanceLowLatency = value;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(HighPerformanceLowLatency));
		}
	}

	public bool IsBuiltInPerformancePresetActive => !HighPerformanceEngine;

	public string Launcher
	{
		get => App.Settings.Prop.SoberLauncher;
		set
		{
			string resolved = (value ?? string.Empty).Trim();
			if (string.Equals(App.Settings.Prop.SoberLauncher, resolved, StringComparison.Ordinal))
				return;
			App.Settings.Prop.SoberLauncher = resolved;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(Launcher));
		}
	}

	public bool PreferXWayland
	{
		get => App.Settings.Prop.SoberPreferXWayland;
		set
		{
			if (App.Settings.Prop.SoberPreferXWayland == value)
				return;
			App.Settings.Prop.SoberPreferXWayland = value;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(PreferXWayland));
		}
	}

	public bool AutoFullscreen
	{
		get => App.Settings.Prop.SoberAutoFullscreen;
		set
		{
			if (App.Settings.Prop.SoberAutoFullscreen == value)
				return;
			App.Settings.Prop.SoberAutoFullscreen = value;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(AutoFullscreen));
		}
	}

	public IReadOnlyList<Choice> SharpnessChoices =>
	[
		new Choice("0", L("Off")),
		new Choice("30", Strings.Menu_Mocktail_Sharpness_Light),
		new Choice("50", Strings.Menu_Mocktail_Sharpness_Medium),
		new Choice("75", Strings.Menu_Mocktail_Sharpness_Strong),
		new Choice("100", Strings.Menu_Mocktail_Sharpness_Maximum),
	];

	public string Sharpness
	{
		get => App.Settings.Prop.SoberSharpness.ToString(CultureInfo.InvariantCulture);
		set
		{
			if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
				parsed = 0;
			int clamped = Math.Clamp(parsed, 0, 100);
			if (App.Settings.Prop.SoberSharpness == clamped)
				return;
			App.Settings.Prop.SoberSharpness = clamped;
			App.Settings.SaveDeferred();
			OnPropertyChanged(nameof(Sharpness));
		}
	}

	// ---- Choices ----
	public IReadOnlyList<Choice> DeviceChoices { get; } = new Choice[] { new("pc-windows-11", L("DevicePc")), new("mobile-pixel-7", L("DeviceMobile")), new("console-ps5", L("DeviceConsole")) };
	public IReadOnlyList<Choice> ThemeChoices { get; } = new Choice[] { new("roblox", L("RobloxDefault")), new("dark", L("Dark")), new("light", L("Light")), new("system", L("System")) };
	public IReadOnlyList<Choice> BackendChoices { get; } = new Choice[] { new("direct-vulkan", "Vulkan"), new("opengl", "OpenGL"), new("system", L("System")), new("angle-vulkan", "Vulkan (ANGLE)") };
	public IReadOnlyList<Choice> AutoOnOffChoices { get; } = new Choice[] { new("auto", L("Auto")), new("on", L("On")), new("off", L("Off")) };
	public IReadOnlyList<Choice> PresentModeChoices { get; } = new Choice[] { new("auto", L("Auto")), new("fifo", "FIFO"), new("mailbox", "Mailbox"), new("immediate", L("Immediate")) };
	public IReadOnlyList<Choice> PhysicsChoices { get; } = new Choice[] { new("auto", L("Auto")), new("latency", L("Latency")), new("throughput", L("Throughput")) };
	public IReadOnlyList<Choice> SourceChoices { get; } = new Choice[] { new("auto", L("Auto")), new("apk-pure", "APKPure") };

	public IReadOnlyList<Choice> FrameRateChoices => WithCurrent(
		FrameRates.Select(v => new Choice(v, v switch { "-1" => L("Default"), "display" => L("Display"), "unlimited" => L("Unlimited"), _ => v + " FPS" })),
		FrameRateLimit);

	public IReadOnlyList<Choice> MemoryChoices => WithCurrent(
		MemoryLimits.Select(v => new Choice(v, v == "0" ? L("Off") : v + " MiB")),
		MemoryLimit);

	// ---- General ----
	public string Device { get => _yaml.Get("device") ?? "pc-windows-11"; set => Put("device", value); }
	public bool Headless { get => B("runtime.headless", false); set => Put("runtime.headless", value); }
	public string Theme { get => S("appearance.theme", "roblox"); set => Put("appearance.theme", value); }
	public bool UseLibsecret { get => B("auth.use_libsecret", false); set => Put("auth.use_libsecret", value); }

	// ---- Graphics ----
	public string GraphicsBackend { get => S("graphics.backend", "direct-vulkan"); set => Put("graphics.backend", value); }
	public string FrameRateLimit
	{
		get => S("graphics.frame_rate_limit", "-1");
		set
		{
			if (string.Equals(value, "unlimited", StringComparison.OrdinalIgnoreCase))
			{
				App.Settings.Prop.FpsUnlockerEnabled = true;
				App.Settings.SaveDeferred();
				if (App.GlobalSettings.SetProperty("FramerateCap", 9999))
					App.GlobalSettings.Save();
				Put("graphics.frame_rate_limit", "unlimited", name: nameof(FrameRateLimit));
				Put("graphics.vsync", "off", name: nameof(VSync));
				Put("graphics.present_mode", "auto", name: nameof(PresentMode));
				return;
			}

			if (!string.Equals(value, "-1", StringComparison.Ordinal) && MocktailConfiguration.IsFpsUncapActive())
			{
				App.Settings.Prop.FpsUnlockerEnabled = false;
				App.Settings.SaveDeferred();
			}

			Put("graphics.frame_rate_limit", value);
		}
	}

	public void RefreshFromDisk() => _ = LoadAsync();
	public string VSync { get => S("graphics.vsync", "auto"); set => Put("graphics.vsync", value); }
	public string PresentMode { get => S("graphics.present_mode", "auto"); set => Put("graphics.present_mode", value); }

	// ---- Performance ----
	public bool MultithreadedRendering { get => B("performance.multithreaded_rendering", false); set => Put("performance.multithreaded_rendering", value); }
	public string PhysicsWorkerMode { get => S("performance.physics_worker_mode", "throughput"); set => Put("performance.physics_worker_mode", value); }
	public string MemoryLimit { get => S("performance.memory_limit_mb", "0"); set => Put("performance.memory_limit_mb", value); }
	public string GameMode { get => S("performance.gamemode", "auto"); set => Put("performance.gamemode", value); }

	// ---- Audio ----
	public string AudioOutput { get => S("audio.output_device", "default"); set => PutText("audio.output_device", value, "default"); }
	public string AudioInput { get => S("audio.input_device", "default"); set => PutText("audio.input_device", value, "default"); }

	// ---- Window ----
	public string WindowWidth { get => S("window.width", "1280"); set => PutInt("window.width", value, 320, 16384); }
	public string WindowHeight { get => S("window.height", "720"); set => PutInt("window.height", value, 240, 16384); }
	public string WindowTitle { get => S("window.title", "Roblox"); set => PutText("window.title", value, "Roblox", quote: true); }
	public bool HighDpi { get => B("window.high_dpi", false); set => Put("window.high_dpi", value); }

	// ---- Network ----
	public bool UseSystemProxy { get => B("network.use_system_proxy", false); set => Put("network.use_system_proxy", value); }
	public string CaBundle { get => S("network.ca_bundle", string.Empty); set => PutOptional("network.ca_bundle", value, quote: true); }
	public string ProxyPort { get => S("network.proxy_port", string.Empty); set => PutOptional("network.proxy_port", value, 1, 65535); }
	public string ProxyHost
	{
		get => S("network.proxy_host", string.Empty);
		set
		{
			if (value?.Contains("://", StringComparison.Ordinal) == true)
				OnPropertyChanged(nameof(ProxyHost));
			else
				PutOptional("network.proxy_host", value);
		}
	}

	// ---- Updates ----
	public bool AutomaticUpdates { get => B("updates.automatic", true); set => Put("updates.automatic", value); }
	public string UpdateSource { get => S("updates.source", "apk-pure"); set => Put("updates.source", value); }
	public bool LaunchAfterUpdate { get => B("updates.launch_after_update", false); set => Put("updates.launch_after_update", value); }

	// ---- Integrations ----
	public bool Fleasion { get => B("integrations.fleasion.enabled", false); set => Put("integrations.fleasion.enabled", value); }

	// ---- Plumbing ----
	private static string L(string key) => Strings.ResourceManager.GetString("Menu.Mocktail.Choice." + key, Strings.Culture) ?? key;

	private bool B(string path, bool fallback) => _yaml.Get(path) is { } v ? v.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;

	private string S(string path, string fallback) => _yaml.Get(path) is { Length: > 0 } v ? v : fallback;

	private static IReadOnlyList<Choice> WithCurrent(IEnumerable<Choice> choices, string current)
	{
		List<Choice> list = choices.ToList();
		if (!list.Any(c => c.Value == current))
			list.Add(new Choice(current, current));
		return list;
	}

	private void Put(string path, bool value, [CallerMemberName] string? name = null)
		=> Put(path, value ? "true" : "false", false, name);

	private void Put(string path, string? value, bool quote = false, [CallerMemberName] string? name = null)
	{
		if (value is null)
			return;
		_yaml.Set(path, value, quote);
		OnPropertyChanged(name);
		QueueSave();
	}

	private void PutText(string path, string? value, string fallback, bool quote = false, [CallerMemberName] string? name = null)
		=> Put(path, string.IsNullOrWhiteSpace(value) ? fallback : value.Trim(), quote, name);

	private void PutInt(string path, string? value, int min, int max, [CallerMemberName] string? name = null)
	{
		if (int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= min && number <= max)
			Put(path, number.ToString(CultureInfo.InvariantCulture), false, name);
		else
			OnPropertyChanged(name);
	}

	private void PutOptional(string path, string? value, int min = 0, int max = 0, bool quote = false, [CallerMemberName] string? name = null)
	{
		string text = value?.Trim() ?? string.Empty;
		if (text.Length == 0)
		{
			_yaml.Set(path, null);
			OnPropertyChanged(name);
			QueueSave();
		}
		else if (max == 0)
			Put(path, text, quote, name);
		else
			PutInt(path, text, min, max, name);
	}

	private void QueueSave()
	{
		if (string.IsNullOrWhiteSpace(ConfigPath))
			return;
		MocktailConfiguration.QueueSave(ConfigPath, _yaml.ToString());
	}

	private async Task LoadAsync()
	{
		if (!Voidstrap.Utility.Platform.IsLinux)
			return;

		try
		{
			MocktailConfiguration.ConfigLocation location = await MocktailConfiguration.ResolveAsync().ConfigureAwait(true);
			ConfigPath = location.YamlPath;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
		{
			App.Logger?.WriteWarning("MocktailViewModel::Load", ex.Message);
			ConfigPath = LinuxMocktailRuntimeProvider.MocktailConfigRoot(false) + Path.DirectorySeparatorChar + "config.yaml";
		}

		try
		{
			string text = File.Exists(ConfigPath)
				? await File.ReadAllTextAsync(ConfigPath).ConfigureAwait(true)
				: MocktailConfiguration.ReadExampleConfiguration();
			_yaml = new MocktailYaml(text);
			if (!string.Equals(_yaml.Get("integrations.discord_rpc.enabled"), "false", StringComparison.OrdinalIgnoreCase))
			{
				_yaml.Set("integrations.discord_rpc.enabled", "false");
				QueueSave();
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			App.Logger?.WriteWarning("MocktailViewModel::Load", ex.Message);
		}
		OnPropertyChanged(string.Empty);
	}
}
