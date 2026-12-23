using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Voidstrap.Enums;
using Voidstrap.Platform;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

internal static class MocktailConfiguration
{
	private const long MaximumConfigurationBytes = 1_048_576;
	private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
	private static readonly object PendingSaveGate = new();
	private static CancellationTokenSource? _pendingSaveDelay;
	private static string? _pendingSavePath;
	private static string? _pendingSaveContents;

	internal sealed record ConfigLocation(string Root, string Provider)
	{
		public string YamlPath => Path.Combine(Root, "config.yaml");
		public string FlagsPath => Path.Combine(Root, "fflags.json");
	}

	public static void QueueSave(string path, string contents)
	{
		if (string.IsNullOrWhiteSpace(path))
			return;
		CancellationTokenSource source;
		CancellationToken token;
		lock (PendingSaveGate)
		{
			_pendingSaveDelay?.Cancel();
			_pendingSavePath = path;
			_pendingSaveContents = contents;
			source = _pendingSaveDelay = new CancellationTokenSource();
			token = source.Token;
		}
		_ = SaveAfterDelayAsync(path, contents, source, token);
	}

	public static async Task FlushPendingSaveAsync(CancellationToken cancellationToken = default)
	{
		string? path;
		string? contents;
		lock (PendingSaveGate)
		{
			_pendingSaveDelay?.Cancel();
			_pendingSaveDelay = null;
			path = _pendingSavePath;
			contents = _pendingSaveContents;
			_pendingSavePath = null;
			_pendingSaveContents = null;
		}
		if (!string.IsNullOrWhiteSpace(path) && contents is not null)
			await SaveConfigurationAsync(path, contents, cancellationToken).ConfigureAwait(false);
	}

	private static async Task SaveAfterDelayAsync(string path, string contents, CancellationTokenSource source, CancellationToken token)
	{
		try
		{
			await Task.Delay(350, token).ConfigureAwait(false);
			bool shouldWrite;
			lock (PendingSaveGate)
			{
				shouldWrite = ReferenceEquals(_pendingSaveDelay, source);
				if (shouldWrite)
				{
					_pendingSaveDelay = null;
					_pendingSavePath = null;
					_pendingSaveContents = null;
				}
			}
			if (shouldWrite)
				await SaveConfigurationAsync(path, contents, token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			App.Logger?.WriteException("MocktailConfiguration::Save", ex);
		}
		finally
		{
			source.Dispose();
		}
	}

	public static async Task<ConfigLocation> ResolveAsync(CancellationToken cancellationToken = default)
	{
		if (Platform.RuntimeHost is not LinuxPlatformHost host)
			throw new PlatformNotSupportedException("Mocktail settings are available on Linux hosts only.");

		host.MocktailRuntime.SetExecutablePath(App.Settings.Prop.MocktailExecutablePath);
		RuntimeInstallation installation = await host.MocktailRuntime.FindInstallationAsync(cancellationToken).ConfigureAwait(false);
		bool flatpak = string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal);
		return new ConfigLocation(LinuxMocktailRuntimeProvider.MocktailConfigRoot(flatpak), installation.Provider);
	}

	public static string ReadExampleConfiguration()
	{
		Uri uri = new("pack://application:,,,/Resources/MocktailConfig.example.yaml", UriKind.Absolute);
		Stream? stream;
		try
		{
			stream = System.Windows.Application.GetResourceStream(uri)?.Stream;
		}
		catch (IOException)
		{
			stream = null;
		}
		stream ??= typeof(MocktailConfiguration).Assembly.GetManifestResourceNames()
			.FirstOrDefault(name => name.EndsWith("MocktailConfig.example.yaml", StringComparison.OrdinalIgnoreCase)) is string manifestName
			? typeof(MocktailConfiguration).Assembly.GetManifestResourceStream(manifestName)
			: null;
		if (stream is null)
		{
			App.Logger.WriteLine("MocktailConfiguration", "The example Mocktail configuration is missing from this build");
			return string.Empty;
		}
		using (stream)
		using (StreamReader reader = new(stream, Encoding.UTF8, true))
			return reader.ReadToEnd();
	}

