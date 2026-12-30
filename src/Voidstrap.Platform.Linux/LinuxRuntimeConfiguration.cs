using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Parsing;
using Tomlyn.Syntax;
using Voidstrap.Platform;

namespace Voidstrap.Platform.Linux;

public enum LinuxVinegarInstallationKind
{
	Native,
	Flatpak
}

public sealed record LinuxRuntimeConfigurationPaths(
	string ModsDirectory,
	string SoberConfigurationFile,
	string SoberAssetOverlayDirectory,
	string NativeVinegarStudioOverlayDirectory,
	string FlatpakVinegarStudioOverlayDirectory,
	string SoberAssetManifestFile,
	string NativeVinegarAssetManifestFile,
	string FlatpakVinegarAssetManifestFile,
	string NativeVinegarVersionsDirectory,
	string FlatpakVinegarVersionsDirectory)
{
	public IReadOnlyList<string> VinegarVersionsDirectories => [NativeVinegarVersionsDirectory, FlatpakVinegarVersionsDirectory];

	public string SoberFlagManifestFile => GetFlagManifestFile(SoberAssetManifestFile);

	public string NativeVinegarFlagManifestFile => GetFlagManifestFile(NativeVinegarAssetManifestFile);

	public string FlatpakVinegarFlagManifestFile => GetFlagManifestFile(FlatpakVinegarAssetManifestFile);

	public string NativeVinegarRefreshFile => GetRefreshFile(NativeVinegarAssetManifestFile);

	public string NativeVinegarSettingsManifestFile => GetSettingsManifestFile(NativeVinegarAssetManifestFile);

	public string FlatpakVinegarSettingsManifestFile => GetSettingsManifestFile(FlatpakVinegarAssetManifestFile);

	public string FlatpakVinegarRefreshFile => GetRefreshFile(FlatpakVinegarAssetManifestFile);

	public string NativeVinegarConfigurationFile => GetVinegarConfigurationFile(NativeVinegarStudioOverlayDirectory);

	public string FlatpakVinegarConfigurationFile => GetVinegarConfigurationFile(FlatpakVinegarStudioOverlayDirectory);

	public static LinuxRuntimeConfigurationPaths CreateDefault(string modsDirectory)
	{
		if (string.IsNullOrWhiteSpace(modsDirectory))
			throw new ArgumentException("The modifications directory is required", nameof(modsDirectory));

		string home = GetHomeDirectory();
		string configHome = LinuxFlatpakHost.GetHostXdgDirectory("XDG_CONFIG_HOME", ".config");
		string dataHome = LinuxFlatpakHost.GetHostXdgDirectory("XDG_DATA_HOME", ".local", "share");
		string stateHome = GetXdgDirectory("XDG_STATE_HOME", home, ".local", "state");
		string runtimeState = Path.Combine(stateHome, "voidstrap", "runtime");
		string soberRoot = Path.Combine(home, ".var", "app", "org.vinegarhq.Sober");
		string vinegarFlatpakRoot = Path.Combine(home, ".var", "app", "org.vinegarhq.Vinegar");

		return new LinuxRuntimeConfigurationPaths(
			Path.GetFullPath(modsDirectory),
			Path.Combine(soberRoot, "config", "sober", "config.json"),
			Path.Combine(soberRoot, "data", "sober", "asset_overlay"),
			Path.Combine(configHome, "vinegar", "overlays", "studio"),
			Path.Combine(vinegarFlatpakRoot, "config", "vinegar", "overlays", "studio"),
			Path.Combine(runtimeState, "sober.assets.json"),
			Path.Combine(runtimeState, "vinegar.native.assets.json"),
			Path.Combine(runtimeState, "vinegar.flatpak.assets.json"),
			Path.Combine(dataHome, "vinegar", "versions"),
			Path.Combine(vinegarFlatpakRoot, "data", "vinegar", "versions"));
	}

	private static string GetFlagManifestFile(string assetManifestFile)
	{
		const string suffix = ".assets.json";
		return assetManifestFile.EndsWith(suffix, StringComparison.Ordinal)
			? assetManifestFile[..^suffix.Length] + ".flags.json"
			: assetManifestFile + ".flags.json";
	}

	private static string GetSettingsManifestFile(string assetManifestFile)
	{
		const string suffix = ".assets.json";
		return assetManifestFile.EndsWith(suffix, StringComparison.Ordinal)
			? assetManifestFile[..^suffix.Length] + ".settings.json"
			: assetManifestFile + ".settings.json";
	}

	private static string GetRefreshFile(string assetManifestFile)
	{
		const string suffix = ".assets.json";
		return assetManifestFile.EndsWith(suffix, StringComparison.Ordinal)
			? assetManifestFile[..^suffix.Length] + ".refresh.json"
			: assetManifestFile + ".refresh.json";
	}

	private static string GetVinegarConfigurationFile(string studioOverlayDirectory)
	{
		DirectoryInfo? overlays = Directory.GetParent(Path.GetFullPath(studioOverlayDirectory));
		DirectoryInfo? configuration = overlays?.Parent;
		if (configuration is null)
			throw new InvalidOperationException("The Vinegar overlay path is invalid");
		return Path.Combine(configuration.FullName, "config.toml");
	}

	private static string GetHomeDirectory()
	{
		string? configured = Environment.GetEnvironmentVariable("HOME");
		if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured))
			return Path.GetFullPath(configured);

		string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (!string.IsNullOrWhiteSpace(profile) && Path.IsPathRooted(profile))
			return Path.GetFullPath(profile);

		throw new DirectoryNotFoundException("The user home directory is unavailable");
	}

	private static string GetXdgDirectory(string variable, string home, params string[] fallbackSegments)
	{
		string? configured = Environment.GetEnvironmentVariable(variable);
		if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured))
			return Path.GetFullPath(configured);

		string path = home;
		foreach (string segment in fallbackSegments)
			path = Path.Combine(path, segment);
		return path;
	}
}

public sealed record LinuxSkippedAsset(string RelativePath, string? UnsupportedExtension)
{
	public override string ToString() =>
		RelativePath
		+ " ("
		+ (UnsupportedExtension is null
			? "missing from the installed Roblox package and outside its asset folders"
			: "Roblox does not load " + UnsupportedExtension + " files")
		+ ")";
}

