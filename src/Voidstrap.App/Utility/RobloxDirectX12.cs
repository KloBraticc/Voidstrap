using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Vortice.DXGI;

namespace Voidstrap.Utility;

internal static partial class RobloxDirectX12
{
    private const string Direct3DKey = "Software\\Microsoft\\Direct3D\\Voidstrap";

    private const string LayersKey = "Software\\Microsoft\\Windows NT\\CurrentVersion\\AppCompatFlags\\Layers";

    private const string MemoryKey = "Software\\Voidstrap\\DirectX12";

    private const string GpuPreferencesKey = "Software\\Microsoft\\DirectX\\UserGpuPreferences";

    private const string ShutdownKey = "SYSTEM\\CurrentControlSet\\Control\\Windows";

    private const string Behaviors = "UseD3D12=1;WindowedSwapEffectUpgradeOverride=1";

    private const string FullscreenOption = "DISABLEDXMAXIMIZEDWINDOWEDMODE";

    private const string SessionValue = "Session";

    private const string CrashesValue = "Crashes";

    private const string SupportValue = "Support";

    private const string NotificationKey = "roblox:directx12";

    private const uint FeatureLevel110 = 0xB000;

    private static readonly Guid DeviceInterface = new("189819f1-1db6-4b57-be54-1821339b85f7");

    private static readonly string[] OtherRenderers = ["FFlagDebugGraphicsPreferVulkan", "FFlagDebugGraphicsPreferOpenGL"];

    private const int RendererChecks = 3;

    private const int LateCrashLimit = 2;

    private static readonly TimeSpan RendererCheckInterval = TimeSpan.FromSeconds(20);

    private static readonly Lock SupportGate = new();

    private static readonly Lock Gate = new();

    private static bool? _graphicsSupport;

    private static string TranslatorPath => Path.Combine(Environment.SystemDirectory, "d3d11on12.dll");

    internal static bool Enabled => Platform.IsWindows && App.Settings.Prop.RobloxDirectX12;

