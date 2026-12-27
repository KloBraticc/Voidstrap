using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Core;
using Voidstrap.Platform;

namespace Voidstrap.Platform.Linux;

public sealed record LinuxEffectOptions(
	bool Enabled = false,
	string? AntiAliasing = null,
	bool AntiAliasingUltra = false,
	bool Sharpening = false,
	float SharpnessAmount = 0.4f,
	string? GradingShader = null,
	string? HomepageShader = null,
	string? HomepageMediaPath = null,
	int FrameGenMultiplier = 0,
	IReadOnlyList<string>? ReShadeEffects = null,
	string? ReShadeShaderPath = null,
	string? ReShadeTexturePath = null,
	bool DepthCapture = false,
	string? OverlayLayerDirectory = null,
	bool ReShade = false)
{
	public bool WantsOverlay => !string.IsNullOrWhiteSpace(OverlayLayerDirectory);

	public bool WantsShaders =>
		!string.IsNullOrWhiteSpace(AntiAliasing)
		|| Sharpening
		|| !string.IsNullOrWhiteSpace(GradingShader)
		|| !string.IsNullOrWhiteSpace(HomepageShader)
		|| ReShadeEffects is { Count: > 0 };
}

public sealed record LinuxEffectLayerState(bool ShaderLayerInstalled, bool FrameGenLayerInstalled);

public static class LinuxEffectLayers
{
	public const string ShaderLayerId = "org.freedesktop.Platform.VulkanLayer.vkBasalt";

	public const string FrameGenLayerId = "org.freedesktop.Platform.VulkanLayer.lsfgvk";

	public const string MangoHudLayerId = "org.freedesktop.Platform.VulkanLayer.MangoHud";

	public const string DefaultLayerBranch = "25.08";

	public const string OverlayLayerName = "VK_LAYER_VOIDSTRAP_reshade";

	public const string OverlayLibraryName = "libvoidstrap_reshade.so";

	public const string OverlayManifestName = "voidstrap_reshade.json";

	public const string OverlaySoberWrapperName = "reshade-sober-launch.sh";

	private const string OverlayMenuVariable = "VOIDSTRAP_RESHADE_MENU";

	// Sober only loads Vulkan layers from trusted system paths and is killed in
	// vkCreateInstance when a layer comes from the home directory. The Vulkan
	// extension directory is a writable tmpfs inside its sandbox, so a launch
	// script copies the layer there first.
	public const string OverlaySoberLayerDirectory = "/usr/lib/extensions/vulkan/VoidstrapReShade";

	// Without any Vulkan layer from Flatpak that directory is read-only.
	public static bool SoberAcceptsOverlay => IsInstalled(ShaderLayerId) || IsInstalled(MangoHudLayerId) || IsInstalled(FrameGenLayerId);

	private const string VulkanLayerExtension = "org.freedesktop.Platform.VulkanLayer";

	private const string RemoteName = "flathub";

	private const string RemoteUrl = "https://dl.flathub.org/repo/flathub.flatpakrepo";

	private static readonly object BranchGate = new();

	private static readonly Dictionary<string, string?> BranchByApp = new(StringComparer.Ordinal);

	public static string LayerBranch => GetLayerBranch(null);

	public static string GetLayerBranch(string? flatpakAppId)
	{
		string key = string.IsNullOrWhiteSpace(flatpakAppId) ? string.Empty : flatpakAppId;
		lock (BranchGate)
		{
			if (BranchByApp.TryGetValue(key, out string? cached) && cached is not null)
				return cached;

			string? resolved = ResolveLayerBranch(string.IsNullOrWhiteSpace(flatpakAppId) ? null : flatpakAppId);
			if (resolved is null)
				return DefaultLayerBranch;

			BranchByApp[key] = resolved;
			return resolved;
		}
	}

	private static string FlatpakArchitecture => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";

	public static string ConfigDirectory
	{
		get
		{
			string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			string state = Environment.GetEnvironmentVariable("XDG_STATE_HOME") ?? Path.Combine(home, ".local", "state");
			return Path.Combine(state, "voidstrap", "runtime", "effects");
		}
	}