public sealed partial class LinuxRuntimeConfiguration
{
	private const string ClientSettingsRelativePath = "ClientSettings/ClientAppSettings.json";
	private static readonly SemaphoreSlim PreparationLock = new(1, 1);
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true
	};
	private static readonly JsonDocumentOptions DocumentOptions = new()
	{
		AllowTrailingCommas = true,
		CommentHandling = JsonCommentHandling.Skip
	};
	private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
		? StringComparison.OrdinalIgnoreCase
		: StringComparison.Ordinal;
	private static readonly HashSet<string> RendererSelectionFlags = new(StringComparer.Ordinal)
	{
		"FFlagDebugGraphicsPreferOpenGL",
		"FFlagDebugGraphicsPreferVulkan",
		"FFlagDebugGraphicsPreferD3D11",
		"FFlagDebugGraphicsPreferD3D11FL10",
		"FFlagDebugGraphicsPreferMetal",
		"FFlagDebugGraphicsDisableOpenGL",
		"FFlagDebugGraphicsDisableVulkan",
		"FFlagDebugGraphicsDisableDirect3D11",
		"FFlagDebugGraphicsDisableMetal"
	};

	private static readonly HashSet<string> ManagedSoberSettingKeys = new(StringComparer.Ordinal)
	{
		"allow_gamepad_permission",
		"close_on_leave",
		"discord_rpc_enabled",
		"discord_rpc_show_join_button",
		"enable_gamemode",
		"enable_hidpi",
		"enable_mobile_home_screen",
		"graphics_optimization_mode",
		"server_location_indicator_enabled",
		"touch_mode",
		"use_console_experience",
		"use_libsecret",
		"use_opengl"
	};

	private static readonly HashSet<string> ManagedVinegarSettingKeys = new(StringComparer.Ordinal)
	{
		"channel",
		"discord_rpc",
		"forced_version",
		"gamemode",
		"gpu",
		"launcher",
		"renderer",
		"virtual_desktop",
		"wineroot"
	};

	private const string DamagedVinegarCode = "VinegarConfigurationDamaged";

	public IReadOnlyList<LinuxSkippedAsset> SkippedAssets { get; private set; } = [];

	public string? DamagedConfigurationFile { get; private set; }

	public string? RetainedConfigurationFile { get; private set; }

	public string? AssetWarning { get; private set; }

	public IReadOnlyList<string> AddedAssets { get; private set; } = [];

	public IReadOnlyList<string> ConflictingAssets { get; private set; } = [];

	private readonly LinuxRuntimeConfigurationPaths _paths;
	private readonly ISoberProcessProbe? _soberProcessProbe;
	private readonly SoberApkAssetIndexProvider? _soberAssetIndexProvider;

	public LinuxRuntimeConfiguration(LinuxRuntimeConfigurationPaths paths)
		: this(paths, null, null)
	{
	}

	public LinuxRuntimeConfiguration(
		LinuxRuntimeConfigurationPaths paths,
		ISoberProcessProbe? soberProcessProbe,
		SoberApkAssetIndexProvider? soberAssetIndexProvider)
	{
		_paths = paths ?? throw new ArgumentNullException(nameof(paths));
		_soberProcessProbe = soberProcessProbe;
		_soberAssetIndexProvider = soberAssetIndexProvider;
	}

	public static LinuxRuntimeConfiguration CreateDefault(string modsDirectory)
	{
		return new LinuxRuntimeConfiguration(LinuxRuntimeConfigurationPaths.CreateDefault(modsDirectory));
	}

	public static LinuxRuntimeConfiguration CreateDefault(string modsDirectory, IProcessService? processes)
	{
		return new LinuxRuntimeConfiguration(
			LinuxRuntimeConfigurationPaths.CreateDefault(modsDirectory),
			processes is null ? null : new LinuxSoberProcessProbe(processes),
			SoberApkAssetIndexProvider.CreateDefault());
	}

	public Task<OperationResult> PrepareAsync(RuntimeInstallation installation, CancellationToken cancellationToken = default)
	{
		return PrepareAsync(installation, null, cancellationToken);
	}

	public Task<OperationResult> PrepareAsync(
		RuntimeInstallation installation,
		LinuxPlayerPreparationOptions? playerOptions,
		CancellationToken cancellationToken = default)
	{
		return PrepareAsync(installation, playerOptions, null, cancellationToken);
	}

	public static bool IsRendererSelectionFlag(string? name) =>
		!string.IsNullOrWhiteSpace(name) && RendererSelectionFlags.Contains(name);

	public static bool IsSafeFastFlagName(string? name) => IsSafeFlagName(name);

	public async Task<OperationResult> PrepareAsync(
		RuntimeInstallation installation,
		LinuxPlayerPreparationOptions? playerOptions,
		LinuxStudioPreparationOptions? studioOptions,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(installation);

		if (installation.Kind == RuntimeKind.Player)
		{
			if (installation.Provider.StartsWith("Mocktail", StringComparison.OrdinalIgnoreCase))
			{
				bool flatpak = string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal);
				return await PrepareMocktailAsync(flatpak, playerOptions ?? new LinuxPlayerPreparationOptions(), cancellationToken).ConfigureAwait(false);
			}
			return await PreparePlayerAsync(playerOptions ?? new LinuxPlayerPreparationOptions(), cancellationToken).ConfigureAwait(false);
		}

		if (installation.Kind != RuntimeKind.Studio)
			return OperationResult.Fail("LinuxRuntimeKindInvalid", "The selected runtime type is not supported on Linux");

		LinuxVinegarInstallationKind kind;
		if (string.Equals(installation.Provider, "Vinegar Native", StringComparison.Ordinal))
			kind = LinuxVinegarInstallationKind.Native;
		else if (string.Equals(installation.Provider, "Vinegar Flatpak", StringComparison.Ordinal))
			kind = LinuxVinegarInstallationKind.Flatpak;
		else
			return OperationResult.Fail("VinegarProviderInvalid", "The selected Vinegar installation is not supported");

		return await PrepareStudioAsync(kind, studioOptions ?? new LinuxStudioPreparationOptions(), cancellationToken).ConfigureAwait(false);
	}

	public Task<OperationResult> PreparePlayerAsync(CancellationToken cancellationToken = default)
	{
		return PreparePlayerAsync(new LinuxPlayerPreparationOptions(), cancellationToken);
	}

	public async Task<OperationResult> PreparePlayerAsync(LinuxPlayerPreparationOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);

		await PreparationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			OperationResult configResult = await MergeSoberConfigurationAsync(options, cancellationToken).ConfigureAwait(false);
			if (!configResult.Succeeded)
				return configResult;

			SoberApkAssetIndex? assetIndex = null;
			if (_soberAssetIndexProvider is not null)
			{
				OperationResult<SoberApkAssetIndex> indexResult = await _soberAssetIndexProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
				if (indexResult.Succeeded)
					assetIndex = indexResult.Value;
			}

			return await SynchronizeAssetsAsync(
				_paths.SoberAssetOverlayDirectory,
				_paths.SoberAssetManifestFile,
				relative => string.Equals(relative, ClientSettingsRelativePath, StringComparison.OrdinalIgnoreCase) || options.IgnoreModFile?.Invoke(relative) == true,
				cancellationToken,
				assetIndex: assetIndex,
				includeSourceDirectory: options.ApplyModifications,
				additionalSources: options.ApplyModifications ? options.AdditionalModSources : null,
				recoverableAssetHashes: options.RecoverableAssetHashes,
				baseSources: await FindBaseSourcesAsync(options.FindBaseSources, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		}
		finally
		{
			PreparationLock.Release();
		}
	}

	public async Task<OperationResult> PrepareMocktailAsync(bool flatpak, LinuxPlayerPreparationOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);

		await PreparationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			SkippedAssets = [];
			AddedAssets = [];
			ConflictingAssets = [];
			AssetWarning = null;

			string dataRoot = Path.GetFullPath(LinuxMocktailRuntimeProvider.MocktailDataRoot(flatpak));
			string overlayRoot = Path.Combine(dataRoot, "voidstrap_assets");
			string? manifestDirectory = Path.GetDirectoryName(Path.GetFullPath(_paths.SoberAssetManifestFile));
			string manifestPath = Path.Combine(
				string.IsNullOrWhiteSpace(manifestDirectory) ? Path.GetTempPath() : manifestDirectory,
				flatpak ? "mocktail.flatpak.assets.json" : "mocktail.native.assets.json");

			LinuxMocktailRuntimeProvider.RebuildModAssets = token => PrepareMocktailAsync(flatpak, options, token);
			string? baseAssetsRoot = LinuxMocktailRuntimeProvider.ResolveActivePayloadAssetsDirectory(flatpak);
			LinuxMocktailRuntimeProvider.ModAssetBasePath = baseAssetsRoot;
			if (string.IsNullOrWhiteSpace(baseAssetsRoot) || !Directory.Exists(baseAssetsRoot))
			{
				LinuxMocktailRuntimeProvider.ModAssetRootPath = null;
				LinuxMocktailRuntimeProvider.ModAssetContentPath = null;
				return OperationResult.Success();
			}

			string sourceRoot = Path.GetFullPath(_paths.ModsDirectory);
			OperationResult sourceSafety = ValidateSourceRootSafety(sourceRoot);
			if (!sourceSafety.Succeeded)
				return sourceSafety;

			Func<string, bool> exclude = relative =>
				string.Equals(relative, ClientSettingsRelativePath, StringComparison.OrdinalIgnoreCase)
				|| options.IgnoreModFile?.Invoke(relative) == true;

			OperationResult<List<SourceAsset>> sourceResult = options.ApplyModifications
				? EnumerateSourceAssets(sourceRoot, exclude, cancellationToken)
				: OperationResult<List<SourceAsset>>.Success([]);
			if (!sourceResult.Succeeded || sourceResult.Value is null)
				return OperationResult.Fail(sourceResult.Failure!.Code, sourceResult.Failure.Message, sourceResult.Failure.State);

			OperationResult<List<SourceAsset>> mergedResult = MergeSources(
				await FindBaseSourcesAsync(options.FindBaseSources, cancellationToken).ConfigureAwait(false),
				sourceResult.Value,
				options.ApplyModifications ? options.AdditionalModSources : null,
				exclude);
			if (!mergedResult.Succeeded || mergedResult.Value is null)
				return OperationResult.Fail(mergedResult.Failure!.Code, mergedResult.Failure.Message, mergedResult.Failure.State);

			List<SourceAsset> sourceAssets = mergedResult.Value;

			SoberApkAssetIndex? assetIndex = null;
			OperationResult<SoberApkAssetIndex> indexResult = await SoberApkAssetIndexProvider
				.CreateForMocktail(flatpak)
				.LoadAsync(cancellationToken)
				.ConfigureAwait(false);
			if (indexResult.Succeeded)
				assetIndex = indexResult.Value;

			if (assetIndex is not null && sourceAssets.Count > 0)
			{
				List<LinuxSkippedAsset> skippedAssets = [];
				List<string> addedAssets = [];
				OperationResult<List<SourceAsset>> mappedResult = MapToPackageAssets(sourceAssets, assetIndex, skippedAssets, addedAssets);
				SkippedAssets = skippedAssets;
				AddedAssets = addedAssets;
				if (!mappedResult.Succeeded || mappedResult.Value is null)
					return OperationResult.Fail(mappedResult.Failure!.Code, mappedResult.Failure.Message, mappedResult.Failure.State);
				sourceAssets = mappedResult.Value;
			}

			AddMocktailLegacyFontOverrides(sourceAssets, baseAssetsRoot);

			if (sourceAssets.Count == 0)
			{
				LinuxMocktailRuntimeProvider.ModAssetRootPath = null;
				LinuxMocktailRuntimeProvider.ModAssetContentPath = null;
				TryDeleteDirectory(overlayRoot);
				if (File.Exists(manifestPath))
					await WriteManifestAsync(manifestPath, new HashSet<string>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
				return OperationResult.Success();
			}

			string stagingRoot = Path.Combine(dataRoot, ".voidstrap_assets." + Guid.NewGuid().ToString("N"));
			string backupRoot = Path.Combine(dataRoot, ".voidstrap_assets.old." + Guid.NewGuid().ToString("N"));
			try
			{
				Directory.CreateDirectory(stagingRoot);
				HashSet<string> overrideDirectories = BuildOverrideDirectorySet(sourceAssets);
				Dictionary<string, SourceAsset> overrideMap = new(StringComparer.OrdinalIgnoreCase);
				foreach (SourceAsset asset in sourceAssets)
					overrideMap[asset.RelativePath] = asset;

				MirrorMocktailBaseTree(baseAssetsRoot, stagingRoot, string.Empty, overrideDirectories, overrideMap, cancellationToken);

				foreach (SourceAsset asset in sourceAssets)
				{
					cancellationToken.ThrowIfCancellationRequested();
					OperationResult<string> destinationResult = ResolveContainedPath(stagingRoot, asset.RelativePath);
					if (!destinationResult.Succeeded || destinationResult.Value is null)
						return OperationResult.Fail(destinationResult.Failure!.Code, destinationResult.Failure.Message, destinationResult.Failure.State);
					string destination = destinationResult.Value;
					string? parent = Path.GetDirectoryName(destination);
					if (!string.IsNullOrWhiteSpace(parent))
						Directory.CreateDirectory(parent);
					if (File.Exists(destination) || new FileInfo(destination).LinkTarget is not null)
						File.Delete(destination);
					await CopyFileAsync(asset.SourcePath, destination, cancellationToken).ConfigureAwait(false);
				}

				string stagedContent = Path.Combine(stagingRoot, "content");
				Directory.CreateDirectory(stagedContent);
				CreateOverlayBridgeLink(Path.Combine(stagingRoot, "ExtraContent"), Path.Combine(stagedContent, "ExtraContent"), "../ExtraContent");
				CreateOverlayBridgeLink(Path.Combine(stagingRoot, "android"), Path.Combine(stagedContent, "android"), "../android");
				CreateOverlayBridgeLink(Path.Combine(stagingRoot, "shaders"), Path.Combine(stagedContent, "shaders"), "../shaders");
				CreateOverlayBridgeLink(Path.Combine(stagingRoot, "ssl"), Path.Combine(stagedContent, "ssl"), "../ssl");

				if (Directory.Exists(overlayRoot))
					Directory.Move(overlayRoot, backupRoot);
				Directory.Move(stagingRoot, overlayRoot);
				TryDeleteDirectory(backupRoot);

				HashSet<string> manifestEntries = new(sourceAssets.Select(static asset => asset.RelativePath), StringComparer.Ordinal);
				string? manifestDir = Path.GetDirectoryName(manifestPath);
				if (!string.IsNullOrWhiteSpace(manifestDir))
					Directory.CreateDirectory(manifestDir);
				await WriteManifestAsync(manifestPath, manifestEntries, cancellationToken).ConfigureAwait(false);

				LinuxMocktailRuntimeProvider.ModAssetRootPath = overlayRoot;
				LinuxMocktailRuntimeProvider.ModAssetContentPath = Path.Combine(overlayRoot, "content");
				return OperationResult.Success();
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				TryDeleteDirectory(stagingRoot);
				throw;
			}
			catch (Exception ex)
			{
				TryDeleteDirectory(stagingRoot);
				if (!Directory.Exists(overlayRoot) && Directory.Exists(backupRoot))
				{
					try { Directory.Move(backupRoot, overlayRoot); }
					catch (Exception) { }
				}
				LinuxMocktailRuntimeProvider.ModAssetRootPath = null;
				LinuxMocktailRuntimeProvider.ModAssetContentPath = null;
				AssetWarning = "Mocktail asset synchronization failed, starting without mods: " + ex.Message;
				return OperationResult.Success();
			}
		}
		finally
		{
			PreparationLock.Release();
		}
	}

	private static void AddMocktailLegacyFontOverrides(List<SourceAsset> sourceAssets, string baseAssetsRoot)
	{
		SourceAsset? customFont = sourceAssets.FirstOrDefault(static asset =>
			string.Equals(asset.RelativePath, "content/fonts/CustomFont.ttf", StringComparison.OrdinalIgnoreCase));
		if (customFont is null)
			return;

		HashSet<string> existing = new(sourceAssets.Select(static asset => asset.RelativePath), StringComparer.OrdinalIgnoreCase);
		string legacyFontsDir = Path.Combine(baseAssetsRoot, "fonts");
		if (Directory.Exists(legacyFontsDir))
		{
			foreach (string file in Directory.EnumerateFiles(legacyFontsDir, "*.ttf"))
			{
				string fileName = Path.GetFileName(file);
				string legacyTarget = "fonts/" + fileName;
				if (existing.Add(legacyTarget))
					sourceAssets.Add(new SourceAsset(legacyTarget, customFont.SourcePath));
				string contentTarget = "content/fonts/" + fileName;
				if (existing.Add(contentTarget))
					sourceAssets.Add(new SourceAsset(contentTarget, customFont.SourcePath));
			}
		}

		string mappingsFile = Path.Combine(baseAssetsRoot, "android", "fonts", "font-mappings.json");
		if (File.Exists(mappingsFile))
		{
			try
			{
				using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(mappingsFile));
				if (doc.RootElement.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement entry in doc.RootElement.EnumerateArray())
					{
						if (entry.ValueKind == JsonValueKind.Object
							&& entry.TryGetProperty("font", out JsonElement fontElement)
							&& fontElement.ValueKind == JsonValueKind.String
							&& fontElement.GetString() is { Length: > 0 } fontFile
							&& !fontFile.Contains('/')
							&& !fontFile.Contains('\\'))
						{
							string target = "content/fonts/" + fontFile;
							if (existing.Add(target))
								sourceAssets.Add(new SourceAsset(target, customFont.SourcePath));
						}
					}
				}
			}
			catch (Exception)
			{
			}
		}
	}

	private static HashSet<string> BuildOverrideDirectorySet(IReadOnlyList<SourceAsset> sourceAssets)
	{
		HashSet<string> directories = new(StringComparer.OrdinalIgnoreCase) { string.Empty, "content" };
		foreach (SourceAsset asset in sourceAssets)
		{
			string current = asset.RelativePath;
			while (true)
			{
				int separator = current.LastIndexOf('/');
				if (separator <= 0)
					break;
				current = current[..separator];
				if (!directories.Add(current))
					break;
			}
		}
		return directories;
	}

	private static void MirrorMocktailBaseTree(
		string baseDirectory,
		string destinationDirectory,
		string relativeDirectory,
		HashSet<string> overrideDirectories,
		Dictionary<string, SourceAsset> overrideMap,
		CancellationToken cancellationToken)
	{
		if (!Directory.Exists(baseDirectory))
			return;

		foreach (FileSystemInfo entry in new DirectoryInfo(baseDirectory).EnumerateFileSystemInfos())
		{
			cancellationToken.ThrowIfCancellationRequested();
			string childRelative = string.IsNullOrEmpty(relativeDirectory)
				? entry.Name
				: relativeDirectory + "/" + entry.Name;
			string destinationPath = Path.Combine(destinationDirectory, entry.Name);

			if (entry is DirectoryInfo)
			{
				if (overrideDirectories.Contains(childRelative))
				{
					Directory.CreateDirectory(destinationPath);
					MirrorMocktailBaseTree(entry.FullName, destinationPath, childRelative, overrideDirectories, overrideMap, cancellationToken);
				}
				else
				{
					string relativeTarget = Path.GetRelativePath(destinationDirectory, entry.FullName);
					Directory.CreateSymbolicLink(destinationPath, relativeTarget);
				}
			}
			else if (entry is FileInfo)
			{
				if (overrideMap.ContainsKey(childRelative))
					continue;
				string relativeTarget = Path.GetRelativePath(destinationDirectory, entry.FullName);
				File.CreateSymbolicLink(destinationPath, relativeTarget);
			}
		}
	}

	private static void CreateOverlayBridgeLink(string sourceDirectory, string linkPath, string relativeTarget)
	{
		if (!Directory.Exists(sourceDirectory) && new DirectoryInfo(sourceDirectory).LinkTarget is null)
			return;
		if (Directory.Exists(linkPath) || File.Exists(linkPath) || new DirectoryInfo(linkPath).LinkTarget is not null)
			return;
		Directory.CreateSymbolicLink(linkPath, relativeTarget);
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, true);
		}
		catch (Exception)
		{
		}
	}

	public Task<OperationResult> PrepareStudioAsync(LinuxVinegarInstallationKind kind, CancellationToken cancellationToken = default)
	{
		return PrepareStudioAsync(kind, new LinuxStudioPreparationOptions(), cancellationToken);
	}

	public async Task<OperationResult> PrepareStudioAsync(LinuxVinegarInstallationKind kind, LinuxStudioPreparationOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);

		string targetDirectory = kind == LinuxVinegarInstallationKind.Native
			? _paths.NativeVinegarStudioOverlayDirectory
			: _paths.FlatpakVinegarStudioOverlayDirectory;
		string manifestFile = kind == LinuxVinegarInstallationKind.Native
			? _paths.NativeVinegarAssetManifestFile
			: _paths.FlatpakVinegarAssetManifestFile;
		string configurationFile = kind == LinuxVinegarInstallationKind.Native
			? _paths.NativeVinegarConfigurationFile
			: _paths.FlatpakVinegarConfigurationFile;
		string flagManifestFile = kind == LinuxVinegarInstallationKind.Native
			? _paths.NativeVinegarFlagManifestFile
			: _paths.FlatpakVinegarFlagManifestFile;
		string versionsDirectory = kind == LinuxVinegarInstallationKind.Native
			? _paths.NativeVinegarVersionsDirectory
			: _paths.FlatpakVinegarVersionsDirectory;
		string settingsManifestFile = kind == LinuxVinegarInstallationKind.Native
			? _paths.NativeVinegarSettingsManifestFile
			: _paths.FlatpakVinegarSettingsManifestFile;

		await PreparationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			OperationResult settingsResult = await MergeVinegarConfigurationAsync(
				configurationFile,
				settingsManifestFile,
				options.NativeConfiguration,
				cancellationToken).ConfigureAwait(false);
			if (!settingsResult.Succeeded)
			{
				DamagedConfigurationFile = settingsResult.Failure?.Code == DamagedVinegarCode ? configurationFile : null;
				return settingsResult;
			}

			OperationResult flagsResult = await MergeVinegarFlagsAsync(configurationFile, flagManifestFile, options.UseFastFlagManager, cancellationToken).ConfigureAwait(false);
			if (!flagsResult.Succeeded)
			{
				DamagedConfigurationFile = flagsResult.Failure?.Code == DamagedVinegarCode ? configurationFile : null;
				return flagsResult;
			}

			return await SynchronizeAssetsAsync(
				targetDirectory,
				manifestFile,
				relative => string.Equals(relative, ClientSettingsRelativePath, StringComparison.OrdinalIgnoreCase) || options.IgnoreModFile?.Invoke(relative) == true,
				cancellationToken,
				versionsDirectory,
				includeSourceDirectory: options.ApplyModifications,
				additionalSources: options.ApplyModifications ? options.AdditionalModSources : null,
				baseSources: await FindBaseSourcesAsync(options.FindBaseSources, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		}
		finally
		{
			PreparationLock.Release();
		}
	}

	public OperationResult ResetDamagedConfiguration()
	{
		if (DamagedConfigurationFile is not { } damaged)
			return OperationResult.Fail("LinuxConfigurationNotDamaged", "No damaged runtime configuration was found");
		try
		{
			RetainedConfigurationFile = RetainDamagedFile(damaged);
			File.Delete(damaged);
			DamagedConfigurationFile = null;
			return OperationResult.Success();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return OperationResult.Fail("LinuxConfigurationResetFailed", "The damaged configuration could not be set aside: " + ex.Message);
		}
	}

	private static string RetainDamagedFile(string configurationFile)
	{
		for (int index = 0; ; index++)
		{
			string retained = configurationFile + ".invalid" + (index == 0 ? string.Empty : "." + index.ToString(CultureInfo.InvariantCulture));
			if (File.Exists(retained))
			{
				if (File.ReadAllBytes(retained).AsSpan().SequenceEqual(File.ReadAllBytes(configurationFile)))
					return retained;
				continue;
			}
			File.Copy(configurationFile, retained);
			return retained;
		}
	}

	private async Task<OperationResult> MergeSoberConfigurationAsync(LinuxPlayerPreparationOptions options, CancellationToken cancellationToken)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			JsonObject sourceFlags;
			if (options.UseFastFlagManager)
			{
				OperationResult<JsonObject> sourceResult = await ReadClientFlagsAsync(cancellationToken).ConfigureAwait(false);
				if (!sourceResult.Succeeded || sourceResult.Value is null)
					return OperationResult.Fail(sourceResult.Failure!.Code, sourceResult.Failure.Message, sourceResult.Failure.State);
				sourceFlags = sourceResult.Value;
			}
			else
			{
				sourceFlags = new JsonObject();
			}

			OperationResult<Dictionary<string, JsonNode?>> settingsResult = BuildNativeSettings(options.NativeConfiguration);
			if (!settingsResult.Succeeded || settingsResult.Value is null)
				return OperationResult.Fail(settingsResult.Failure!.Code, settingsResult.Failure.Message, settingsResult.Failure.State);
			Dictionary<string, JsonNode?> sourceSettings = settingsResult.Value;

			OperationResult initialFlagManifestSafety = EnsureManifestSafety(_paths.SoberFlagManifestFile);
			if (!initialFlagManifestSafety.Succeeded)
				return initialFlagManifestSafety;
			OperationResult<SoberOwnershipManifest> previousResult = await ReadFlagManifestAsync(_paths.SoberFlagManifestFile, cancellationToken).ConfigureAwait(false);
			if (!previousResult.Succeeded || previousResult.Value is null)
				return OperationResult.Fail(previousResult.Failure!.Code, previousResult.Failure.Message, previousResult.Failure.State);
			HashSet<string> previous = previousResult.Value.Flags;
			HashSet<string> previousSettings = previousResult.Value.Settings;
			HashSet<string> current = new(sourceFlags.Select(static pair => pair.Key), StringComparer.Ordinal);
			HashSet<string> currentSettings = new(sourceSettings.Keys, StringComparer.Ordinal);
			if (current.Count == 0 && previous.Count == 0 && currentSettings.Count == 0 && previousSettings.Count == 0)
				return OperationResult.Success();

			if (_soberProcessProbe is not null && await _soberProcessProbe.IsRunningAsync(cancellationToken).ConfigureAwait(false))
			{
				return OperationResult.Fail(
					"SoberRunning",
					"Sober is already running and would overwrite the configuration when it exits. Close Sober, then retry the launch.",
					CapabilityState.RequiresExternalRuntime);
			}

			string configurationFile = Path.GetFullPath(_paths.SoberConfigurationFile);
			string? configurationDirectory = Path.GetDirectoryName(configurationFile);
			if (string.IsNullOrWhiteSpace(configurationDirectory))
				return OperationResult.Fail("SoberConfigurationPathInvalid", "The Sober configuration path is invalid");

			OperationResult directorySafety = EnsureDirectorySafety(configurationDirectory);
			if (!directorySafety.Succeeded)
				return directorySafety;
			OperationResult fileSafety = ValidateDestinationFileSafety(configurationDirectory, configurationFile);
			if (!fileSafety.Succeeded)
				return fileSafety;

			JsonObject soberConfiguration;
			string header = string.Empty;
			if (File.Exists(configurationFile))
			{
				string existing = await File.ReadAllTextAsync(configurationFile, cancellationToken).ConfigureAwait(false);
				header = ExtractLeadingComments(existing);
				if (TryParseConfiguration(existing) is { } configurationObject)
				{
					soberConfiguration = configurationObject;
				}
				else
				{
					RetainedConfigurationFile = RetainDamagedFile(configurationFile);
					soberConfiguration = new JsonObject();
				}
			}
			else
			{
				soberConfiguration = new JsonObject();
			}

			JsonObject soberFlags;
			if (soberConfiguration["fflags"] is null)
			{
				soberFlags = new JsonObject();
				soberConfiguration["fflags"] = soberFlags;
			}
			else if (soberConfiguration["fflags"] is JsonObject existingFlags)
			{
				soberFlags = existingFlags;
			}
			else
			{
				soberFlags = new JsonObject();
				soberConfiguration["fflags"] = soberFlags;
			}

			foreach (string staleName in previous.Except(current, StringComparer.Ordinal))
				soberFlags.Remove(staleName);

			foreach (string rendererFlag in RendererSelectionFlags)
				soberFlags.Remove(rendererFlag);

			foreach ((string name, JsonNode? value) in sourceFlags)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!IsSafeFlagName(name))
					return OperationResult.Fail("SoberFlagNameInvalid", "Client settings contain an invalid flag name");
				if (RendererSelectionFlags.Contains(name))
					continue;
				OperationResult<JsonNode?> converted = ConvertFlagValue(name, value);
				if (!converted.Succeeded)
					return OperationResult.Fail(converted.Failure!.Code, converted.Failure.Message, converted.Failure.State);
				soberFlags[name] = converted.Value;
			}

			if (soberFlags.Count == 0 && soberConfiguration["fflags"] is JsonObject)
				soberConfiguration.Remove("fflags");

			foreach (string staleSetting in previousSettings.Except(currentSettings, StringComparer.Ordinal))
				soberConfiguration.Remove(staleSetting);

			foreach ((string key, JsonNode? value) in sourceSettings)
			{
				cancellationToken.ThrowIfCancellationRequested();
				soberConfiguration[key] = value;
			}

			HashSet<string> transactionManifest = new(previous, StringComparer.Ordinal);
			transactionManifest.UnionWith(current);
			HashSet<string> transactionSettings = new(previousSettings, StringComparer.Ordinal);
			transactionSettings.UnionWith(currentSettings);
			await WriteFlagManifestAsync(_paths.SoberFlagManifestFile, transactionManifest, transactionSettings, cancellationToken).ConfigureAwait(false);
			await WriteTextAtomicallyAsync(
				configurationFile,
				header + soberConfiguration.ToJsonString(JsonOptions) + "\n",
				false,
				cancellationToken).ConfigureAwait(false);
			await WriteFlagManifestAsync(_paths.SoberFlagManifestFile, current, currentSettings, cancellationToken).ConfigureAwait(false);
			return OperationResult.Success();
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (JsonException ex)
		{
			return OperationResult.Fail("SoberConfigurationInvalid", "Sober runtime configuration failed: " + ex.Message);
		}
		catch (Exception ex)
		{
			return OperationResult.Fail("SoberConfigurationFailed", "Sober runtime configuration failed: " + ex.Message);
		}
	}

	private async Task<OperationResult<JsonObject>> ReadClientFlagsAsync(CancellationToken cancellationToken)
	{
		string sourceFile = Path.Combine(_paths.ModsDirectory, "ClientSettings", "ClientAppSettings.json");
		if (!File.Exists(sourceFile))
			return OperationResult<JsonObject>.Success(new JsonObject());

		OperationResult sourceSafety = ValidateExistingFileSafety(_paths.ModsDirectory, sourceFile);
		if (!sourceSafety.Succeeded)
			return OperationResult<JsonObject>.Fail(sourceSafety.Failure!.Code, sourceSafety.Failure.Message, sourceSafety.Failure.State);

		byte[] content = await File.ReadAllBytesAsync(sourceFile, cancellationToken).ConfigureAwait(false);
		JsonNode? sourceNode = ParseOptionalJson(content, new JsonObject());
		return sourceNode is JsonObject sourceFlags
			? OperationResult<JsonObject>.Success(sourceFlags)
			: OperationResult<JsonObject>.Fail("ClientSettingsInvalid", "Client settings must contain a JSON object");
	}

	private static OperationResult<Dictionary<string, string>> BuildVinegarSettings(VinegarNativeConfigurationOptions? options)
	{
		Dictionary<string, string> settings = new(StringComparer.Ordinal);
		if (options is null)
			return OperationResult<Dictionary<string, string>>.Success(settings);

		if (options.Renderer is VinegarRenderer renderer)
			settings["renderer"] = QuoteTomlString(renderer.ToConfigValue());
		if (options.EnableGameMode is bool gamemode)
			settings["gamemode"] = gamemode ? "true" : "false";
		if (options.DiscordRpcEnabled is bool rpc)
			settings["discord_rpc"] = rpc ? "true" : "false";

		OperationResult text = AddVinegarText(settings, "gpu", options.Gpu);
		if (!text.Succeeded)
			return OperationResult<Dictionary<string, string>>.Fail(text.Failure!.Code, text.Failure.Message, text.Failure.State);
		text = AddVinegarText(settings, "virtual_desktop", options.VirtualDesktop);
		if (!text.Succeeded)
			return OperationResult<Dictionary<string, string>>.Fail(text.Failure!.Code, text.Failure.Message, text.Failure.State);
		text = AddVinegarText(settings, "launcher", options.Launcher);
		if (!text.Succeeded)
			return OperationResult<Dictionary<string, string>>.Fail(text.Failure!.Code, text.Failure.Message, text.Failure.State);
		text = AddVinegarText(settings, "forced_version", options.ForcedVersion);
		if (!text.Succeeded)
			return OperationResult<Dictionary<string, string>>.Fail(text.Failure!.Code, text.Failure.Message, text.Failure.State);
		text = AddVinegarText(settings, "channel", options.Channel);
		if (!text.Succeeded)
			return OperationResult<Dictionary<string, string>>.Fail(text.Failure!.Code, text.Failure.Message, text.Failure.State);
		text = AddVinegarText(settings, "wineroot", options.WineRoot);
		if (!text.Succeeded)
			return OperationResult<Dictionary<string, string>>.Fail(text.Failure!.Code, text.Failure.Message, text.Failure.State);

		return OperationResult<Dictionary<string, string>>.Success(settings);
	}

	private static OperationResult AddVinegarText(Dictionary<string, string> settings, string key, string? value)
	{
		if (value is null)
			return OperationResult.Success();

		string trimmed = value.Trim();
		if (trimmed.Length == 0)
			return OperationResult.Success();

		foreach (char character in trimmed)
		{
			if (char.IsControl(character))
				return OperationResult.Fail("VinegarSettingValueInvalid", "The Vinegar " + key + " value contains an unsupported character");
		}

		settings[key] = QuoteTomlString(trimmed);
		return OperationResult.Success();
	}

	private static async Task<OperationResult> MergeVinegarConfigurationAsync(
		string configurationFile,
		string manifestFile,
		VinegarNativeConfigurationOptions? options,
		CancellationToken cancellationToken)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			OperationResult<Dictionary<string, string>> builtResult = BuildVinegarSettings(options);
			if (!builtResult.Succeeded || builtResult.Value is null)
				return OperationResult.Fail(builtResult.Failure!.Code, builtResult.Failure.Message, builtResult.Failure.State);
			Dictionary<string, string> current = builtResult.Value;

			OperationResult manifestSafety = EnsureManifestSafety(manifestFile);
			if (!manifestSafety.Succeeded)
				return manifestSafety;

			OperationResult<SoberOwnershipManifest> previousResult = await ReadFlagManifestAsync(
				manifestFile,
				ManagedVinegarSettingKeys,
				cancellationToken).ConfigureAwait(false);
			if (!previousResult.Succeeded || previousResult.Value is null)
				return OperationResult.Fail(previousResult.Failure!.Code, previousResult.Failure.Message, previousResult.Failure.State);
			HashSet<string> previous = previousResult.Value.Settings;

			if (current.Count == 0 && previous.Count == 0)
				return OperationResult.Success();

			string fullConfigurationFile = Path.GetFullPath(configurationFile);
			string? configurationDirectory = Path.GetDirectoryName(fullConfigurationFile);
			if (string.IsNullOrWhiteSpace(configurationDirectory))
				return OperationResult.Fail("VinegarConfigurationPathInvalid", "The Vinegar configuration path is invalid");
			OperationResult directorySafety = EnsureDirectorySafety(configurationDirectory);
			if (!directorySafety.Succeeded)
				return directorySafety;
			OperationResult fileSafety = ValidateDestinationFileSafety(configurationDirectory, fullConfigurationFile);
			if (!fileSafety.Succeeded)
				return fileSafety;

			string existing = File.Exists(fullConfigurationFile)
				? await File.ReadAllTextAsync(fullConfigurationFile, cancellationToken).ConfigureAwait(false)
				: string.Empty;
			OperationResult<string> merged = MergeVinegarToml(existing, current, previous, StudioTableParts, false);
			if (!merged.Succeeded || merged.Value is null)
				return OperationResult.Fail(merged.Failure!.Code, merged.Failure.Message, merged.Failure.State);

			HashSet<string> transactionManifest = new(previous, StringComparer.Ordinal);
			transactionManifest.UnionWith(current.Keys);
			await WriteFlagManifestAsync(manifestFile, [], transactionManifest, cancellationToken).ConfigureAwait(false);
			await WriteTextAtomicallyAsync(fullConfigurationFile, merged.Value, false, cancellationToken).ConfigureAwait(false);
			await WriteFlagManifestAsync(manifestFile, [], current.Keys, cancellationToken).ConfigureAwait(false);
			return OperationResult.Success();
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return OperationResult.Fail("VinegarConfigurationFailed", "The Vinegar configuration could not be updated: " + ex.Message);
		}
	}

	private async Task<OperationResult> MergeVinegarFlagsAsync(string configurationFile, string manifestFile, bool applyFlags, CancellationToken cancellationToken)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			JsonObject sourceFlags;
			if (applyFlags)
			{
				OperationResult<JsonObject> sourceResult = await ReadClientFlagsAsync(cancellationToken).ConfigureAwait(false);
				if (!sourceResult.Succeeded || sourceResult.Value is null)
					return OperationResult.Fail(sourceResult.Failure!.Code, sourceResult.Failure.Message, sourceResult.Failure.State);
				sourceFlags = sourceResult.Value;
			}
			else
			{
				sourceFlags = new JsonObject();
			}
			OperationResult initialManifestSafety = EnsureManifestSafety(manifestFile);
			if (!initialManifestSafety.Succeeded)
				return initialManifestSafety;
			OperationResult<SoberOwnershipManifest> previousResult = await ReadFlagManifestAsync(manifestFile, cancellationToken).ConfigureAwait(false);
			if (!previousResult.Succeeded || previousResult.Value is null)
				return OperationResult.Fail(previousResult.Failure!.Code, previousResult.Failure.Message, previousResult.Failure.State);
			HashSet<string> previous = previousResult.Value.Flags;
			HashSet<string> current = new(sourceFlags.Select(static pair => pair.Key), StringComparer.Ordinal);
			if (current.Count == 0 && previous.Count == 0)
				return OperationResult.Success();

			string fullConfigurationFile = Path.GetFullPath(configurationFile);
			string? configurationDirectory = Path.GetDirectoryName(fullConfigurationFile);
			if (string.IsNullOrWhiteSpace(configurationDirectory))
				return OperationResult.Fail("VinegarConfigurationPathInvalid", "The Vinegar configuration path is invalid");
			OperationResult directorySafety = EnsureDirectorySafety(configurationDirectory);
			if (!directorySafety.Succeeded)
				return directorySafety;
			OperationResult fileSafety = ValidateDestinationFileSafety(configurationDirectory, fullConfigurationFile);
			if (!fileSafety.Succeeded)
				return fileSafety;

			Dictionary<string, string> serializedFlags = new(StringComparer.Ordinal);
			foreach ((string name, JsonNode? value) in sourceFlags)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!IsSafeFlagName(name))
					return OperationResult.Fail("VinegarFlagNameInvalid", "Client settings contain an invalid flag name");
				OperationResult<JsonNode?> converted = ConvertFlagValue(name, value);
				if (!converted.Succeeded)
					return OperationResult.Fail(converted.Failure!.Code, converted.Failure.Message, converted.Failure.State);
				OperationResult<string> formatted = FormatTomlValue(converted.Value);
				if (!formatted.Succeeded || formatted.Value is null)
					return OperationResult.Fail(formatted.Failure!.Code, formatted.Failure.Message, formatted.Failure.State);
				serializedFlags[name] = formatted.Value;
			}

			string existing = File.Exists(fullConfigurationFile)
				? await File.ReadAllTextAsync(fullConfigurationFile, cancellationToken).ConfigureAwait(false)
				: string.Empty;
			OperationResult<string> merged = MergeVinegarToml(existing, serializedFlags, previous);
			if (!merged.Succeeded || merged.Value is null)
				return OperationResult.Fail(merged.Failure!.Code, merged.Failure.Message, merged.Failure.State);

			HashSet<string> transactionManifest = new(previous, StringComparer.Ordinal);
			transactionManifest.UnionWith(current);
			await WriteFlagManifestAsync(manifestFile, transactionManifest, cancellationToken).ConfigureAwait(false);
			await WriteTextAtomicallyAsync(fullConfigurationFile, merged.Value, false, cancellationToken).ConfigureAwait(false);
			await WriteFlagManifestAsync(manifestFile, current, cancellationToken).ConfigureAwait(false);
			return OperationResult.Success();
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (JsonException ex)
		{
			return OperationResult.Fail("VinegarConfigurationInvalid", "Vinegar runtime configuration failed: " + ex.Message);
		}
		catch (Exception ex)
		{
			return OperationResult.Fail("VinegarConfigurationFailed", "Vinegar runtime configuration failed: " + ex.Message);
		}
	}

	private static OperationResult<string> MergeVinegarToml(string existing, IReadOnlyDictionary<string, string> current, IReadOnlySet<string> previous)
	{
		return MergeVinegarToml(existing, current, previous, StudioFlagsTableParts);
	}

	private static OperationResult<string> MergeVinegarToml(
		string existing,
		IReadOnlyDictionary<string, string> current,
		IReadOnlySet<string> previous,
		IReadOnlyList<string> tableParts,
		bool quoteKeys = true)
	{
		string tableName = string.Join('.', tableParts);
		try
		{
			string lineEnding = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
			DocumentSyntax document = SyntaxParser.ParseStrict(existing);
			TableSyntax? section = null;
			foreach (TableSyntaxBase candidate in document.Tables)
			{
				if (candidate is not TableSyntax table || !IsTable(table, tableParts))
					continue;
				if (section is not null)
					return OperationResult<string>.Fail(DamagedVinegarCode, "The Vinegar configuration contains more than one " + tableName + " table");
				section = table;
			}

			if (section is null)
			{
				DocumentSyntax tableDocument = SyntaxParser.ParseStrict("[" + tableName + "]" + lineEnding);
				section = tableDocument.Tables.GetChild(0) as TableSyntax;
				if (section is null)
					return OperationResult<string>.Fail("VinegarConfigurationInvalid", "The Vinegar " + tableName + " table could not be created");
				tableDocument.Tables.RemoveChild(section);
				document.Tables.Add(section);
			}

			HashSet<string> managed = new(previous, StringComparer.Ordinal);
			managed.UnionWith(current.Keys);
			foreach (KeyValueSyntax item in section.Items.ToList())
			{
				List<string>? parts = GetTomlKeyParts(item.Key);
				if (parts is { Count: 1 } && managed.Contains(parts[0]))
					section.Items.RemoveChild(item);
			}
			if (current.Count > 0)
			{
				if (section.Items.ChildrenCount > 0)
				{
					KeyValueSyntax? finalItem = section.Items.GetChild(section.Items.ChildrenCount - 1);
					if (finalItem is not null)
						finalItem.EndOfLineToken = CreateTomlLineEnding(finalItem.EndOfLineToken, lineEnding);
				}
				else
				{
					section.EndOfLineToken = CreateTomlLineEnding(section.EndOfLineToken, lineEnding);
				}
			}

			foreach ((string name, string value) in current.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
			{
				string keyText = quoteKeys ? QuoteTomlString(name) : name;
				DocumentSyntax itemDocument = SyntaxParser.ParseStrict(keyText + " = " + value + lineEnding);
				KeyValueSyntax? item = itemDocument.KeyValues.GetChild(0);
				if (item is null)
					return OperationResult<string>.Fail("VinegarConfigurationInvalid", "A Vinegar " + tableName + " entry could not be created");
				itemDocument.KeyValues.RemoveChild(item);
				item.EndOfLineToken = new SyntaxToken(TokenKind.NewLine, lineEnding);
				section.Items.Add(item);
			}

			return OperationResult<string>.Success(document.ToString());
		}
		catch (TomlException ex)
		{
			return OperationResult<string>.Fail(DamagedVinegarCode, "The Vinegar configuration is invalid: " + ex.Message);
		}
	}

	private static SyntaxToken CreateTomlLineEnding(SyntaxToken? previous, string lineEnding)
	{
		SyntaxToken token = new(TokenKind.NewLine, lineEnding)
		{
			LeadingTrivia = previous?.LeadingTrivia,
			TrailingTrivia = previous?.TrailingTrivia
		};
		if (previous is not null)
		{
			previous.LeadingTrivia = null;
			previous.TrailingTrivia = null;
		}
		return token;
	}

	private static readonly string[] StudioFlagsTableParts = ["studio", "fflags"];

	private static readonly string[] StudioTableParts = ["studio"];

	private static bool IsTable(TableSyntax table, IReadOnlyList<string> expected)
	{
		List<string>? parts = GetTomlKeyParts(table.Name);
		if (parts is null || parts.Count != expected.Count)
			return false;
		for (int index = 0; index < expected.Count; index++)
		{
			if (!string.Equals(parts[index], expected[index], StringComparison.Ordinal))
				return false;
		}

		return true;
	}

	private static List<string>? GetTomlKeyParts(KeySyntax? key)
	{
		if (key is null || GetTomlKeyPart(key.Key) is not string first)
			return null;
		List<string> parts = [first];
		foreach (DottedKeyItemSyntax item in key.DotKeys)
		{
			string? part = GetTomlKeyPart(item.Key);
			if (part is null)
				return null;
			parts.Add(part);
		}
		return parts;
	}

	private static string? GetTomlKeyPart(BareKeyOrStringValueSyntax? key)
	{
		return key switch
		{
			BareKeySyntax bare => bare.Key?.Text,
			StringValueSyntax quoted => quoted.Value,
			_ => null
		};
	}

	private static OperationResult<string> FormatTomlValue(JsonNode? value)
	{
		if (value is not JsonValue jsonValue)
			return OperationResult<string>.Fail("VinegarFlagValueInvalid", "Client settings contain a flag value that Vinegar cannot use");
		return jsonValue.GetValueKind() switch
		{
			JsonValueKind.True => OperationResult<string>.Success("true"),
			JsonValueKind.False => OperationResult<string>.Success("false"),
			JsonValueKind.Number => OperationResult<string>.Success(jsonValue.ToJsonString()),
			JsonValueKind.String => OperationResult<string>.Success(QuoteTomlString(jsonValue.GetValue<string>())),
			_ => OperationResult<string>.Fail("VinegarFlagValueInvalid", "Client settings contain a flag value that Vinegar cannot use")
		};
	}

	private static string QuoteTomlString(string value)
	{
		StringBuilder builder = new(value.Length + 2);
		builder.Append('"');
		foreach (char character in value)
		{
			builder.Append(character switch
			{
				'"' => "\\\"",
				'\\' => "\\\\",
				'\b' => "\\b",
				'\t' => "\\t",
				'\n' => "\\n",
				'\f' => "\\f",
				'\r' => "\\r",
				_ when char.IsControl(character) => "\\u" + ((int)character).ToString("X4", CultureInfo.InvariantCulture),
				_ => character.ToString()
			});
		}
		builder.Append('"');
		return builder.ToString();
	}

	private static Task<OperationResult<SoberOwnershipManifest>> ReadFlagManifestAsync(string manifestFile, CancellationToken cancellationToken)
	{
		return ReadFlagManifestAsync(manifestFile, ManagedSoberSettingKeys, cancellationToken);
	}

	private static async Task<OperationResult<SoberOwnershipManifest>> ReadFlagManifestAsync(string manifestFile, HashSet<string> managedSettingKeys, CancellationToken cancellationToken)
	{
		HashSet<string> names = new(StringComparer.Ordinal);
		HashSet<string> settings = new(StringComparer.Ordinal);
		if (!File.Exists(manifestFile))
			return OperationResult<SoberOwnershipManifest>.Success(new SoberOwnershipManifest(names, settings));

		byte[] content = await File.ReadAllBytesAsync(manifestFile, cancellationToken).ConfigureAwait(false);
		JsonNode? node = ParseOptionalJson(content, new JsonObject { ["names"] = new JsonArray() });
		if (node is not JsonObject manifest || manifest["names"] is not JsonArray entries)
			return OperationResult<SoberOwnershipManifest>.Fail("LinuxFlagManifestInvalid", "The managed flag manifest must contain a names array");
		foreach (JsonNode? entry in entries)
		{
			if (entry is not JsonValue value || !value.TryGetValue(out string? name) || !IsSafeFlagName(name))
				return OperationResult<SoberOwnershipManifest>.Fail("LinuxFlagManifestInvalid", "The managed flag manifest contains an invalid flag name");
			names.Add(name);
		}

		if (manifest["settings"] is JsonNode settingsNode)
		{
			if (settingsNode is not JsonArray settingsEntries)
				return OperationResult<SoberOwnershipManifest>.Fail("LinuxFlagManifestInvalid", "The managed flag manifest must contain a settings array");
			foreach (JsonNode? entry in settingsEntries)
			{
				if (entry is not JsonValue value || !value.TryGetValue(out string? key) || key is null || !managedSettingKeys.Contains(key))
					return OperationResult<SoberOwnershipManifest>.Fail("LinuxFlagManifestInvalid", "The managed flag manifest contains an unmanaged runtime setting");
				settings.Add(key);
			}
		}

		return OperationResult<SoberOwnershipManifest>.Success(new SoberOwnershipManifest(names, settings));
	}

	private static Task WriteFlagManifestAsync(string manifestFile, IEnumerable<string> names, CancellationToken cancellationToken)
	{
		return WriteFlagManifestAsync(manifestFile, names, [], cancellationToken);
	}

	private static Task WriteFlagManifestAsync(string manifestFile, IEnumerable<string> names, IEnumerable<string> settings, CancellationToken cancellationToken)
	{
		JsonArray entries = new(names.Order(StringComparer.Ordinal).Select(static name => (JsonNode?)JsonValue.Create(name)).ToArray());
		JsonArray settingEntries = new(settings.Order(StringComparer.Ordinal).Select(static key => (JsonNode?)JsonValue.Create(key)).ToArray());
		JsonObject manifest = new()
		{
			["names"] = entries,
			["settings"] = settingEntries
		};
		return WriteJsonAtomicallyAsync(manifestFile, manifest, true, cancellationToken);
	}

	private static OperationResult<Dictionary<string, JsonNode?>> BuildNativeSettings(SoberNativeConfigurationOptions? options)
	{
		Dictionary<string, JsonNode?> settings = new(StringComparer.Ordinal);
		if (options is null)
			return OperationResult<Dictionary<string, JsonNode?>>.Success(settings);

		AddNativeSetting(settings, "allow_gamepad_permission", options.AllowGamepadPermission);
		AddNativeSetting(settings, "close_on_leave", options.CloseOnLeave);
		AddNativeSetting(settings, "discord_rpc_enabled", options.DiscordRpcEnabled);
		AddNativeSetting(settings, "discord_rpc_show_join_button", options.DiscordRpcShowJoinButton);
		AddNativeSetting(settings, "enable_gamemode", options.EnableGameMode);
		AddNativeSetting(settings, "enable_hidpi", options.EnableHiDpi);
		AddNativeSetting(settings, "enable_mobile_home_screen", options.EnableMobileHomeScreen);
		AddNativeSetting(settings, "server_location_indicator_enabled", options.ServerLocationIndicatorEnabled);
		AddNativeSetting(settings, "use_console_experience", options.UseConsoleExperience);
		AddNativeSetting(settings, "use_libsecret", options.UseLibsecret);
		AddNativeSetting(settings, "use_opengl", options.UseOpenGl);

		if (options.GraphicsOptimizationMode is SoberGraphicsOptimizationMode graphics)
		{
			string? value = graphics switch
			{
				SoberGraphicsOptimizationMode.Quality => "quality",
				SoberGraphicsOptimizationMode.Balanced => "balanced",
				SoberGraphicsOptimizationMode.Performance => "performance",
				_ => null
			};
			if (value is null)
				return OperationResult<Dictionary<string, JsonNode?>>.Fail("SoberSettingValueInvalid", "The selected Sober graphics mode is not supported");
			settings["graphics_optimization_mode"] = JsonValue.Create(value);
		}

		if (options.TouchMode is SoberTouchMode touch)
		{
			string? value = touch switch
			{
				SoberTouchMode.Off => "off",
				SoberTouchMode.On => "on",
				SoberTouchMode.FakeOff => "fake-off",
				_ => null
			};
			if (value is null)
				return OperationResult<Dictionary<string, JsonNode?>>.Fail("SoberSettingValueInvalid", "The selected Sober touch mode is not supported");
			settings["touch_mode"] = JsonValue.Create(value);
		}

		return OperationResult<Dictionary<string, JsonNode?>>.Success(settings);
	}

	private static void AddNativeSetting(Dictionary<string, JsonNode?> settings, string key, bool? value)
	{
		if (value is bool resolved)
			settings[key] = JsonValue.Create(resolved);
	}

	private static bool IsSafeFlagName(string? name)
	{
		return !string.IsNullOrWhiteSpace(name) && FlagNameExpression.IsMatch(name);
	}

	private static OperationResult EnsureManifestSafety(string manifestFile)
	{
		string manifestPath = Path.GetFullPath(manifestFile);
		string? directory = Path.GetDirectoryName(manifestPath);
		if (string.IsNullOrWhiteSpace(directory))
			return OperationResult.Fail("LinuxManifestPathInvalid", "The managed runtime manifest path is invalid");
		OperationResult directorySafety = EnsureDirectorySafety(directory);
		if (!directorySafety.Succeeded)
			return directorySafety;
		return ValidateDestinationFileSafety(directory, manifestPath);
	}

	private async Task<OperationResult> SynchronizeAssetsAsync(
		string targetDirectory,
		string manifestFile,
		Func<string, bool> exclude,
		CancellationToken cancellationToken,
		string? vinegarVersionsDirectory = null,
		SoberApkAssetIndex? assetIndex = null,
		bool includeSourceDirectory = true,
		IReadOnlyList<LinuxModSource>? additionalSources = null,
		IReadOnlyDictionary<string, IReadOnlyList<string>>? recoverableAssetHashes = null,
		IReadOnlyList<LinuxModSource>? baseSources = null)
	{
		List<StagedAsset> staged = [];
		SkippedAssets = [];
		AddedAssets = [];
		ConflictingAssets = [];
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			string sourceRoot = Path.GetFullPath(_paths.ModsDirectory);
			string targetRoot = Path.GetFullPath(targetDirectory);
			string manifestPath = Path.GetFullPath(manifestFile);
			if (IsContainedPath(targetRoot, manifestPath) || IsContainedPath(sourceRoot, manifestPath))
				return OperationResult.Fail("LinuxAssetManifestPathInvalid", "The managed asset manifest must be stored outside the source and overlay directories");

			OperationResult sourceSafety = ValidateSourceRootSafety(sourceRoot);
			if (!sourceSafety.Succeeded)
				return sourceSafety;
			OperationResult targetSafety = EnsureDirectorySafety(targetRoot);
			if (!targetSafety.Succeeded)
				return targetSafety;

			string? manifestDirectory = Path.GetDirectoryName(manifestPath);
			if (string.IsNullOrWhiteSpace(manifestDirectory))
				return OperationResult.Fail("LinuxAssetManifestPathInvalid", "The managed asset manifest path is invalid");
			OperationResult manifestDirectorySafety = EnsureDirectorySafety(manifestDirectory);
			if (!manifestDirectorySafety.Succeeded)
				return manifestDirectorySafety;
			OperationResult manifestSafety = ValidateDestinationFileSafety(manifestDirectory, manifestPath);
			if (!manifestSafety.Succeeded)
				return manifestSafety;

			OperationResult<HashSet<string>> previousResult = await ReadManifestAsync(manifestPath, cancellationToken).ConfigureAwait(false);
			if (!previousResult.Succeeded || previousResult.Value is null)
				return OperationResult.Fail(previousResult.Failure!.Code, previousResult.Failure.Message, previousResult.Failure.State);
			HashSet<string> previous = previousResult.Value;
			bool recoveredAssets = false;
			if (recoverableAssetHashes is not null)
			{
				foreach ((string relativePath, IReadOnlyList<string> hashes) in recoverableAssetHashes)
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (previous.Contains(relativePath))
						continue;
					OperationResult<string> candidate = ResolveContainedPath(targetRoot, relativePath);
					if (!candidate.Succeeded || candidate.Value is null)
						return OperationResult.Fail(candidate.Failure!.Code, candidate.Failure.Message, candidate.Failure.State);
					OperationResult safety = ValidateDestinationFileSafety(targetRoot, candidate.Value);
					if (!safety.Succeeded)
						return safety;
					if (!File.Exists(candidate.Value))
						continue;
					await using FileStream stream = new(candidate.Value, FileMode.Open, FileAccess.Read, FileShare.Read);
					string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
					if (hashes.Contains(hash, StringComparer.OrdinalIgnoreCase))
						recoveredAssets |= previous.Add(relativePath);
				}
			}

			OperationResult<List<SourceAsset>> sourceResult = includeSourceDirectory
				? EnumerateSourceAssets(sourceRoot, exclude, cancellationToken)
				: OperationResult<List<SourceAsset>>.Success([]);
			if (!sourceResult.Succeeded || sourceResult.Value is null)
				return OperationResult.Fail(sourceResult.Failure!.Code, sourceResult.Failure.Message, sourceResult.Failure.State);
			OperationResult<List<SourceAsset>> mergedResult = MergeSources(baseSources, sourceResult.Value, additionalSources, exclude);
			if (!mergedResult.Succeeded || mergedResult.Value is null)
				return OperationResult.Fail(mergedResult.Failure!.Code, mergedResult.Failure.Message, mergedResult.Failure.State);
			List<SourceAsset> sourceAssets = mergedResult.Value;
			if (assetIndex is not null)
			{
				List<LinuxSkippedAsset> skippedAssets = [];
				List<string> addedAssets = [];
				OperationResult<List<SourceAsset>> mappedResult = MapToPackageAssets(sourceAssets, assetIndex, skippedAssets, addedAssets);
				SkippedAssets = skippedAssets;
				AddedAssets = addedAssets;
				if (!mappedResult.Succeeded || mappedResult.Value is null)
					return OperationResult.Fail(mappedResult.Failure!.Code, mappedResult.Failure.Message, mappedResult.Failure.State);
				sourceAssets = mappedResult.Value;
			}

			List<SourceAsset> applicableAssets = [];
			List<string> conflictingAssets = [];
			List<SourceAsset> changedAssets = [];

			foreach (SourceAsset asset in sourceAssets)
			{
				cancellationToken.ThrowIfCancellationRequested();
				OperationResult<string> destinationResult = ResolveContainedPath(targetRoot, asset.RelativePath);
				if (!destinationResult.Succeeded || destinationResult.Value is null)
					return OperationResult.Fail(destinationResult.Failure!.Code, destinationResult.Failure.Message, destinationResult.Failure.State);
				string destination = destinationResult.Value;
				OperationResult destinationSafety = ValidateDestinationFileSafety(targetRoot, destination);
				if (!destinationSafety.Succeeded)
					return destinationSafety;
				if (Directory.Exists(destination) || (File.Exists(destination) && !previous.Contains(asset.RelativePath)))
				{
					conflictingAssets.Add(asset.RelativePath);
					continue;
				}
				applicableAssets.Add(asset);
				if (!File.Exists(destination) || !await FilesEqualAsync(asset.SourcePath, destination, cancellationToken).ConfigureAwait(false))
					changedAssets.Add(asset);
			}
			sourceAssets = applicableAssets;
			ConflictingAssets = conflictingAssets;
			if (conflictingAssets.Count > 0)
				AddedAssets = AddedAssets.Except(conflictingAssets, StringComparer.Ordinal).ToArray();
			HashSet<string> current = new(sourceAssets.Select(asset => asset.RelativePath), StringComparer.Ordinal);

			foreach (string staleRelativePath in previous.Except(current, StringComparer.Ordinal))
			{
				OperationResult<string> staleResult = ResolveContainedPath(targetRoot, staleRelativePath);
				if (!staleResult.Succeeded || staleResult.Value is null)
					return OperationResult.Fail(staleResult.Failure!.Code, staleResult.Failure.Message, staleResult.Failure.State);
				OperationResult staleSafety = ValidateDestinationFileSafety(targetRoot, staleResult.Value);
				if (!staleSafety.Succeeded)
					return staleSafety;
			}

			if (!string.IsNullOrWhiteSpace(vinegarVersionsDirectory))
			{
				string refreshFile = GetRefreshFileForManifest(manifestPath);
				OperationResult refreshSafety = EnsureManifestSafety(refreshFile);
				if (!refreshSafety.Succeeded)
					return refreshSafety;
				if (File.Exists(refreshFile))
					File.Delete(refreshFile);

				OperationResult deployments = await SynchronizeVinegarDeploymentsAsync(
					vinegarVersionsDirectory,
					sourceAssets,
					previous,
					current,
					cancellationToken).ConfigureAwait(false);
				if (!deployments.Succeeded)
					return deployments;
			}

			if (!recoveredAssets && changedAssets.Count == 0 && previous.SetEquals(current))
				return OperationResult.Success();

			foreach (SourceAsset asset in changedAssets)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string destination = ResolveContainedPath(targetRoot, asset.RelativePath).Value!;
				string? destinationParent = Path.GetDirectoryName(destination);
				if (string.IsNullOrWhiteSpace(destinationParent))
					return OperationResult.Fail("LinuxAssetDestinationInvalid", "A managed asset destination is invalid");
				OperationResult parentSafety = EnsureContainedDirectorySafety(targetRoot, destinationParent);
				if (!parentSafety.Succeeded)
					return parentSafety;
				string stagedFile = Path.Combine(destinationParent, ".voidstrap." + Guid.NewGuid().ToString("N") + ".tmp");
				await CopyFileAsync(asset.SourcePath, stagedFile, cancellationToken).ConfigureAwait(false);
				staged.Add(new StagedAsset(stagedFile, destination));
			}

			HashSet<string> transactionManifest = new(previous, StringComparer.Ordinal);
			transactionManifest.UnionWith(current);
			await WriteManifestAsync(manifestPath, transactionManifest, cancellationToken).ConfigureAwait(false);

			foreach (StagedAsset asset in staged)
			{
				cancellationToken.ThrowIfCancellationRequested();
				File.Move(asset.StagedPath, asset.DestinationPath, true);
			}

			foreach (string staleRelativePath in previous.Except(current, StringComparer.Ordinal))
			{
				cancellationToken.ThrowIfCancellationRequested();
				string stalePath = ResolveContainedPath(targetRoot, staleRelativePath).Value!;
				if (File.Exists(stalePath))
					File.Delete(stalePath);
				RemoveEmptyParents(targetRoot, Path.GetDirectoryName(stalePath));
			}

			await WriteManifestAsync(manifestPath, current, cancellationToken).ConfigureAwait(false);
			return OperationResult.Success();
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (JsonException ex)
		{
			return OperationResult.Fail("LinuxAssetManifestInvalid", "The managed asset manifest is invalid: " + ex.Message);
		}
		catch (Exception ex)
		{
			return OperationResult.Fail("LinuxAssetSyncFailed", "Linux asset synchronization failed: " + ex.Message);
		}
		finally
		{
			foreach (StagedAsset asset in staged)
			{
				try
				{
					if (File.Exists(asset.StagedPath))
						File.Delete(asset.StagedPath);
				}
				catch
				{
				}
			}
		}
	}

	private static string GetRefreshFileForManifest(string manifestFile)
	{
		const string suffix = ".assets.json";
		return manifestFile.EndsWith(suffix, StringComparison.Ordinal)
			? manifestFile[..^suffix.Length] + ".refresh.json"
			: manifestFile + ".refresh.json";
	}


	public const string VinegarBackupSuffix = ".voidstrap-original";

	private static async Task<OperationResult> SynchronizeVinegarDeploymentsAsync(
		string versionsDirectory,
		IReadOnlyList<SourceAsset> sourceAssets,
		IReadOnlySet<string> previous,
		IReadOnlySet<string> current,
		CancellationToken cancellationToken)
	{
		OperationResult<List<string>> deploymentsResult = GetVinegarDeployments(versionsDirectory);
		if (!deploymentsResult.Succeeded || deploymentsResult.Value is null)
			return OperationResult.Fail(deploymentsResult.Failure!.Code, deploymentsResult.Failure.Message, deploymentsResult.Failure.State);
		if (deploymentsResult.Value.Count == 0)
			return OperationResult.Success();

		string versionsRoot = Path.GetFullPath(versionsDirectory);
		List<string> stale = previous.Except(current, StringComparer.Ordinal).ToList();

		foreach (string deployment in deploymentsResult.Value)
		{
			cancellationToken.ThrowIfCancellationRequested();
			OperationResult<string> rootResult = ResolveContainedPath(versionsRoot, deployment);
			if (!rootResult.Succeeded || rootResult.Value is null)
				return OperationResult.Fail(rootResult.Failure!.Code, rootResult.Failure.Message, rootResult.Failure.State);
			string deploymentRoot = rootResult.Value;
			if (!Directory.Exists(deploymentRoot))
				continue;

			foreach (SourceAsset asset in sourceAssets)
			{
				cancellationToken.ThrowIfCancellationRequested();
				OperationResult<string> destinationResult = ResolveContainedPath(deploymentRoot, asset.RelativePath);
				if (!destinationResult.Succeeded || destinationResult.Value is null)
					return OperationResult.Fail(destinationResult.Failure!.Code, destinationResult.Failure.Message, destinationResult.Failure.State);
				string destination = destinationResult.Value;

				OperationResult destinationSafety = ValidateDestinationFileSafety(deploymentRoot, destination);
				if (!destinationSafety.Succeeded)
					return destinationSafety;

				if (File.Exists(destination) && await FilesEqualAsync(asset.SourcePath, destination, cancellationToken).ConfigureAwait(false))
					continue;

				string? parent = Path.GetDirectoryName(destination);
				if (string.IsNullOrWhiteSpace(parent))
					return OperationResult.Fail("LinuxAssetDestinationInvalid", "A managed asset destination is invalid");
				OperationResult parentSafety = EnsureContainedDirectorySafety(deploymentRoot, parent);
				if (!parentSafety.Succeeded)
					return parentSafety;

				string backup = destination + VinegarBackupSuffix;
				if (File.Exists(destination) && !File.Exists(backup))
					File.Move(destination, backup);

				string stagedFile = Path.Combine(parent, ".voidstrap." + Guid.NewGuid().ToString("N") + ".tmp");
				await CopyFileAsync(asset.SourcePath, stagedFile, cancellationToken).ConfigureAwait(false);
				File.Move(stagedFile, destination, true);
			}

			foreach (string staleRelativePath in stale)
			{
				cancellationToken.ThrowIfCancellationRequested();
				OperationResult<string> staleResult = ResolveContainedPath(deploymentRoot, staleRelativePath);
				if (!staleResult.Succeeded || staleResult.Value is null)
					return OperationResult.Fail(staleResult.Failure!.Code, staleResult.Failure.Message, staleResult.Failure.State);
				string stalePath = staleResult.Value;
				OperationResult staleSafety = ValidateDestinationFileSafety(deploymentRoot, stalePath);
				if (!staleSafety.Succeeded)
					return staleSafety;

				string backup = stalePath + VinegarBackupSuffix;
				if (File.Exists(backup))
				{
					File.Move(backup, stalePath, true);
					continue;
				}

				if (File.Exists(stalePath))
					File.Delete(stalePath);
				RemoveEmptyParents(deploymentRoot, Path.GetDirectoryName(stalePath));
			}
		}

		return OperationResult.Success();
	}

	private static OperationResult<List<string>> GetVinegarDeployments(string versionsDirectory)
	{
		string versionsRoot = Path.GetFullPath(versionsDirectory);
		if (!Directory.Exists(versionsRoot))
			return OperationResult<List<string>>.Success([]);
		if (IsSymbolicLink(new DirectoryInfo(versionsRoot)))
			return OperationResult<List<string>>.Fail("VinegarVersionsLinkRejected", "The Vinegar versions directory cannot be a symbolic link");

		List<string> deployments = [];
		foreach (DirectoryInfo directory in new DirectoryInfo(versionsRoot).EnumerateDirectories())
		{
			if (IsSymbolicLink(directory) || !IsSafeRelativePath(directory.Name))
				return OperationResult<List<string>>.Fail("VinegarDeploymentInvalid", "The Vinegar versions directory contains an unsafe deployment");
			deployments.Add(directory.Name);
		}
		deployments.Sort(StringComparer.Ordinal);
		return OperationResult<List<string>>.Success(deployments);
	}


	private static async Task<bool> FilesEqualAsync(string leftPath, string rightPath, CancellationToken cancellationToken)
	{
		FileInfo leftInfo = new(leftPath);
		FileInfo rightInfo = new(rightPath);
		if (leftInfo.Length != rightInfo.Length)
			return false;

		await using FileStream left = new(leftPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		await using FileStream right = new(rightPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		byte[] leftHash = await SHA256.HashDataAsync(left, cancellationToken).ConfigureAwait(false);
		byte[] rightHash = await SHA256.HashDataAsync(right, cancellationToken).ConfigureAwait(false);
		return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
	}

	internal static OperationResult<List<SourceAsset>> MapToPackageAssets(List<SourceAsset> sourceAssets, SoberApkAssetIndex assetIndex)
	{
		return MapToPackageAssets(sourceAssets, assetIndex, null);
	}

	private static readonly string[] AdditiveAssetRoots = ["content/", "PlatformContent/", "ExtraContent/"];

	private static readonly string[] NonAssetExtensions = [".bak", ".txt", ".md", ".log", ".lock", ".ini", ".old"];
	private static readonly string[] IgnoredSourceArtifactExtensions = [".bak", ".old", ".tmp", ".swp", ".lock"];

	internal static bool IsIgnoredSourceArtifact(string relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath) || relativePath.EndsWith('~'))
			return true;
		foreach (string extension in IgnoredSourceArtifactExtensions)
			if (relativePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
				return true;
		return false;
	}

	private static string? FindUnsupportedExtension(string relativePath) =>
		NonAssetExtensions.FirstOrDefault(candidate => relativePath.EndsWith(candidate, StringComparison.OrdinalIgnoreCase));

	internal static bool IsAdditiveAsset(string relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath))
			return false;

		foreach (string extension in NonAssetExtensions)
		{
			if (relativePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
				return false;
		}

		foreach (string root in AdditiveAssetRoots)
		{
			if (relativePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		return false;
	}

	internal static OperationResult<List<SourceAsset>> MapToPackageAssets(List<SourceAsset> sourceAssets, SoberApkAssetIndex assetIndex, List<LinuxSkippedAsset>? skipped)
	{
		return MapToPackageAssets(sourceAssets, assetIndex, skipped, null);
	}

	internal static OperationResult<List<SourceAsset>> MapToPackageAssets(List<SourceAsset> sourceAssets, SoberApkAssetIndex assetIndex, List<LinuxSkippedAsset>? skipped, List<string>? added)
	{
		Dictionary<string, (SourceAsset Asset, string Origin, bool Exact, bool Additive)> claimed = new(StringComparer.OrdinalIgnoreCase);
		List<SourceAsset> displaced = [];
		foreach (SourceAsset asset in sourceAssets)
		{
			string target;
			bool additive = false;
			OperationResult<string> resolved = assetIndex.Resolve(asset.RelativePath);
			if (!resolved.Succeeded || resolved.Value is null)
			{
				if (!string.Equals(resolved.Failure?.Code, "SoberAssetNotInPackage", StringComparison.Ordinal))
					return OperationResult<List<SourceAsset>>.Fail(resolved.Failure!.Code, resolved.Failure.Message, resolved.Failure.State);
				if (!IsAdditiveAsset(asset.RelativePath))
				{
					skipped?.Add(new LinuxSkippedAsset(asset.RelativePath, FindUnsupportedExtension(asset.RelativePath)));
					continue;
				}

				target = assetIndex.CanonicalizeAdditivePath(asset.RelativePath);
				additive = true;
			}
			else
			{
				target = resolved.Value;
			}

			bool exact = string.Equals(target, asset.RelativePath, StringComparison.OrdinalIgnoreCase);
			if (claimed.TryGetValue(target, out (SourceAsset Asset, string Origin, bool Exact, bool Additive) existing))
			{
				if (existing.Exact || !exact)
				{
					if (!exact && !additive)
						displaced.Add(asset);
					continue;
				}
				if (!existing.Additive)
					displaced.Add(new SourceAsset(existing.Origin, existing.Asset.SourcePath));
			}

			claimed[target] = (new SourceAsset(target, asset.SourcePath), asset.RelativePath, exact, additive);
		}

		foreach (SourceAsset asset in displaced)
		{
			if (!IsAdditiveAsset(asset.RelativePath))
				continue;
			string target = assetIndex.CanonicalizeAdditivePath(asset.RelativePath);
			if (!claimed.ContainsKey(target))
				claimed[target] = (new SourceAsset(target, asset.SourcePath), asset.RelativePath, false, true);
		}

		List<SourceAsset> mapped = [];
		foreach ((SourceAsset asset, string _, bool _, bool additive) in claimed.Values)
		{
			mapped.Add(asset);
			if (additive)
				added?.Add(asset.RelativePath);
		}

		mapped.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));
		return OperationResult<List<SourceAsset>>.Success(mapped);
	}

	private static OperationResult<List<SourceAsset>> EnumerateSourceAssets(string sourceRoot, Func<string, bool> exclude, CancellationToken cancellationToken)
	{
		List<SourceAsset> assets = [];
		if (!Directory.Exists(sourceRoot))
			return OperationResult<List<SourceAsset>>.Success(assets);

		Stack<string> pending = new();
		pending.Push(sourceRoot);
		while (pending.Count > 0)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string directory = pending.Pop();
			foreach (FileSystemInfo entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (IsSymbolicLink(entry))
					return OperationResult<List<SourceAsset>>.Fail("LinuxAssetLinkRejected", "Symbolic links are not allowed in managed modifications");

				string relativePath = NormalizeRelativePath(Path.GetRelativePath(sourceRoot, entry.FullName));
				if (!IsSafeRelativePath(relativePath))
					return OperationResult<List<SourceAsset>>.Fail("LinuxAssetPathInvalid", "A modification contains an unsafe relative path");

				if (entry is DirectoryInfo)
				{
					pending.Push(entry.FullName);
					continue;
				}

				if (entry is not FileInfo file || !IsRegularFile(file))
					return OperationResult<List<SourceAsset>>.Fail("LinuxAssetTypeRejected", "Managed modifications must contain regular files only");
				if (!IsIgnoredSourceArtifact(relativePath) && !exclude(relativePath))
					assets.Add(new SourceAsset(relativePath, entry.FullName));
			}
		}

		return OperationResult<List<SourceAsset>>.Success(CollapseCaseDuplicates(assets));
	}

	private static List<SourceAsset> CollapseCaseDuplicates(List<SourceAsset> assets)
	{
		Dictionary<string, SourceAsset> newest = new(StringComparer.OrdinalIgnoreCase);
		foreach (SourceAsset asset in assets)
		{
			if (newest.TryGetValue(asset.RelativePath, out SourceAsset? existing)
				&& File.GetLastWriteTimeUtc(existing.SourcePath) >= File.GetLastWriteTimeUtc(asset.SourcePath))
				continue;
			newest.Remove(asset.RelativePath);
			newest[asset.RelativePath] = asset;
		}

		List<SourceAsset> result = [.. newest.Values];
		result.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));
		return result;
	}

	private static async Task<IReadOnlyList<LinuxModSource>> FindBaseSourcesAsync(
		Func<CancellationToken, Task<IReadOnlyList<LinuxModSource>>>? find,
		CancellationToken cancellationToken) =>
		find is null ? [] : await find(cancellationToken).ConfigureAwait(false);

	// The mods folder wins over the base sources, and the additional sources win over both
	private static OperationResult<List<SourceAsset>> MergeSources(
		IReadOnlyList<LinuxModSource>? baseSources,
		List<SourceAsset> assets,
		IReadOnlyList<LinuxModSource>? additionalSources,
		Func<string, bool> exclude)
	{
		OperationResult<List<SourceAsset>> baseResult = MergeAdditionalSources([], baseSources, exclude);
		if (!baseResult.Succeeded || baseResult.Value is null)
			return baseResult;

		HashSet<string> taken = new(assets.Select(static asset => asset.RelativePath), StringComparer.OrdinalIgnoreCase);
		List<SourceAsset> merged = [.. assets, .. baseResult.Value.Where(asset => taken.Add(asset.RelativePath))];
		return MergeAdditionalSources(merged, additionalSources, exclude);
	}

	private static OperationResult<List<SourceAsset>> MergeAdditionalSources(
		List<SourceAsset> assets,
		IReadOnlyList<LinuxModSource>? additionalSources,
		Func<string, bool> exclude)
	{
		if (additionalSources is null || additionalSources.Count == 0)
			return OperationResult<List<SourceAsset>>.Success(assets);

		Dictionary<string, SourceAsset> merged = new(StringComparer.OrdinalIgnoreCase);
		foreach (SourceAsset asset in assets)
			merged[asset.RelativePath] = asset;

		foreach (LinuxModSource source in additionalSources)
		{
			if (source is null)
				return OperationResult<List<SourceAsset>>.Fail("LinuxAssetPathInvalid", "A modification contains an unsafe relative path");

			string relativePath = NormalizeRelativePath(source.RelativePath ?? string.Empty);
			if (!IsSafeRelativePath(relativePath))
				return OperationResult<List<SourceAsset>>.Fail("LinuxAssetPathInvalid", "A modification contains an unsafe relative path");
			if (IsIgnoredSourceArtifact(relativePath) || exclude(relativePath))
				continue;

			if (string.IsNullOrWhiteSpace(source.SourcePath))
				return OperationResult<List<SourceAsset>>.Fail("LinuxAssetPathInvalid", "A modification contains an unsafe source path");
			string sourcePath = Path.GetFullPath(source.SourcePath);
			FileInfo file = new(sourcePath);
			if (!file.Exists)
				continue;
			if (IsSymbolicLink(file))
				return OperationResult<List<SourceAsset>>.Fail("LinuxAssetLinkRejected", "Symbolic links are not allowed in managed modifications");
			if (!IsRegularFile(file))
				return OperationResult<List<SourceAsset>>.Fail("LinuxAssetTypeRejected", "Managed modifications must contain regular files only");

			merged.Remove(relativePath);
			merged[relativePath] = new SourceAsset(relativePath, sourcePath);
		}

		List<SourceAsset> result = [.. merged.Values];
		result.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));
		return OperationResult<List<SourceAsset>>.Success(result);
	}

	private static async Task<OperationResult<HashSet<string>>> ReadManifestAsync(string manifestPath, CancellationToken cancellationToken)
	{
		HashSet<string> files = new(StringComparer.Ordinal);
		if (!File.Exists(manifestPath))
			return OperationResult<HashSet<string>>.Success(files);

		JsonNode? node = await ReadJsonNodeAsync(manifestPath, cancellationToken).ConfigureAwait(false);
		if (node is not JsonObject manifest || manifest["files"] is not JsonArray entries)
			return OperationResult<HashSet<string>>.Fail("LinuxAssetManifestInvalid", "The managed asset manifest must contain a files array");

		foreach (JsonNode? entry in entries)
		{
			if (entry is not JsonValue value || !value.TryGetValue(out string? relativePath) || string.IsNullOrWhiteSpace(relativePath))
				return OperationResult<HashSet<string>>.Fail("LinuxAssetManifestInvalid", "The managed asset manifest contains an invalid path");
			if (relativePath.Contains('\\'))
				return OperationResult<HashSet<string>>.Fail("LinuxAssetPathInvalid", "The managed asset manifest contains an unsafe path");
			string normalized = NormalizeRelativePath(relativePath);
			if (!IsSafeRelativePath(normalized))
				return OperationResult<HashSet<string>>.Fail("LinuxAssetPathInvalid", "The managed asset manifest contains an unsafe path");
			if (!files.Add(normalized))
				return OperationResult<HashSet<string>>.Fail("LinuxAssetManifestInvalid", "The managed asset manifest contains duplicate paths");
		}

		return OperationResult<HashSet<string>>.Success(files);
	}

	private static Task WriteManifestAsync(string manifestPath, IEnumerable<string> files, CancellationToken cancellationToken)
	{
		JsonArray entries = new(files.Order(StringComparer.Ordinal).Select(static file => (JsonNode?)JsonValue.Create(file)).ToArray());
		JsonObject manifest = new()
		{
			["files"] = entries
		};
		return WriteJsonAtomicallyAsync(manifestPath, manifest, true, cancellationToken);
	}

	private static OperationResult<JsonNode?> ConvertFlagValue(string name, JsonNode? value)
	{
		if (value is null)
			return OperationResult<JsonNode?>.Success(null);
		if (value is not JsonValue jsonValue)
			return OperationResult<JsonNode?>.Fail("SoberFlagValueInvalid", "Client settings contain a flag value that Sober cannot use");

		if (!jsonValue.TryGetValue(out string? text) || text is null)
			return OperationResult<JsonNode?>.Success(value.DeepClone());

		if (IsBooleanFlag(name) && bool.TryParse(text, out bool booleanValue))
			return OperationResult<JsonNode?>.Success(JsonValue.Create(booleanValue));
		if (IsIntegerFlag(name) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integerValue))
			return OperationResult<JsonNode?>.Success(JsonValue.Create(integerValue));
		return OperationResult<JsonNode?>.Success(JsonValue.Create(text));
	}

	private static bool IsBooleanFlag(string name)
	{
		return name.StartsWith("FFlag", StringComparison.Ordinal)
			|| name.StartsWith("DFFlag", StringComparison.Ordinal)
			|| name.StartsWith("SFFlag", StringComparison.Ordinal);
	}

	private static bool IsIntegerFlag(string name)
	{
		return name.StartsWith("FInt", StringComparison.Ordinal)
			|| name.StartsWith("DFInt", StringComparison.Ordinal)
			|| name.StartsWith("SFInt", StringComparison.Ordinal);
	}

	private static string ExtractLeadingComments(string content)
	{
		StringBuilder header = new();
		foreach (string line in content.Split('\n'))
		{
			string trimmed = line.TrimEnd('\r');
			if (!trimmed.TrimStart().StartsWith("//", StringComparison.Ordinal))
				break;
			header.Append(trimmed).Append('\n');
		}

		return header.ToString();
	}

	private static JsonObject? TryParseConfiguration(string content)
	{
		try
		{
			return ParseOptionalJson(Encoding.UTF8.GetBytes(content), new JsonObject()) as JsonObject;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static JsonNode? ParseOptionalJson(ReadOnlySpan<byte> content, JsonObject emptyObject)
	{
		if (content.StartsWith(Encoding.UTF8.Preamble))
			content = content[Encoding.UTF8.Preamble.Length..];

		Utf8JsonReader reader = new(content, new JsonReaderOptions
		{
			AllowMultipleValues = true,
			AllowTrailingCommas = DocumentOptions.AllowTrailingCommas,
			CommentHandling = DocumentOptions.CommentHandling
		});
		return reader.Read() ? JsonNode.Parse(content, nodeOptions: null, DocumentOptions) : emptyObject;
	}

	private static async Task<JsonNode?> ReadJsonNodeAsync(string path, CancellationToken cancellationToken)
	{
		await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		return await JsonNode.ParseAsync(stream, nodeOptions: null, DocumentOptions, cancellationToken).ConfigureAwait(false);
	}

	private static async Task WriteJsonAtomicallyAsync(string path, JsonNode node, bool privateFile, CancellationToken cancellationToken)
	{
		string? directory = Path.GetDirectoryName(path);
		if (string.IsNullOrWhiteSpace(directory))
			throw new IOException("The JSON destination directory is invalid");
		Directory.CreateDirectory(directory);
		UnixFileMode? existingMode = !OperatingSystem.IsWindows() && File.Exists(path) ? File.GetUnixFileMode(path) : null;
		string temporary = Path.Combine(directory, ".voidstrap." + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
			{
				await JsonSerializer.SerializeAsync(stream, node, JsonOptions, cancellationToken).ConfigureAwait(false);
				await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
				stream.Flush(true);
			}
			if (!OperatingSystem.IsWindows())
				File.SetUnixFileMode(temporary, existingMode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite));
			File.Move(temporary, path, true);
		}
		finally
		{
			if (File.Exists(temporary))
				File.Delete(temporary);
		}
	}

	private static async Task WriteTextAtomicallyAsync(string path, string content, bool privateFile, CancellationToken cancellationToken)
	{
		string? directory = Path.GetDirectoryName(path);
		if (string.IsNullOrWhiteSpace(directory))
			throw new IOException("The text destination directory is invalid");
		Directory.CreateDirectory(directory);
		UnixFileMode? existingMode = !OperatingSystem.IsWindows() && File.Exists(path) ? File.GetUnixFileMode(path) : null;
		string temporary = Path.Combine(directory, ".voidstrap." + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
			await using (StreamWriter writer = new(stream, new UTF8Encoding(false), 65536, true))
			{
				await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
				await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
				await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
				stream.Flush(true);
			}
			if (!OperatingSystem.IsWindows())
				File.SetUnixFileMode(temporary, existingMode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite));
			File.Move(temporary, path, true);
		}
		finally
		{
			if (File.Exists(temporary))
				File.Delete(temporary);
		}
	}

	private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
	{
		await using FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		await using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		await input.CopyToAsync(output, 65536, cancellationToken).ConfigureAwait(false);
		await output.FlushAsync(cancellationToken).ConfigureAwait(false);
		output.Flush(true);
	}

	private static OperationResult ValidateSourceRootSafety(string sourceRoot)
	{
		if (!Directory.Exists(sourceRoot))
			return OperationResult.Success();
		return IsSymbolicLink(new DirectoryInfo(sourceRoot))
			? OperationResult.Fail("LinuxAssetLinkRejected", "The modifications directory cannot be a symbolic link")
			: OperationResult.Success();
	}

	private static OperationResult ValidateExistingFileSafety(string root, string file)
	{
		OperationResult<string> contained = ResolveContainedPath(root, NormalizeRelativePath(Path.GetRelativePath(root, file)));
		if (!contained.Succeeded)
			return OperationResult.Fail(contained.Failure!.Code, contained.Failure.Message, contained.Failure.State);
		OperationResult parentSafety = ValidateExistingAncestors(root, Path.GetDirectoryName(file));
		if (!parentSafety.Succeeded)
			return parentSafety;
		FileInfo source = new(file);
		if (IsSymbolicLink(source))
			return OperationResult.Fail("LinuxAssetLinkRejected", "Symbolic links are not allowed in managed modifications");
		return IsRegularFile(source)
			? OperationResult.Success()
			: OperationResult.Fail("LinuxAssetTypeRejected", "Managed modifications must contain regular files only");
	}

	private static bool IsRegularFile(FileInfo file)
	{
		if (!HostSystem.UsesLinuxHost)
			return (file.Attributes & FileAttributes.Device) == 0;
		return Voidstrap.Core.UnixSystem.TryGetFileStatus(file.FullName, false, out uint mode, out _) && Voidstrap.Core.UnixSystem.IsRegularFile(mode);
	}

	private static OperationResult EnsureDirectorySafety(string directory)
	{
		string fullPath = Path.GetFullPath(directory);
		if (Directory.Exists(fullPath) && IsSymbolicLink(new DirectoryInfo(fullPath)))
			return OperationResult.Fail("LinuxAssetLinkRejected", "A managed runtime directory cannot be a symbolic link");
		Directory.CreateDirectory(fullPath);
		return IsSymbolicLink(new DirectoryInfo(fullPath))
			? OperationResult.Fail("LinuxAssetLinkRejected", "A managed runtime directory cannot be a symbolic link")
			: OperationResult.Success();
	}

	private static OperationResult EnsureContainedDirectorySafety(string root, string directory)
	{
		string relative = NormalizeRelativePath(Path.GetRelativePath(root, directory));
		if (relative != ".")
		{
			OperationResult<string> contained = ResolveContainedPath(root, relative);
			if (!contained.Succeeded)
				return OperationResult.Fail(contained.Failure!.Code, contained.Failure.Message, contained.Failure.State);
		}
		OperationResult existingSafety = ValidateExistingAncestors(root, directory);
		if (!existingSafety.Succeeded)
			return existingSafety;
		Directory.CreateDirectory(directory);
		return ValidateExistingAncestors(root, directory);
	}

	private static OperationResult ValidateDestinationFileSafety(string root, string file)
	{
		string relative = NormalizeRelativePath(Path.GetRelativePath(root, file));
		OperationResult<string> contained = ResolveContainedPath(root, relative);
		if (!contained.Succeeded)
			return OperationResult.Fail(contained.Failure!.Code, contained.Failure.Message, contained.Failure.State);
		OperationResult ancestors = ValidateExistingAncestors(root, Path.GetDirectoryName(file));
		if (!ancestors.Succeeded)
			return ancestors;
		if (IsSymbolicLink(new FileInfo(file)))
			return OperationResult.Fail("LinuxAssetLinkRejected", "A managed runtime file cannot be a symbolic link");
		return OperationResult.Success();
	}

	private static OperationResult ValidateExistingAncestors(string root, string? directory)
	{
		if (string.IsNullOrWhiteSpace(directory))
			return OperationResult.Fail("LinuxAssetPathInvalid", "A managed runtime path is invalid");
		string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
		string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
		if (!string.Equals(current, rootFull, PathComparison) && !IsContainedPath(rootFull, current))
			return OperationResult.Fail("LinuxAssetPathInvalid", "A managed runtime path escapes its root directory");

		while (true)
		{
			if (Directory.Exists(current) && IsSymbolicLink(new DirectoryInfo(current)))
				return OperationResult.Fail("LinuxAssetLinkRejected", "A managed runtime path contains a symbolic link");
			if (string.Equals(current, rootFull, PathComparison))
				break;
			string? parent = Path.GetDirectoryName(current);
			if (string.IsNullOrWhiteSpace(parent))
				return OperationResult.Fail("LinuxAssetPathInvalid", "A managed runtime path escapes its root directory");
			current = Path.TrimEndingDirectorySeparator(parent);
		}
		return OperationResult.Success();
	}

	private static OperationResult<string> ResolveContainedPath(string root, string relativePath)
	{
		string normalized = NormalizeRelativePath(relativePath);
		if (!IsSafeRelativePath(normalized))
			return OperationResult<string>.Fail("LinuxAssetPathInvalid", "A managed asset path is unsafe");
		string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
		string candidate = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
		if (!IsContainedPath(rootFull, candidate))
			return OperationResult<string>.Fail("LinuxAssetPathInvalid", "A managed asset path escapes its root directory");
		return OperationResult<string>.Success(candidate);
	}

	private static bool IsContainedPath(string root, string candidate)
	{
		string rootPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
		string candidateFull = Path.GetFullPath(candidate);
		return candidateFull.StartsWith(rootPrefix, PathComparison);
	}

	private static string NormalizeRelativePath(string path)
	{
		return OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
	}

	private static bool IsSafeRelativePath(string relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains(':', StringComparison.Ordinal) || relativePath.Contains('\\'))
			return false;
		string[] segments = relativePath.Split('/', StringSplitOptions.None);
		return segments.All(static segment => segment.Length > 0 && segment != "." && segment != "..");
	}

	private static bool IsSymbolicLink(FileSystemInfo entry)
	{
		entry.Refresh();
		return entry.LinkTarget is not null || (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0);
	}

	private static void RemoveEmptyParents(string root, string? directory)
	{
		string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
		while (!string.IsNullOrWhiteSpace(directory))
		{
			string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
			if (string.Equals(current, rootFull, PathComparison) || !IsContainedPath(rootFull, current))
				return;
			if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any())
				return;
			Directory.Delete(current);
			directory = Path.GetDirectoryName(current);
		}
	}

	private sealed record SoberOwnershipManifest(HashSet<string> Flags, HashSet<string> Settings);

	internal sealed record SourceAsset(string RelativePath, string SourcePath);

	private sealed record StagedAsset(string StagedPath, string DestinationPath);

    [GeneratedRegex("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex FlagNameExpression { get; }
}
