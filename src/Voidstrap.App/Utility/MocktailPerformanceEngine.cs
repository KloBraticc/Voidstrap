using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Voidstrap.Core;
using Voidstrap.Models.Persistable;
using Voidstrap.Platform;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

internal static class MocktailPerformanceEngine
{
    private const string LogIdent = "MocktailPerformanceEngine";

    private static readonly object PowerGate = new();
    private static bool _powerBoostActive;
    private static string? _savedPowerProfile;

    internal sealed record HardwareProfile(
        int PhysicalCores,
        int LogicalCores,
        long MemoryMiB,
        bool HasNvidia,
        bool HasAmd,
        bool HasIntel,
        string GpuSummary,
        bool HasPowerProfilesCtl,
        bool HasGameMode
    );

    private static readonly Lazy<HardwareProfile> CachedHardware = new(DetectHardwareCore, LazyThreadSafetyMode.ExecutionAndPublication);

    public static HardwareProfile Hardware => CachedHardware.Value;

    public static bool IsEnabled(AppSettings? settings) =>
        Platform.UsesLinuxHost && settings?.MocktailHighPerformanceEngine == true;

    public static bool IsPowerBoostActiveForMocktail(AppSettings? settings) =>
        IsEnabled(settings)
        && settings!.MocktailHighPerformancePowerBoost
        && LinuxRuntimeChoice.PlayerUsesMocktail;

    public static string BuildHardwareSummary()
    {
        HardwareProfile hw = Hardware;
        (int meshMb, int textureMb, _, _) = SelectMemoryTier(hw.MemoryMiB);
        double ramGiB = Math.Round(hw.MemoryMiB / 1024.0, 1);
        List<string> parts =
        [
            hw.PhysicalCores.ToString(CultureInfo.InvariantCulture) + " cores (" + hw.LogicalCores.ToString(CultureInfo.InvariantCulture) + " threads)",
            ramGiB > 0 ? ramGiB.ToString("0.#", CultureInfo.InvariantCulture) + " GiB RAM" : "Host RAM detected",
            !string.IsNullOrWhiteSpace(hw.GpuSummary) ? hw.GpuSummary : "Linux GPU",
            meshMb.ToString(CultureInfo.InvariantCulture) + " MB mesh cache",
            textureMb.ToString(CultureInfo.InvariantCulture) + " MB texture pool",
        ];
        if (hw.HasPowerProfilesCtl)
            parts.Add("power profile control ready");
        if (hw.HasGameMode)
            parts.Add("GameMode ready");
        return string.Join(", ", parts);
    }