	public static async Task SaveConfigurationAsync(string path, string contents, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		if (Encoding.UTF8.GetByteCount(contents) > MaximumConfigurationBytes || contents.Contains('\0'))
			throw new InvalidDataException("The Mocktail configuration is too large or contains invalid data.");
		await WritePrivateFileAsync(path, Encoding.UTF8.GetBytes(contents), cancellationToken).ConfigureAwait(false);
	}

	private static readonly HashSet<string> MocktailPerformancePolicyKeys = new(StringComparer.Ordinal)
	{
		"FIntTaskSchedulerThreadMin",
		"FIntTaskSchedulerAsyncTasksMinimumThreadCount",
		"FIntTaskSchedulerAutoThreadLimit",
		"DFIntSimMidPhaseContactPipelineBatchSize",
		"FIntSmoothClusterTaskQueueMaxParallelTasks",
		"FIntOcclusionWorkerThreadCount",
		"FFlagMovePrerenderV2",
		"FFlagGcInParallelWithRenderPrepare3",
		"FIntRenderTextureMipBias",
		"FFlagSimRuntimeContentTranscodeBlockingCall",
		"FFlagRenderEnableLowEndLOD",
		"FIntTerrainArraySliceSize",
		"FFlagRenderFixParticlesCulling",
		"FFlagLuauIncrementalGC",
		"FIntLuauGcStepMultiplier",
		"FIntLuauGcGoalRatio",
		"FIntAssetProviderThreads",
		"FFlagUITextureCompressionDesktop",
		"FFlagTCTextureCompressionDesktop",
		"FFlagUITextureUncompressed",
		"FFlagMeshCompression",
		"FFlagPhysicsMeshCompression",
		"FFlagSupportMeshLOD",
		"FFlagMeshLOD",
		"FFlagMeshLodApplyGeomMeshOptimizer",
		"FFlagAdaptiveMeshCacheSizeForAndroid",
		"FIntDefaultMeshCacheSizeMB",
		"FIntRenderMeshOrphanBudgetMB",
		"FIntTerrainGpuMeshMemoryTargetMib",
		"FIntAvatarMeshMemoryMax",
		"FIntSmoothTerrainPhysicsCacheSize",
		"FIntRenderTextureTotalBudgetMB",
		"FIntRenderTextureOrphanBudgetMB",
		"FFlagDebugTerrainVTCompressedTextures",
		"FFlagStreamingObserverMemoryOptimization",
		"FIntNetworkStreamingGCMaxMicroSecondLimit",
		"FFlagfeatureFastClusterCacheEnabled",
		"FFlagEnableMultiVETextureManagerSharing",
		"FFlagVulkanCompressedTextureAliasing",
		"FFlagCSGPublishDedupSolidMesh",
		"FFlagDeduplicateLodRemovalRegions",
		"FFlagCurlUsePools",
		"FIntRenderTextureCompositorBudget",
		"FIntTextureCompositorActiveJobs",
		"FIntTextureCompositorLowResFactor",
		"FIntTextureCompositorMeshCache",
		"FFlagContentProviderMmapAssets",
		"FIntAssetProviderAssetCacheReadThreadCount",
		"FIntAssetProviderAssetCacheWriteThreadCount",
		"FIntInitialAudioAssetCacheSize",
		"FIntAvatarTextureMemoryMax",
		"FFlagEnableSLIMAvatars",
		"FFlagEnableSlimAvatarsDefaultEnabled",
		"FFlagLayeredClothingCacheOptimizations",
		"FFlagLuauStartupGcSuppression",
		"FIntLuauGcStepMul",
		"FIntLuauGcGoalCore",
		"FIntLuauGcStartupWorkingSetMb",
		"FIntLuaGcMaxKb",
		"FIntTaskSchedulerMaxTempArenaSizeBytes",
		"FFlagLocalStorageArenaOptimization",
		"FIntProjectedMaxBytesUsedForSoundsMB",
		"FIntAudioMetadataCacheSizeKB",
		"FIntDefaultAudioDecodeBufferSizeMs",
		"FIntMaxAudibleSoundChannels"
	};