	public static string ConfigFile => Path.Combine(ConfigDirectory, "vkBasalt.conf");

	public static string GradingShaderFile => Path.Combine(ConfigDirectory, "VoidstrapGrade.fx");

	public static string HomepageShaderFile => Path.Combine(ConfigDirectory, "VoidstrapHomepage.fx");

	public static string HomeScreenSignalFile => Path.Combine(ConfigDirectory, "home-screen");

	public static string HomepageMediaFile(string sourcePath)
	{
		string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
		return Path.Combine(ConfigDirectory, "VoidstrapHomepageMedia" + extension);
	}

	public static bool IsInstalled(string layerId)
	{
		return IsInstalled(layerId, null);
	}

	public static bool IsInstalled(string layerId, string? flatpakAppId)
	{
		return IsNativeInstalled(layerId, flatpakAppId);
	}

	public static bool IsHostVulkanLayerInstalled(string layerId)
	{
		if (string.IsNullOrWhiteSpace(layerId))
			return false;
		string[] needles = layerId switch
		{
			ShaderLayerId => ["vkBasalt", "vkbasalt"],
			MangoHudLayerId => ["MangoHud", "mangohud"],
			FrameGenLayerId => ["LS_frame_generation", "lsfg"],
			_ => [layerId]
		};
		string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
		string[] directories =
		[
			"/usr/share/vulkan/implicit_layer.d",
			"/etc/vulkan/implicit_layer.d",
			"/usr/local/share/vulkan/implicit_layer.d",
			Path.Combine(dataHome, "vulkan", "implicit_layer.d")
		];
		foreach (string directory in directories)
		{
			try
			{
				if (!Directory.Exists(directory))
					continue;
				foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
				{
					string name = Path.GetFileName(file);
					if (needles.Any(needle => name.Contains(needle, StringComparison.OrdinalIgnoreCase)))
						return true;
				}
			}
			catch (Exception)
			{
			}
		}
		return false;
	}

	private static bool IsNativeInstalled(string layerId, string? flatpakAppId)
	{
		if (string.IsNullOrWhiteSpace(layerId))
			return false;

		try
		{
			string branch = GetLayerBranch(flatpakAppId);
			if (LinuxFlatpakHost.IsSandboxed)
			{
				SystemProcessService processes = new();
				if (!LinuxFlatpakHost.TryCreateCommand(processes, ["info", layerId + "//" + branch], out ProcessCommand command))
					return false;
				OperationResult<ProcessExecution> result = processes.ExecuteAsync(command).GetAwaiter().GetResult();
				return result.Succeeded && result.Value is { ExitCode: 0 };
			}

			string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			string userInstallation = Environment.GetEnvironmentVariable("FLATPAK_USER_DIR") is { Length: > 0 } custom
				? custom
				: Path.Combine(home, ".local", "share", "flatpak");
			string[] roots =
			[
				Path.Combine(userInstallation, "runtime", layerId, FlatpakArchitecture, branch),
				Path.Combine("/var", "lib", "flatpak", "runtime", layerId, FlatpakArchitecture, branch)
			];

			foreach (string root in roots)
			{
				if (Directory.Exists(Path.Combine(root, "active", "files")))
					return true;
			}

			return false;
		}
		catch (Exception)
		{
			return false;
		}
	}

	public static void RefreshState()
	{
		lock (BranchGate)
			BranchByApp.Clear();
		LinuxEffectLayerFallback.RemoveLegacyCopies();
	}

	public static LinuxEffectLayerState GetState()
	{
		return new LinuxEffectLayerState(IsInstalled(ShaderLayerId), IsInstalled(FrameGenLayerId));
	}

	public static LinuxEffectLayerState GetState(bool flatpak, string? flatpakAppId = null)
	{
		return flatpak
			? new LinuxEffectLayerState(IsInstalled(ShaderLayerId, flatpakAppId), IsInstalled(FrameGenLayerId, flatpakAppId))
			: new LinuxEffectLayerState(IsHostVulkanLayerInstalled(ShaderLayerId), IsHostVulkanLayerInstalled(FrameGenLayerId));
	}