    public static Dictionary<string, string> BuildZeroQualityLossFastFlags()
    {
        HardwareProfile hw = Hardware;
        int workers = Math.Clamp(hw.PhysicalCores, 2, 16);
        int logical = Math.Clamp(hw.LogicalCores, workers, 32);
        int asyncMin = Math.Clamp(workers, 2, 8);
        int occlusionWorkers = Math.Clamp(workers / 2, 2, 8);
        int assetThreads = Math.Clamp(workers / 2, 4, 8);
        int cacheReadThreads = Math.Clamp(workers / 4, 2, 4);
        int compositorJobs = Math.Clamp(workers / 2, 2, 4);

        (int meshMb, int textureMb, long videoMemoryBytes, int luaGcMaxKb) = SelectMemoryTier(hw.MemoryMiB);
        bool highRam = hw.MemoryMiB >= 16384;
        bool midRam = hw.MemoryMiB >= 8192;

        int meshOrphanMb = highRam ? 64 : midRam ? 32 : 16;
        int textureOrphanMb = highRam ? 128 : midRam ? 64 : 32;
        int terrainGpuMb = highRam ? 256 : midRam ? 128 : 64;
        long avatarMemBytes = highRam ? 268435456L : midRam ? 134217728L : 67108864L;
        int compositorBudgetMb = highRam ? 256 : midRam ? 128 : 64;
        int compositorMeshMb = highRam ? 128 : midRam ? 64 : 32;
        long tempArenaBytes = highRam ? 67108864L : 33554432L;
        int terrainPhysicsCache = highRam ? 128 : midRam ? 64 : 48;
        int luauStartupMb = highRam ? 256 : midRam ? 128 : 96;
        int soundCacheMb = highRam ? 128 : midRam ? 64 : 48;

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FIntRenderTextureMipBias"] = "0",
            ["FFlagRenderEnableLowEndLOD"] = "False",
            ["FIntTextureCompositorLowResFactor"] = "1",
            ["FIntTaskSchedulerThreadMin"] = workers.ToString(CultureInfo.InvariantCulture),
            ["FIntTaskSchedulerAsyncTasksMinimumThreadCount"] = asyncMin.ToString(CultureInfo.InvariantCulture),
            ["FIntTaskSchedulerAutoThreadLimit"] = logical.ToString(CultureInfo.InvariantCulture),
            ["FIntSmoothClusterTaskQueueMaxParallelTasks"] = workers.ToString(CultureInfo.InvariantCulture),
            ["FIntOcclusionWorkerThreadCount"] = occlusionWorkers.ToString(CultureInfo.InvariantCulture),
            ["DFIntSimMidPhaseContactPipelineBatchSize"] = "128",
            ["FFlagMovePrerenderV2"] = "True",
            ["FFlagGcInParallelWithRenderPrepare3"] = "True",
            ["FFlagSimRuntimeContentTranscodeBlockingCall"] = "False",
            ["FFlagRenderFixParticlesCulling"] = "True",
            ["FFlagCurlUsePools"] = "True",
            ["FFlagContentProviderMmapAssets"] = "True",
            ["FFlagLocalStorageArenaOptimization"] = "True",
            ["FFlagfeatureFastClusterCacheEnabled"] = "True",
            ["FFlagEnableMultiVETextureManagerSharing"] = "True",
            ["FFlagVulkanCompressedTextureAliasing"] = "True",
            ["FFlagCSGPublishDedupSolidMesh"] = "True",
            ["FFlagDeduplicateLodRemovalRegions"] = "True",
            ["FFlagLayeredClothingCacheOptimizations"] = "True",
            ["FFlagStreamingObserverMemoryOptimization"] = "True",
            ["FIntRenderForceVideoMemorySize"] = videoMemoryBytes.ToString(CultureInfo.InvariantCulture),
            ["FIntDefaultMeshCacheSizeMB"] = meshMb.ToString(CultureInfo.InvariantCulture),
            ["FIntRenderMeshOrphanBudgetMB"] = meshOrphanMb.ToString(CultureInfo.InvariantCulture),
            ["FIntTerrainGpuMeshMemoryTargetMib"] = terrainGpuMb.ToString(CultureInfo.InvariantCulture),
            ["FIntRenderTextureTotalBudgetMB"] = textureMb.ToString(CultureInfo.InvariantCulture),
            ["FIntRenderTextureOrphanBudgetMB"] = textureOrphanMb.ToString(CultureInfo.InvariantCulture),
            ["FIntAvatarMeshMemoryMax"] = avatarMemBytes.ToString(CultureInfo.InvariantCulture),
            ["FIntAvatarTextureMemoryMax"] = avatarMemBytes.ToString(CultureInfo.InvariantCulture),
            ["FIntRenderTextureCompositorBudget"] = compositorBudgetMb.ToString(CultureInfo.InvariantCulture),
            ["FIntTextureCompositorActiveJobs"] = compositorJobs.ToString(CultureInfo.InvariantCulture),
            ["FIntTextureCompositorMeshCache"] = compositorMeshMb.ToString(CultureInfo.InvariantCulture),
            ["FIntAssetProviderThreads"] = assetThreads.ToString(CultureInfo.InvariantCulture),
            ["FIntAssetProviderAssetCacheReadThreadCount"] = cacheReadThreads.ToString(CultureInfo.InvariantCulture),
            ["FIntAssetProviderAssetCacheWriteThreadCount"] = "2",
            ["FIntTaskSchedulerMaxTempArenaSizeBytes"] = tempArenaBytes.ToString(CultureInfo.InvariantCulture),
            ["FIntSmoothTerrainPhysicsCacheSize"] = terrainPhysicsCache.ToString(CultureInfo.InvariantCulture),
            ["FFlagLuauIncrementalGC"] = "True",
            ["FIntLuaGcMaxKb"] = luaGcMaxKb.ToString(CultureInfo.InvariantCulture),
            ["FIntLuauGcStartupWorkingSetMb"] = luauStartupMb.ToString(CultureInfo.InvariantCulture),
            ["FIntLuauGcGoalRatio"] = "250",
            ["FIntLuauGcStepMultiplier"] = "150",
            ["FIntProjectedMaxBytesUsedForSoundsMB"] = soundCacheMb.ToString(CultureInfo.InvariantCulture),
            ["FIntAudioMetadataCacheSizeKB"] = "8192",
            ["FIntMaxAudibleSoundChannels"] = "64",
        };
    }

    public static Dictionary<string, string> BuildLaunchEnvironment(bool flatpak)
    {
        Dictionary<string, string> environment = new(StringComparer.Ordinal);
        AppSettings? settings = App.Settings?.Prop;
        if (!IsEnabled(settings))
            return environment;

        HardwareProfile hw = Hardware;
        environment["MOCKTAIL_GRAPHICS_QUALITY"] = "auto";

        if (settings!.MocktailHighPerformanceDriverBoost)
        {
            string shaderCacheDir = Path.Combine(LinuxMocktailRuntimeProvider.MocktailCacheRoot(flatpak), "voidstrap_shaders");
            try
            {
                Directory.CreateDirectory(shaderCacheDir);
            }
            catch (Exception)
            {
            }

            if (hw.HasNvidia)
            {
                environment["__GL_SHADER_DISK_CACHE"] = "1";
                environment["__GL_SHADER_DISK_CACHE_SKIP_CLEANUP"] = "1";
                environment["__GL_SHADER_DISK_CACHE_SIZE"] = "2147483648";
                environment["__GL_SHADER_DISK_CACHE_PATH"] = shaderCacheDir;
                environment["__GL_THREADED_OPTIMIZATIONS"] = "1";
                environment["__GL_YIELD"] = "USLEEP";
            }

            if (hw.HasAmd)
            {
                environment["RADV_PERFTEST"] = "gpl";
                environment["MESA_SHADER_CACHE_DISABLE"] = "false";
                environment["MESA_SHADER_CACHE_MAX_SIZE"] = "2G";
                environment["MESA_SHADER_CACHE_DIR"] = shaderCacheDir;
                environment["MESA_VK_ENABLE_SUBMIT_THREAD"] = "1";
                environment["mesa_glthread"] = "true";
            }

            if (hw.HasIntel || (!hw.HasNvidia && !hw.HasAmd))
            {
                environment["MESA_SHADER_CACHE_DISABLE"] = "false";
                environment["MESA_SHADER_CACHE_MAX_SIZE"] = "2G";
                environment["MESA_SHADER_CACHE_DIR"] = shaderCacheDir;
                environment["MESA_VK_ENABLE_SUBMIT_THREAD"] = "1";
                environment["mesa_glthread"] = "true";
                if (hw.HasIntel && hw.MemoryMiB >= 16384)
                    environment["ANV_SYS_MEM_LIMIT"] = "85";
            }
        }

        if (settings.MocktailHighPerformanceLowLatency)
        {
            environment["SDL_VIDEO_MINIMIZE_ON_FOCUS_LOSS"] = "0";
            if (hw.HasNvidia)
                environment["__GL_MaxFramesAllowed"] = "1";
        }

        return environment;
    }

    public static void BeginPowerBoostSession()
    {
        if (!IsPowerBoostActiveForMocktail(App.Settings?.Prop))
            return;

        lock (PowerGate)
        {
            if (_powerBoostActive)
                return;
            _powerBoostActive = true;
            _savedPowerProfile = null;

            try
            {
                SystemProcessService processes = new();
                string? currentProfile = RunHostCommandOutput(processes, "powerprofilesctl", ["get"]);
                if (string.IsNullOrWhiteSpace(currentProfile))
                    return;

                string trimmed = currentProfile.Trim();
                if (string.Equals(trimmed, "performance", StringComparison.OrdinalIgnoreCase))
                {
                    _savedPowerProfile = ReadPowerProfileRecord();
                    App.Logger?.WriteLine(LogIdent, "System power profile is already set to performance");
                    return;
                }

                if (RunHostCommandSucceeded(processes, "powerprofilesctl", ["set", "performance"]))
                {
                    _savedPowerProfile = trimmed;
                    WritePowerProfileRecord(trimmed);
                    App.Logger?.WriteLine(
                        LogIdent,
                        "Switched Linux power profile from " + trimmed + " to performance while Mocktail runs"
                    );
                }
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LogIdent, "Could not switch the Linux power profile: " + ex.Message);
            }
        }
    }

    public static void EndPowerBoostSession()
    {
        string? profileToRestore;
        lock (PowerGate)
        {
            if (!_powerBoostActive)
                return;
            _powerBoostActive = false;
            profileToRestore = _savedPowerProfile;
            _savedPowerProfile = null;
        }

        RestorePowerProfile(profileToRestore);
    }

    // A session that crashed never got to put the power profile back.
    public static void RestoreInterruptedPowerProfile()
    {
        if (!Platform.UsesLinuxHost || ReadPowerProfileRecord() is not { } profile || LinuxMocktailRuntimeProvider.IsMocktailRunningNow())
            return;
        _ = System.Threading.Tasks.Task.Run(() => RestorePowerProfile(profile));
    }

    private static void RestorePowerProfile(string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
            return;

        try
        {
            SystemProcessService processes = new();
            if (RunHostCommandSucceeded(processes, "powerprofilesctl", ["set", profile]))
            {
                App.Logger?.WriteLine(LogIdent, "Restored Linux power profile to " + profile);
            }
            File.Delete(PowerProfileRecord);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LogIdent, "Could not restore the Linux power profile: " + ex.Message);
        }
    }

    private static string PowerProfileRecord
    {
        get
        {
            string? state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            if (string.IsNullOrEmpty(state))
                state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
            return Path.Combine(state, "voidstrap", "power-profile");
        }
    }

    private static string? ReadPowerProfileRecord()
    {
        try
        {
            string profile = File.Exists(PowerProfileRecord) ? File.ReadAllText(PowerProfileRecord).Trim() : string.Empty;
            return profile is "power-saver" or "balanced" ? profile : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void WritePowerProfileRecord(string profile)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PowerProfileRecord)!);
            File.WriteAllText(PowerProfileRecord, profile);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LogIdent, "The power profile could not be noted down: " + ex.Message);
        }
    }

    private static (int MeshMb, int TextureMb, long VideoMemoryBytes, int LuaGcMaxKb) SelectMemoryTier(long memoryMiB)
    {
        if (memoryMiB >= 16384)
            return (512, 1024, 2147483647L, 1048576);
        if (memoryMiB >= 8192)
            return (256, 512, 1610612736L, 524288);
        return (128, 256, 1073741824L, 393216);
    }

    private static HardwareProfile DetectHardwareCore()
    {
        int logical = Math.Max(1, Environment.ProcessorCount);
        int physical = DetectPhysicalCores(logical);
        long memoryMiB = DetectMemoryMiB();
        bool hasNvidia = false;
        bool hasAmd = false;
        bool hasIntel = false;

        if (Platform.UsesLinuxHost)
        {
            foreach (LinuxGpuCard card in LinuxGpuCatalog.Cards)
            {
                if (string.Equals(card.VendorId, "10de", StringComparison.OrdinalIgnoreCase))
                    hasNvidia = true;
                else if (string.Equals(card.VendorId, "1002", StringComparison.OrdinalIgnoreCase))
                    hasAmd = true;
                else if (string.Equals(card.VendorId, "8086", StringComparison.OrdinalIgnoreCase))
                    hasIntel = true;
            }
        }

        SystemProcessService processes = new();
        bool hasPowerProfiles = Platform.UsesLinuxHost && HostCommandExists(processes, "powerprofilesctl");
        bool hasGameMode = Platform.UsesLinuxHost && HostCommandExists(processes, "gamemoded");

        return new HardwareProfile(
            physical,
            logical,
            memoryMiB,
            hasNvidia,
            hasAmd,
            hasIntel,
            GpuInventory.Summary,
            hasPowerProfiles,
            hasGameMode
        );
    }

    private static int DetectPhysicalCores(int logicalFallback)
    {
        if (!Platform.UsesLinuxHost)
            return Math.Max(1, logicalFallback / 2);
        try
        {
            const string cpuRoot = "/sys/devices/system/cpu";
            if (!Directory.Exists(cpuRoot))
                return Math.Max(1, logicalFallback / 2);
            HashSet<string> cores = new(StringComparer.Ordinal);
            foreach (string dir in Directory.EnumerateDirectories(cpuRoot, "cpu*"))
            {
                string name = Path.GetFileName(dir);
                if (name.Length <= 3 || !name.AsSpan(3).ToString().All(char.IsDigit))
                    continue;
                string corePath = Path.Combine(dir, "topology", "core_id");
                string pkgPath = Path.Combine(dir, "topology", "physical_package_id");
                if (!File.Exists(corePath))
                    continue;
                string coreId = File.ReadAllText(corePath).Trim();
                string pkgId = File.Exists(pkgPath) ? File.ReadAllText(pkgPath).Trim() : "0";
                if (coreId.Length > 0)
                    cores.Add(pkgId + ":" + coreId);
            }
            return cores.Count > 0 ? cores.Count : Math.Max(1, logicalFallback / 2);
        }
        catch (Exception)
        {
            return Math.Max(1, logicalFallback / 2);
        }
    }

    private static long DetectMemoryMiB()
    {
        if (!Platform.UsesLinuxHost)
            return 8192;
        try
        {
            if (!File.Exists("/proc/meminfo"))
                return 8192;
            foreach (string line in File.ReadLines("/proc/meminfo"))
            {
                if (!line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    continue;
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long kiB))
                    return Math.Max(1024, kiB / 1024);
            }
        }
        catch (Exception)
        {
        }
        return 8192;
    }

    private static bool HostCommandExists(SystemProcessService processes, string commandName)
    {
        if (!LinuxFlatpakHost.IsSandboxed)
            return !string.IsNullOrWhiteSpace(processes.FindExecutable(commandName));
        return RunHostCommandSucceeded(processes, "sh", ["-c", "command -v \"$1\" >/dev/null 2>&1", "sh", commandName]);
    }

    private static string? RunHostCommandOutput(SystemProcessService processes, string commandName, IReadOnlyList<string> args)
    {
        if (!LinuxFlatpakHost.TryCreateHostCommand(processes, commandName, args, out ProcessCommand command))
            return null;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
        OperationResult<ProcessExecution> result = processes.ExecuteAsync(command, timeout.Token).GetAwaiter().GetResult();
        return result.Succeeded && result.Value is { ExitCode: 0 } execution ? execution.StandardOutput : null;
    }

    private static bool RunHostCommandSucceeded(SystemProcessService processes, string commandName, IReadOnlyList<string> args)
    {
        if (!LinuxFlatpakHost.TryCreateHostCommand(processes, commandName, args, out ProcessCommand command))
            return false;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
        OperationResult<ProcessExecution> result = processes.ExecuteAsync(command, timeout.Token).GetAwaiter().GetResult();
        return result.Succeeded && result.Value is { ExitCode: 0 };
    }
}