	internal static bool IsFpsUncapActive() =>
		(App.Settings.Prop.FpsUnlockerEnabled ?? App.GlobalSettings.GetInt("FramerateCap", 0) > 240)
		&& Voidstrap.Integrations.FrameGeneration.FrameGenSettings.ModeIndex == 0;

	public static async Task ApplyUncapFpsPreferenceAsync(bool enabled, CancellationToken cancellationToken = default)
	{
		if (!Platform.UsesLinuxHost || !LinuxRuntimeChoice.PlayerUsesMocktail)
			return;
		try
		{
			await FlushPendingSaveAsync(cancellationToken).ConfigureAwait(false);
			ConfigLocation location = await ResolveAsync(cancellationToken).ConfigureAwait(false);
			string text = File.Exists(location.YamlPath)
				? await File.ReadAllTextAsync(location.YamlPath, cancellationToken).ConfigureAwait(false)
				: ReadExampleConfiguration();
			MocktailYaml yaml = new(text);
			bool changed = !File.Exists(location.YamlPath);

			if (enabled)
			{
				changed |= SetYamlIfDifferent(yaml, "graphics.frame_rate_limit", "-1");
				changed |= SetYamlIfDifferent(yaml, "graphics.vsync", "off");
				changed |= SetYamlDefault(yaml, "graphics.present_mode", "auto");
			}
			else if (string.Equals(yaml.Get("graphics.frame_rate_limit"), "unlimited", StringComparison.OrdinalIgnoreCase))
			{
				changed |= SetYamlIfDifferent(yaml, "graphics.frame_rate_limit", "-1");
			}

			if (changed)
				await SaveConfigurationAsync(location.YamlPath, yaml.ToString(), cancellationToken).ConfigureAwait(false);

			if (enabled)
				await SyncFastFlagsAsync(cancellationToken, yaml).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			App.Logger?.WriteLine("MocktailConfiguration", "Could not update Mocktail frame rate settings: " + ex.Message);
		}
	}