	public static Task<OperationResult> InstallAsync(IProcessService processes, string layerId, CancellationToken cancellationToken = default)
	{
		return InstallAsync(processes, layerId, null, cancellationToken);
	}

	public static async Task<OperationResult> InstallAsync(IProcessService processes, string layerId, string? flatpakAppId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(processes);
		cancellationToken.ThrowIfCancellationRequested();
		string branch = GetLayerBranch(flatpakAppId);
		if (IsInstalled(layerId, flatpakAppId))
		{
			cancellationToken.ThrowIfCancellationRequested();
			return OperationResult.Success();
		}

		if (LinuxFlatpakHost.TryCreateCommand(processes, ["remote-add", "--if-not-exists", "--user", RemoteName, RemoteUrl], out ProcessCommand remote))
			await processes.ExecuteAsync(remote, cancellationToken).ConfigureAwait(false);

		if (!LinuxFlatpakHost.TryCreateCommand(processes, ["install", "--user", "--noninteractive", RemoteName, layerId + "//" + branch], out ProcessCommand command))
			return OperationResult.Fail("FlatpakMissing", "Flatpak is not installed");

		OperationResult<ProcessExecution> result = await processes
			.ExecuteAsync(command, cancellationToken)
			.ConfigureAwait(false);
		cancellationToken.ThrowIfCancellationRequested();

		if (!result.Succeeded || result.Value is null)
			return OperationResult.Fail("EffectLayerInstallFailed", result.Failure?.Message ?? "The effect layer could not be installed");

		if (result.Value.ExitCode != 0 && !IsInstalled(layerId, flatpakAppId))
		{
			OperationResult fallback = await LinuxEffectLayerFallback.PrepareAsync(processes, layerId, cancellationToken).ConfigureAwait(false);
			return fallback.Succeeded
				? fallback
				: OperationResult.Fail("EffectLayerInstallFailed", "The " + branch + " effect layer could not be installed: " + LastLine(result.Value.StandardError) + "\n" + fallback.Failure?.Message);
		}

		return IsInstalled(layerId, flatpakAppId)
			? OperationResult.Success()
			: OperationResult.Fail("EffectLayerInstallFailed", "The effect layer did not appear after installing");
	}