    internal static bool Active
    {
        get
        {
            if (!Platform.IsWindows)
                return false;
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Direct3DKey);
            return key != null;
        }
    }

    internal static bool IsSupported(string executable)
    {
        if (!Platform.IsWindows)
            return false;
        lock (SupportGate)
            _graphicsSupport ??= CheckGraphicsSupport(executable);
        return _graphicsSupport.Value && FitsSystemCodePage(executable);
    }

    internal static void Prepare(string executable, bool allowed = true)
    {
        Change("RobloxDirectX12::Prepare", () =>
        {
            if (Enabled && PcWentDownDuringSession())
                TurnOff(executable, Strings.Ui_Bootstrapper_DirectX12_Restarted);
            else if (!allowed || !Enabled || !File.Exists(executable))
                Restore(executable);
            else
                Apply(executable, FindObstacle(executable));
            return true;
        });
    }

    internal static void Restore(string executable)
    {
        if (!Platform.IsWindows)
            return;
        Registry.CurrentUser.DeleteSubKeyTree(Direct3DKey, throwOnMissingSubKey: false);
        using (RegistryKey? memory = Registry.CurrentUser.OpenSubKey(MemoryKey))
        {
            foreach (string changed in memory?.GetValueNames() ?? [])
            {
                if (Path.IsPathFullyQualified(changed))
                    BlockFullscreenOptimizations(File.Exists(changed) ? changed : executable);
            }
        }
        Registry.CurrentUser.DeleteSubKeyTree(MemoryKey, throwOnMissingSubKey: false);
    }

    internal static void BeginSession()
    {
        Change("RobloxDirectX12::BeginSession", static () =>
        {
            if (!Active)
                return false;
            using RegistryKey memory = Registry.CurrentUser.CreateSubKey(MemoryKey);
            memory.SetValue(SessionValue, DateTime.UtcNow.ToFileTimeUtc(), RegistryValueKind.QWord);
            memory.Flush();
            return true;
        });
    }

    internal static bool EndSession(string executable, bool crashed)
    {
        const string LOG_IDENT = "RobloxDirectX12::EndSession";

        return Change(LOG_IDENT, () =>
        {
            using RegistryKey? memory = Registry.CurrentUser.OpenSubKey(MemoryKey, writable: true);
            if (memory == null)
                return false;
            memory.DeleteValue(SessionValue, throwOnMissingValue: false);
            if (!crashed)
            {
                memory.DeleteValue(CrashesValue, throwOnMissingValue: false);
                return false;
            }
            int crashes = (memory.GetValue(CrashesValue) as int? ?? 0) + 1;
            App.Logger.WriteWarning(LOG_IDENT, $"Roblox crashed late in a DirectX 12 session, {crashes} of {LateCrashLimit} in a row before it gets turned off");
            if (crashes < LateCrashLimit)
            {
                memory.SetValue(CrashesValue, crashes);
                return false;
            }
            return TurnOffAfterCrash(executable);
        });
    }

    internal static bool SkipAfterCrash(string executable)
    {
        const string LOG_IDENT = "RobloxDirectX12::SkipAfterCrash";

        return Change(LOG_IDENT, () =>
        {
            if (!Active)
                return false;
            App.Logger.WriteWarning(LOG_IDENT, "Roblox crashed while starting on DirectX 12, trying again without it");
            Restore(executable);
            return true;
        });
    }

    internal static bool TurnOffAfterCrash(string executable)
    {
        return Change("RobloxDirectX12::TurnOffAfterCrash", () =>
        {
            if (!Enabled)
                return false;
            TurnOff(executable, Strings.Ui_Bootstrapper_DirectX12_Crashed);
            return true;
        });
    }

    internal static async Task WatchAsync(int processId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxDirectX12::WatchAsync";

        if (!Active)
            return;
        try
        {
            for (int check = 0; check < RendererChecks; check++)
            {
                await Task.Delay(RendererCheckInterval, token).ConfigureAwait(false);
                if (FileLockOwners.Find([TranslatorPath]).Contains(processId))
                {
                    App.Logger.WriteLine(LOG_IDENT, "Roblox is running on DirectX 12");
                    return;
                }
            }
            if (RobloxPlayerGuard.ReadExecutablePath(processId) is not { } executable || !FileLockOwners.Find([executable]).Contains(processId))
            {
                App.Logger.WriteWarning(LOG_IDENT, "Windows does not tell which graphics mode Roblox uses, so DirectX 12 could not be confirmed");
                return;
            }
            App.Logger.WriteLine(LOG_IDENT, "Roblox is running without DirectX 12, although it is turned on");
            AppNotifications.RecordInfo(NotificationKey, Strings.Ui_Bootstrapper_DirectX12, Strings.Ui_Bootstrapper_DirectX12_Unavailable);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool Change(string identifier, Func<bool> change)
    {
        if (!Platform.IsWindows)
            return false;
        lock (Gate)
        {
            try
            {
                return change();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(identifier, ex);
                return false;
            }
        }
    }

    private static void Apply(string executable, string? obstacle)
    {
        if (obstacle != null)
        {
            Restore(executable);
            AppNotifications.RecordInfo(NotificationKey, Strings.Ui_Bootstrapper_DirectX12, obstacle);
            return;
        }
        AllowFullscreenOptimizations(executable);
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Direct3DKey))
        {
            key.SetValue("Name", executable);
            key.SetValue("D3DBehaviors", Behaviors);
        }
        App.Logger.WriteLine("RobloxDirectX12::Apply", "Roblox is set to start on DirectX 12");
        SkipOtherRenderers(executable);
    }

    private static string? FindObstacle(string executable)
    {
        const string LOG_IDENT = "RobloxDirectX12::FindObstacle";

        if (!IsSupported(executable))
            return Strings.Ui_Bootstrapper_DirectX12_Unsupported;
        if (App.GlobalSettings.GetBool("VREnabled"))
        {
            App.Logger.WriteLine(LOG_IDENT, "Roblox VR only works with DirectX 11, so DirectX 12 is skipped");
            return Strings.Ui_Bootstrapper_DirectX12_Unavailable;
        }
        using RegistryKey? layers = Registry.LocalMachine.OpenSubKey(LayersKey);
        if (layers?.GetValue(executable) is string options && HasFullscreenOption(options))
        {
            App.Logger.WriteWarning(LOG_IDENT, "Fullscreen optimizations are turned off for all users, which breaks DirectX 12, so it is skipped");
            return Strings.Ui_Bootstrapper_DirectX12_Unavailable;
        }
        return null;
    }

    private static bool FitsSystemCodePage(string path)
    {
        IntPtr converted = Marshal.StringToHGlobalAnsi(path);
        try
        {
            if (Marshal.PtrToStringAnsi(converted) == path)
                return true;
        }
        finally
        {
            Marshal.FreeHGlobal(converted);
        }
        App.Logger.WriteWarning(
            "RobloxDirectX12::FitsSystemCodePage",
            "Windows cannot use DirectX 12 for Roblox here, its folder name has letters outside the language setting of this PC"
        );
        return false;
    }

    private static bool CheckGraphicsSupport(string executable)
    {
        const string LOG_IDENT = "RobloxDirectX12::CheckGraphicsSupport";

        try
        {
            string runtimePath = Path.Combine(Environment.SystemDirectory, "d3d11.dll");
            if (!File.Exists(TranslatorPath))
            {
                App.Logger.WriteWarning(LOG_IDENT, "This Windows version cannot run Roblox on DirectX 12");
                return false;
            }
            using IDXGIFactory6 factory = DXGI.CreateDXGIFactory1<IDXGIFactory6>();
            GpuPreference preference = ReadGpuPreference(executable);
            for (uint index = 0; factory.EnumAdapterByGpuPreference(index, preference, out IDXGIAdapter1? adapter).Success && adapter != null; index++)
            {
                using (adapter)
                {
                    AdapterDescription1 card = adapter.Description1;
                    if ((card.Flags & AdapterFlags.Software) != 0)
                        continue;
                    adapter.CheckInterfaceSupport(typeof(IDXGIDevice).GUID, out long driver);
                    string setup = $"{FileVersionInfo.GetVersionInfo(runtimePath).FileVersion} {card.VendorId:X4} {card.DeviceId:X4} {driver:X}";
                    if (driver != 0 && WasSupportedOn(setup))
                        return true;
                    if (File.ReadAllBytes(runtimePath).AsSpan().IndexOf("UseD3D12\0"u8) < 0)
                    {
                        App.Logger.WriteWarning(LOG_IDENT, "This Windows version cannot run Roblox on DirectX 12");
                        return false;
                    }
                    bool supported = D3D12CreateDevice(adapter.NativePointer, FeatureLevel110, DeviceInterface, IntPtr.Zero) >= 0;
                    App.Logger.WriteLine(LOG_IDENT, card.Description + (supported ? " supports DirectX 12" : " does not support DirectX 12"));
                    if (supported)
                        RememberSupport(setup);
                    return supported;
                }
            }
            App.Logger.WriteWarning(LOG_IDENT, "No graphics card was found for DirectX 12");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        return false;
    }

    private static bool WasSupportedOn(string setup)
    {
        using RegistryKey? memory = Registry.CurrentUser.OpenSubKey(MemoryKey);
        return memory?.GetValue(SupportValue) as string == setup;
    }

    private static void RememberSupport(string setup)
    {
        try
        {
            using RegistryKey memory = Registry.CurrentUser.CreateSubKey(MemoryKey);
            memory.SetValue(SupportValue, setup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning("RobloxDirectX12::RememberSupport", "The graphics check could not be saved: " + ex.Message);
        }
    }

    private static GpuPreference ReadGpuPreference(string executable)
    {
        using RegistryKey? preferences = Registry.CurrentUser.OpenSubKey(GpuPreferencesKey);
        string options = preferences?.GetValue(executable) as string ?? string.Empty;
        return options.Contains("GpuPreference=2;", StringComparison.OrdinalIgnoreCase) ? GpuPreference.HighPerformance
            : options.Contains("GpuPreference=1;", StringComparison.OrdinalIgnoreCase) ? GpuPreference.MinimumPower
            : GpuPreference.Unspecified;
    }

    private static void AllowFullscreenOptimizations(string executable)
    {
        using RegistryKey? layers = Registry.CurrentUser.OpenSubKey(LayersKey, writable: true);
        if (layers?.GetValue(executable) is not string options || !HasFullscreenOption(options))
            return;
        using (RegistryKey memory = Registry.CurrentUser.CreateSubKey(MemoryKey))
            memory.SetValue(executable, 1);
        string remaining = string.Join(' ', options.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static option => !HasFullscreenOption(option)));
        if (remaining is "" or "~")
            layers.DeleteValue(executable);
        else
            layers.SetValue(executable, remaining);
        App.Logger.WriteLine(
            "RobloxDirectX12::AllowFullscreenOptimizations",
            "Turned fullscreen optimizations back on for Roblox, because DirectX 12 only shows a white window without them"
        );
    }

    private static void BlockFullscreenOptimizations(string executable)
    {
        if (!File.Exists(executable))
            return;
        using RegistryKey layers = Registry.CurrentUser.CreateSubKey(LayersKey);
        string options = layers.GetValue(executable) as string ?? "~";
        if (!HasFullscreenOption(options))
            layers.SetValue(executable, options + " " + FullscreenOption);
    }

    private static bool HasFullscreenOption(string options) => options.Contains(FullscreenOption, StringComparison.OrdinalIgnoreCase);

    private static void SkipOtherRenderers(string executable)
    {
        string path = Path.Combine(Path.GetDirectoryName(executable)!, "ClientSettings", "ClientAppSettings.json");
        if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject flags || OtherRenderers.Count(flags.Remove) == 0)
            return;
        Filesystem.AssertReadOnly(path);
        File.WriteAllText(path, flags.ToJsonString());
        App.Logger.WriteLine(
            "RobloxDirectX12::SkipOtherRenderers",
            "Skipped the Vulkan or OpenGL choice for this Roblox install, the saved FastFlags stay as they are"
        );
    }

    private static void TurnOff(string executable, string reason)
    {
        App.Logger.WriteWarning("RobloxDirectX12::TurnOff", "DirectX 12 was turned off: " + reason);
        App.Settings.Prop.RobloxDirectX12 = false;
        App.Settings.Save();
        Restore(executable);
        AppNotifications.RecordInfo(NotificationKey, Strings.Ui_Bootstrapper_DirectX12, reason);
    }

    private static bool PcWentDownDuringSession()
    {
        using RegistryKey? memory = Registry.CurrentUser.OpenSubKey(MemoryKey);
        if (memory?.GetValue(SessionValue) is not long started)
            return false;
        using RegistryKey? windows = Registry.LocalMachine.OpenSubKey(ShutdownKey);
        return windows?.GetValue("ShutdownTime") is byte[] { Length: sizeof(long) } shutdown
            && BitConverter.ToInt64(shutdown) < started
            && DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64).ToFileTimeUtc() > started;
    }

    [LibraryImport("d3d12.dll", EntryPoint = "D3D12CreateDevice")]
    private static partial int D3D12CreateDevice(IntPtr adapter, uint minimumFeatureLevel, in Guid device, IntPtr result);
}