	public static async Task PrepareLaunchAsync(bool flatpak, CancellationToken cancellationToken = default)
	{
		await FlushPendingSaveAsync(cancellationToken).ConfigureAwait(false);
		ConfigLocation location = await ResolveAsync(cancellationToken).ConfigureAwait(false);

		string text = File.Exists(location.YamlPath)
			? await File.ReadAllTextAsync(location.YamlPath, cancellationToken).ConfigureAwait(false)
			: ReadExampleConfiguration();
		MocktailYaml yaml = new(text);
		bool changed = !File.Exists(location.YamlPath);

		if (!string.Equals(yaml.Get("integrations.discord_rpc.enabled"), "false", StringComparison.OrdinalIgnoreCase))
		{
			yaml.Set("integrations.discord_rpc.enabled", "false");
			changed = true;
			App.Logger?.WriteLine("MocktailConfiguration", "Disabled Mocktail Discord rich presence");
		}

		if (VirtualMachineProfile.ShouldForceSafeGraphics)
		{
			if (!string.Equals(yaml.Get("graphics.backend"), "opengl", StringComparison.OrdinalIgnoreCase))
			{
				yaml.Set("graphics.backend", "opengl");
				changed = true;
			}
		}
		else if (SoberConfigurationMapper.RequiresNativeHomepageShader(App.Settings.Prop))
		{
			if (!string.Equals(yaml.Get("graphics.backend"), "direct-vulkan", StringComparison.OrdinalIgnoreCase))
			{
				yaml.Set("graphics.backend", "direct-vulkan");
				changed = true;
			}
		}

		Dictionary<string, string> perfEnv = MocktailPerformanceEngine.IsEnabled(App.Settings.Prop)
			? MocktailPerformanceEngine.BuildLaunchEnvironment(flatpak)
			: new Dictionary<string, string>(StringComparer.Ordinal);

		if (MocktailPerformanceEngine.IsEnabled(App.Settings.Prop))
		{
			changed |= SetYamlDefault(yaml, "performance.multithreaded_rendering", "false");
			changed |= SetYamlIfDifferent(yaml, "performance.physics_worker_mode", "auto");
			changed |= SetYamlDefault(yaml, "performance.memory_limit_mb", "0");
			if (App.Settings.Prop.MocktailHighPerformancePowerBoost)
				changed |= SetYamlIfDifferent(yaml, "performance.gamemode", "on");
			if (App.Settings.Prop.MocktailHighPerformanceLowLatency)
			{
				changed |= SetYamlIfDifferent(yaml, "graphics.vsync", "off");
				changed |= SetYamlDefault(yaml, "graphics.present_mode", "auto");
				if (MocktailPerformanceEngine.Hardware.HasNvidia)
					perfEnv["__GL_SYNC_TO_VBLANK"] = "0";
			}
			App.Logger?.WriteLine(
				"MocktailConfiguration",
				"Mocktail High Performance Engine enabled with zero quality loss (" + perfEnv.Count + " driver environment variables)"
			);
		}

		bool fpsUncapped = IsFpsUncapActive();
		if (fpsUncapped)
		{
			Bootstrapper.ReapplyFpsUnlocker();
			if (!string.Equals(yaml.Get("graphics.frame_rate_limit"), "unlimited", StringComparison.OrdinalIgnoreCase))
				changed |= SetYamlIfDifferent(yaml, "graphics.frame_rate_limit", "-1");
			changed |= SetYamlIfDifferent(yaml, "graphics.vsync", "off");
			changed |= SetYamlDefault(yaml, "graphics.present_mode", "auto");
			perfEnv["MOCKTAIL_FRAME_RATE_LIMIT"] = "-1";
			perfEnv["MOCKTAIL_VSYNC"] = "off";
			perfEnv["MOCKTAIL_PRESENT_MODE"] = "auto";
			if (MocktailPerformanceEngine.Hardware.HasNvidia)
				perfEnv["__GL_SYNC_TO_VBLANK"] = "0";
			App.Logger?.WriteLine(
				"MocktailConfiguration",
				"Applied Mocktail uncapped frame rate configuration (FramerateCap 9999, vsync off, unthrottled presentation)"
			);
		}

		LinuxMocktailRuntimeProvider.PerformanceEnvironment = perfEnv;

		if (changed)
			await SaveConfigurationAsync(location.YamlPath, yaml.ToString(), cancellationToken).ConfigureAwait(false);

		try
		{
			await SyncFastFlagsAsync(cancellationToken, yaml).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			App.Logger?.WriteLine("MocktailConfiguration", "Mocktail FastFlags could not be synchronized: " + ex.Message);
		}
	}

	private static bool SetYamlDefault(MocktailYaml yaml, string path, string value) =>
		yaml.Get(path) is not null && SetYamlIfDifferent(yaml, path, value);

	private static bool SetYamlIfDifferent(MocktailYaml yaml, string path, string value)
	{
		if (string.Equals(yaml.Get(path), value, StringComparison.OrdinalIgnoreCase))
			return false;
		yaml.Set(path, value);
		return true;
	}

	public static async Task DisableDiscordRpcAsync(CancellationToken cancellationToken = default)
	{
		ConfigLocation location = await ResolveAsync(cancellationToken).ConfigureAwait(false);
		if (!File.Exists(location.YamlPath))
			return;

		string text = await File.ReadAllTextAsync(location.YamlPath, cancellationToken).ConfigureAwait(false);
		MocktailYaml yaml = new(text);
		if (string.Equals(yaml.Get("integrations.discord_rpc.enabled"), "false", StringComparison.OrdinalIgnoreCase))
			return;

		yaml.Set("integrations.discord_rpc.enabled", "false");
		await SaveConfigurationAsync(location.YamlPath, yaml.ToString(), cancellationToken).ConfigureAwait(false);
		App.Logger?.WriteLine("MocktailConfiguration", "Disabled Mocktail Discord rich presence");
	}