	private static string? ResolveLayerBranch(string? flatpakAppId)
	{
		try
		{
			SystemProcessService processes = new();
			string? reference = null;
			string? scope = null;
			if (string.Equals(flatpakAppId, LinuxMocktailRuntimeProvider.ApplicationId, StringComparison.Ordinal))
			{
				(string Scope, string Reference)? mocktail = LinuxMocktailRuntimeProvider.FindFlatpakSelectionAsync(processes, CancellationToken.None).GetAwaiter().GetResult();
				if (mocktail is not null)
				{
					scope = mocktail.Value.Scope;
					reference = mocktail.Value.Reference;
				}
			}

			if (reference is null)
			{
				OperationResult<LinuxSoberRuntimeProvider.SoberFlatpakSelection> sober = LinuxSoberRuntimeProvider.FindSoberInstallationAsync(processes, CancellationToken.None).GetAwaiter().GetResult();
				if (sober.Succeeded && sober.Value is not null)
				{
					scope = sober.Value.Scope;
					reference = sober.Value.Reference;
				}
			}

			if (reference is null)
			{
				(string Scope, string Reference)? mocktail = LinuxMocktailRuntimeProvider.FindFlatpakSelectionAsync(processes, CancellationToken.None).GetAwaiter().GetResult();
				if (mocktail is not null)
				{
					scope = mocktail.Value.Scope;
					reference = mocktail.Value.Reference;
				}
			}

			if (string.IsNullOrWhiteSpace(reference))
				return null;

			string? runtime = ReadMetadataValue(processes, reference, "Application", "runtime", scope);
			if (string.IsNullOrWhiteSpace(runtime))
				return null;

			string? version = ReadMetadataValue(processes, reference, "Extension " + VulkanLayerExtension, "version", scope)
				?? ReadMetadataValue(processes, runtime, "Extension " + VulkanLayerExtension, "version", scope)
				?? ReadMetadataValue(processes, runtime, "Extension " + VulkanLayerExtension, "version");
			return string.IsNullOrWhiteSpace(version) ? null : version;
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static string? ReadMetadataValue(IProcessService processes, string reference, string section, string key, string? scope = null)
	{
		List<string> arguments = ["info", "--show-metadata"];
		if (scope is not null)
			arguments.Add(scope);
		arguments.Add(reference);
		if (!LinuxFlatpakHost.TryCreateCommand(processes, arguments, out ProcessCommand command))
			return null;

		OperationResult<ProcessExecution> result = processes.ExecuteAsync(command).GetAwaiter().GetResult();
		if (!result.Succeeded || result.Value is not { ExitCode: 0 } execution)
			return null;

		string? current = null;
		string? listed = null;
		foreach (string raw in execution.StandardOutput.Split('\n'))
		{
			string line = raw.Trim();
			if (line.StartsWith('[') && line.EndsWith(']'))
			{
				current = line[1..^1];
				continue;
			}

			if (!string.Equals(current, section, StringComparison.Ordinal))
				continue;

			int separator = line.IndexOf('=');
			if (separator <= 0)
				continue;

			string name = line[..separator].Trim();
			string value = line[(separator + 1)..].Trim();
			if (string.Equals(name, key, StringComparison.Ordinal) && value.Length > 0)
				return value;
			if (string.Equals(name, key + "s", StringComparison.Ordinal))
				listed ??= value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } entries ? entries[0] : null;
		}

		return listed;
	}

	private static string LastLine(string text)
	{
		string[] lines = (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		return lines.Length == 0 ? "no details" : lines[^1];
	}

	public static OperationResult WriteConfiguration(LinuxEffectOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		try
		{
			Directory.CreateDirectory(ConfigDirectory);
			List<string> effects = [];

			// vkBasalt cannot be told when a game starts, so only Voidstrap's own layer gets the homepage background
			bool homepage = options.WantsOverlay && !string.IsNullOrWhiteSpace(options.HomepageShader);
			if (homepage)
			{
				ReplaceText(HomepageShaderFile, options.HomepageShader!);
				if (!string.IsNullOrWhiteSpace(options.HomepageMediaPath) && File.Exists(options.HomepageMediaPath))
				{
					foreach (string previous in Directory.EnumerateFiles(ConfigDirectory, "VoidstrapHomepageMedia.*"))
					{
						if (!string.Equals(previous, HomepageMediaFile(options.HomepageMediaPath), StringComparison.Ordinal))
							File.Delete(previous);
					}
					File.Copy(options.HomepageMediaPath, HomepageMediaFile(options.HomepageMediaPath), true);
				}
				effects.Add("voidstrapHomepage");
			}

			if (!string.IsNullOrWhiteSpace(options.GradingShader))
			{
				ReplaceText(GradingShaderFile, options.GradingShader);
				effects.Add("voidstrapGrade");
			}

			if (!string.IsNullOrWhiteSpace(options.AntiAliasing))
				effects.Add(options.AntiAliasing);

			if (options.Sharpening)
				effects.Add("cas");

			List<(string Key, string Path)> reshade = [];
			foreach (string effect in options.ReShadeEffects ?? [])
			{
				if (!File.Exists(effect))
					continue;
				string key = ReShadeEffectKey(effect, reshade.Count);
				reshade.Add((key, effect));
				effects.Add(key);
			}
			bool usesReShade = (reshade.Count > 0 || options.WantsOverlay && options.ReShade) && !string.IsNullOrWhiteSpace(options.ReShadeShaderPath);

			StringBuilder builder = new();
			builder.AppendLine("effects = " + (effects.Count == 0 ? "" : string.Join(":", effects)));
			builder.AppendLine("enableOnLaunch = True");
			builder.AppendLine("depthCapture = " + (usesReShade && options.DepthCapture ? "on" : "off"));
			builder.AppendLine("toggleKey = Scroll_Lock");
			builder.AppendLine("reshadeIncludePath = " + ConfigPath(usesReShade ? options.ReShadeShaderPath! : ConfigDirectory));
			builder.AppendLine("reshadeTexturePath = " + ConfigPath(usesReShade && !string.IsNullOrWhiteSpace(options.ReShadeTexturePath) ? options.ReShadeTexturePath : ConfigDirectory));
			foreach ((string key, string path) in reshade)
				builder.AppendLine(key + " = " + ConfigPath(path));
			builder.AppendLine("casSharpness = " + options.SharpnessAmount.ToString("0.00", CultureInfo.InvariantCulture));
			if (string.Equals(options.AntiAliasing, "smaa", StringComparison.Ordinal))
			{
				builder.AppendLine("smaaEdgeDetection = luma");
				builder.AppendLine("smaaThreshold = " + (options.AntiAliasingUltra ? "0.05" : "0.1"));
				builder.AppendLine("smaaMaxSearchSteps = " + (options.AntiAliasingUltra ? "32" : "16"));
				builder.AppendLine("smaaMaxSearchStepsDiag = " + (options.AntiAliasingUltra ? "16" : "8"));
				builder.AppendLine("smaaCornerRounding = 25");
			}
			else if (string.Equals(options.AntiAliasing, "fxaa", StringComparison.Ordinal))
			{
				builder.AppendLine("fxaaQualitySubpix = " + (options.AntiAliasingUltra ? "1.00" : "0.75"));
				builder.AppendLine("fxaaQualityEdgeThreshold = " + (options.AntiAliasingUltra ? "0.063" : "0.125"));
				builder.AppendLine("fxaaQualityEdgeThresholdMin = 0.0312");
			}
			if (!string.IsNullOrWhiteSpace(options.GradingShader))
				builder.AppendLine("voidstrapGrade = " + ConfigPath(GradingShaderFile));
			if (homepage)
			{
				builder.AppendLine("voidstrapHomepage = " + ConfigPath(HomepageShaderFile));
				builder.AppendLine("homeScreenEffects = voidstrapHomepage");
				builder.AppendLine("homeScreenSignal = " + ConfigPath(HomeScreenSignalFile));
			}

			ReplaceText(ConfigFile, builder.ToString());
			return OperationResult.Success();
		}
		catch (Exception ex)
		{
			return OperationResult.Fail("EffectConfigFailed", "The effect configuration could not be written: " + ex.Message);
		}
	}

	private static void ReplaceText(string path, string text)
	{
		string temporary = path + ".tmp";
		File.WriteAllText(temporary, text);
		File.Move(temporary, path, true);
	}

	private static string ConfigPath(string path)
	{
		return path.AsSpan().IndexOfAny(" \t#=") >= 0 ? "\"" + path + "\"" : path;
	}

	public static bool UsesShaderLayer(IEnumerable<string> arguments)
	{
		foreach (string argument in arguments)
		{
			if (argument.Contains("ENABLE_VKBASALT=1", StringComparison.Ordinal)
				|| argument.Contains("VK_LOADER_LAYERS_ENABLE=" + OverlayLayerName, StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	private static string? ReShadeRoot(LinuxEffectOptions options)
	{
		return !options.ReShade || string.IsNullOrWhiteSpace(options.ReShadeShaderPath) ? null : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(options.ReShadeShaderPath));
	}

	private static bool IsInside(string path, string directory)
	{
		string full = Path.GetFullPath(path);
		string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
		return string.Equals(full, root, StringComparison.Ordinal) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
	}

	private static string ReShadeEffectKey(string path, int index)
	{
		StringBuilder key = new("rs" + index.ToString(CultureInfo.InvariantCulture) + "_");
		foreach (char character in Path.GetFileNameWithoutExtension(path))
			key.Append(char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '_');
		return key.ToString();
	}

	public static IReadOnlyList<string> BuildLaunchArguments(LinuxEffectOptions options)
	{
		return BuildLaunchArguments(options, null);
	}

	public static IReadOnlyList<string> BuildLaunchArguments(LinuxEffectOptions options, string? flatpakAppId)
	{
		List<string> arguments = [];
		if (options is null || !options.Enabled)
			return arguments;

		if (options.WantsOverlay)
		{
			// The ReShade overlay replaces vkBasalt and reads the same config. Its
			// in-game menu reads input through X11, so the game runs on XWayland.
			string overlay = options.OverlayLayerDirectory!;
			arguments.Add("--filesystem=" + ConfigDirectory + ":ro");
			if (!IsInside(overlay, ConfigDirectory))
				arguments.Add("--filesystem=" + overlay + ":ro");
			if (options.ReShade)
			{
				arguments.Add("--nosocket=wayland");
				arguments.Add("--socket=x11");
				arguments.Add("--env=SDL_VIDEODRIVER=x11");
			}
			else
			{
				arguments.Add("--env=" + OverlayMenuVariable + "=0");
			}
			arguments.Add("--env=VK_LOADER_LAYERS_ENABLE=" + OverlayLayerName);
			arguments.Add("--env=VKBASALT_CONFIG_FILE=" + ConfigFile);
			string? reshadeRoot = ReShadeRoot(options);
			if (reshadeRoot is not null)
				arguments.Add("--env=VOIDSTRAP_RESHADE_DIR=" + reshadeRoot);
			if (string.IsNullOrWhiteSpace(flatpakAppId))
			{
				arguments.Add("--env=VK_ADD_LAYER_PATH=" + OverlaySoberLayerDirectory);
				arguments.Add("--env=VOIDSTRAP_RESHADE_LAYER_SOURCE=" + overlay);
				arguments.Add("--command=" + Path.Combine(overlay, OverlaySoberWrapperName));
			}
			else
			{
				arguments.Add("--env=VK_ADD_LAYER_PATH=" + overlay);
			}
		}
		else if (options.WantsShaders && IsInstalled(ShaderLayerId, flatpakAppId))
		{
			arguments.Add("--filesystem=" + ConfigDirectory + ":ro");
			arguments.Add("--env=ENABLE_VKBASALT=1");
			arguments.Add("--env=VKBASALT_CONFIG_FILE=" + ConfigFile);
		}

		if (options.FrameGenMultiplier > 1 && IsInstalled(FrameGenLayerId, flatpakAppId))
		{
			arguments.Add("--env=ENABLE_LSFG=1");
			arguments.Add("--env=LSFG_MULTIPLIER=" + options.FrameGenMultiplier.ToString(CultureInfo.InvariantCulture));
		}

		return arguments;
	}

	public static Dictionary<string, string> BuildNativeLaunchEnvironment(LinuxEffectOptions options)
	{
		Dictionary<string, string> environment = new(StringComparer.Ordinal);
		if (options is null || !options.Enabled)
			return environment;

		if (options.WantsOverlay)
		{
			environment["VK_ADD_LAYER_PATH"] = options.OverlayLayerDirectory!;
			environment["VK_LOADER_LAYERS_ENABLE"] = OverlayLayerName;
			environment["VKBASALT_CONFIG_FILE"] = ConfigFile;
			if (options.ReShade)
				environment["SDL_VIDEODRIVER"] = "x11";
			else
				environment[OverlayMenuVariable] = "0";
			string? reshadeRoot = ReShadeRoot(options);
			if (reshadeRoot is not null)
				environment["VOIDSTRAP_RESHADE_DIR"] = reshadeRoot;
		}
		else if (options.WantsShaders && IsHostVulkanLayerInstalled(ShaderLayerId))
		{
			environment["ENABLE_VKBASALT"] = "1";
			environment["VKBASALT_CONFIG_FILE"] = ConfigFile;
		}

		if (options.FrameGenMultiplier > 1 && IsHostVulkanLayerInstalled(FrameGenLayerId))
		{
			environment["ENABLE_LSFG"] = "1";
			environment["LSFG_MULTIPLIER"] = options.FrameGenMultiplier.ToString(CultureInfo.InvariantCulture);
		}

		return environment;
	}
}