	public static async Task SyncFastFlagsAsync(CancellationToken cancellationToken = default, MocktailYaml? currentYaml = null)
	{
		ConfigLocation location = await ResolveAsync(cancellationToken).ConfigureAwait(false);
		MocktailYaml? yaml = currentYaml;
		if (yaml is null && File.Exists(location.YamlPath))
		{
			try
			{
				yaml = new MocktailYaml(await File.ReadAllTextAsync(location.YamlPath, cancellationToken).ConfigureAwait(false));
			}
			catch (Exception)
			{
			}
		}

		Dictionary<string, string> activeFlags = new(StringComparer.Ordinal);
		if (MocktailPerformanceEngine.IsEnabled(App.Settings.Prop))
		{
			foreach ((string key, string value) in MocktailPerformanceEngine.BuildZeroQualityLossFastFlags())
				activeFlags[key] = value;
		}

		bool applyUserFlags = App.Settings.Prop.UseFastFlagManager
			&& App.Settings.Prop.FastFlagApplyTarget is ModApplyTarget.Both or ModApplyTarget.Player;
		if (applyUserFlags)
		{
			foreach (KeyValuePair<string, object> pair in App.FastFlags.Prop)
			{
				if (!LinuxRuntimeConfiguration.IsSafeFastFlagName(pair.Key) || LinuxRuntimeConfiguration.IsRendererSelectionFlag(pair.Key))
					continue;
				string? normalized = NormalizeFastFlagValue(pair.Value);
				if (normalized is null)
					continue;
				activeFlags[pair.Key] = normalized;
			}
		}

		bool fpsUncapped = IsFpsUncapActive();
		StripConflictingPolicyFlags(activeFlags, yaml, fpsUncapped);

		string managedPath = Path.Combine(location.Root, "voidstrap-fastflags.json");
		HashSet<string> previouslyManaged = ReadManagedKeys(managedPath);
		(JsonObject merged, bool repaired) = await ReadFlagsFileAsync(location.FlagsPath, cancellationToken).ConfigureAwait(false);
		if (activeFlags.Count == 0 && previouslyManaged.Count == 0 && !fpsUncapped && !repaired)
			return;

		foreach (string key in previouslyManaged)
			if (!activeFlags.ContainsKey(key))
				merged.Remove(key);
		foreach ((string key, string value) in activeFlags)
			merged[key] = JsonValue.Create(value);
		if (fpsUncapped)
			merged.Remove("DFIntTaskSchedulerTargetFps");

		Directory.CreateDirectory(location.Root);
		await WritePrivateFileAsync(location.FlagsPath, Encoding.UTF8.GetBytes(merged.ToJsonString(JsonOptions)), cancellationToken).ConfigureAwait(false);
		byte[] state = JsonSerializer.SerializeToUtf8Bytes(activeFlags.Keys.Order(StringComparer.Ordinal), JsonOptions);
		await WritePrivateFileAsync(managedPath, state, cancellationToken).ConfigureAwait(false);
		App.Logger?.WriteLine("MocktailConfiguration", $"Synchronized {activeFlags.Count} Voidstrap FastFlags to Mocktail");
	}

	private static async Task<(JsonObject Flags, bool Repaired)> ReadFlagsFileAsync(string path, CancellationToken cancellationToken)
	{
		const string LOG_IDENT = "MocktailConfiguration::ReadFlagsFile";

		if (!File.Exists(path))
			return (new JsonObject(), false);
		if (new FileInfo(path).Length > MaximumConfigurationBytes)
			throw new InvalidDataException("Mocktail's fflags.json exceeds the safe size limit.");

		string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
		foreach (bool allowTrailingCommas in new[] { false, true })
		{
			JsonDocumentOptions options = new() { AllowTrailingCommas = allowTrailingCommas, CommentHandling = JsonCommentHandling.Skip };
			try
			{
				if (JsonNode.Parse(text, documentOptions: options) is JsonObject flags)
					return (flags, allowTrailingCommas);
			}
			catch (JsonException)
			{
			}
		}

		File.Copy(path, path + ".invalid", true);
		App.Logger?.WriteLine(LOG_IDENT, "Mocktail's fflags.json was not valid JSON, kept a copy as fflags.json.invalid and started a new file");
		return (new JsonObject(), true);
	}

	private static void StripConflictingPolicyFlags(Dictionary<string, string> flags, MocktailYaml? yaml, bool fpsUncapped)
	{
		if (flags.TryGetValue("FFlagGameBasicSettingsFramerateCap5", out string? capFlag)
			&& !string.Equals(capFlag, "True", StringComparison.Ordinal))
			flags.Remove("FFlagGameBasicSettingsFramerateCap5");

		string frameRateLimit = (yaml?.Get("graphics.frame_rate_limit") ?? "-1").Trim();
		bool managesTargetFps = fpsUncapped
			|| string.Equals(frameRateLimit, "unlimited", StringComparison.OrdinalIgnoreCase)
			|| (int.TryParse(frameRateLimit, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int fps) && fps > 0);
		if (managesTargetFps)
			flags.Remove("DFIntTaskSchedulerTargetFps");

		string physicsMode = (yaml?.Get("performance.physics_worker_mode") ?? "throughput").Trim().ToLowerInvariant();
		if (physicsMode == "latency")
		{
			flags.Remove("DFIntSimMidPhaseContactPipelineBatchSize");
		}
		else
		{
			int stripped = 0;
			foreach (string key in MocktailPerformancePolicyKeys)
			{
				if (flags.Remove(key))
					stripped++;
			}
			if (stripped > 0)
			{
				App.Logger?.WriteLine(
					"MocktailConfiguration",
					"Skipped " + stripped + " FastFlag(s) managed by Mocktail built in performance policy to prevent launch conflicts"
				);
			}
		}
	}

	private static string? NormalizeFastFlagValue(object? value)
	{
		if (value is null)
			return null;
		if (value is JsonElement element)
		{
			return element.ValueKind switch
			{
				JsonValueKind.True => "True",
				JsonValueKind.False => "False",
				JsonValueKind.String => element.GetString(),
				JsonValueKind.Number when element.TryGetInt64(out long number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
				_ => null
			};
		}
		return value switch
		{
			bool b => b ? "True" : "False",
			string s => s,
			sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
			_ => null
		};
	}

	private static HashSet<string> ReadManagedKeys(string path)
	{
		if (!File.Exists(path))
			return new HashSet<string>(StringComparer.Ordinal);
		try
		{
			using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
			return document.RootElement.ValueKind == JsonValueKind.Array
				? document.RootElement.EnumerateArray()
					.Where(value => value.ValueKind == JsonValueKind.String)
					.Select(value => value.GetString()!)
					.ToHashSet(StringComparer.Ordinal)
				: new HashSet<string>(StringComparer.Ordinal);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			App.Logger?.WriteLine("MocktailConfiguration", "The managed FastFlag index could not be read: " + ex.Message);
			return new HashSet<string>(StringComparer.Ordinal);
		}
	}

	private static async Task WritePrivateFileAsync(string path, byte[] contents, CancellationToken cancellationToken)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
			{
				await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
				await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
				stream.Flush(true);
			}
			if (!OperatingSystem.IsWindows())
				File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			File.Move(temporary, path, true);
		}
		finally
		{
			try { File.Delete(temporary); }
			catch (IOException) { }
		}
	}
}
