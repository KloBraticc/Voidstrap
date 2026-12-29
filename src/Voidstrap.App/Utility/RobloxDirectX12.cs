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

    private const string ShutdownKey = "SYSTEM\\CurrentControlSet\\Control\\Windows";

    private const string Behaviors = "UseD3D12=1;WindowedSwapEffectUpgradeOverride=1";

    private const string FullscreenOption = "DISABLEDXMAXIMIZEDWINDOWEDMODE";

    private const string SessionValue = "Session";

    private const string NotificationKey = "roblox:directx12";

    private const uint FeatureLevel110 = 0xB000;

    private static readonly Guid DeviceInterface = new("189819f1-1db6-4b57-be54-1821339b85f7");

    private static readonly string[] OtherRenderers = ["FFlagDebugGraphicsPreferVulkan", "FFlagDebugGraphicsPreferOpenGL"];

    private const int RendererChecks = 3;

    private static readonly TimeSpan RendererCheckInterval = TimeSpan.FromSeconds(20);

    private static readonly Lazy<bool> GraphicsSupport = new(CheckGraphicsSupport);

    private static readonly Lock Gate = new();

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

    internal static bool IsSupported(string executable) => GraphicsSupport.Value && FitsSystemCodePage(executable);

    internal static void Prepare(string executable, bool allowed = true)
    {
        const string LOG_IDENT = "RobloxDirectX12::Prepare";

        if (!Platform.IsWindows)
            return;
        lock (Gate)
        {
            try
            {
                if (Enabled && PcWentDownDuringSession())
                {
                    App.Logger.WriteLine(LOG_IDENT, "The PC went down while Roblox was running on DirectX 12, turning it off");
                    TurnOff(executable, Strings.Ui_Bootstrapper_DirectX12_Restarted);
                }
                else if (Enabled && !IsSupported(executable))
                {
                    TurnOff(executable, Strings.Ui_Bootstrapper_DirectX12_Unsupported);
                }
                if (!allowed || !Enabled || !CanUse(executable))
                {
                    Restore(executable);
                    return;
                }
                AllowFullscreenOptimizations(executable);
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Direct3DKey))
                {
                    key.SetValue("Name", executable);
                    key.SetValue("D3DBehaviors", Behaviors);
                }
                App.Logger.WriteLine(LOG_IDENT, "Roblox is set to start on DirectX 12");
                SkipOtherRenderers(executable);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }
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
                if (changed != SessionValue)
                    BlockFullscreenOptimizations(File.Exists(changed) ? changed : executable);
            }
        }
        Registry.CurrentUser.DeleteSubKeyTree(MemoryKey, throwOnMissingSubKey: false);
    }

    internal static void BeginSession()
    {
        if (!Active)
            return;
        using RegistryKey memory = Registry.CurrentUser.CreateSubKey(MemoryKey);
        memory.SetValue(SessionValue, DateTime.UtcNow.ToFileTimeUtc(), RegistryValueKind.QWord);
        memory.Flush();
    }

    internal static void EndSession()
    {
        if (!Platform.IsWindows)
            return;
        using RegistryKey? memory = Registry.CurrentUser.OpenSubKey(MemoryKey, writable: true);
        memory?.DeleteValue(SessionValue, throwOnMissingValue: false);
    }

    internal static bool TurnOffAfterCrash(string executable)
    {
        if (!Active)
            return false;
        App.Logger.WriteLine("RobloxDirectX12::TurnOffAfterCrash", "Roblox crashed on DirectX 12, turning it off");
        TurnOff(executable, Strings.Ui_Bootstrapper_DirectX12_Crashed);
        return true;
    }

    internal static async Task WatchAsync(int processId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxDirectX12::WatchAsync";

        if (!Enabled)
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
            Process.GetProcessById(processId).Dispose();
            App.Logger.WriteLine(LOG_IDENT, "Roblox is running without DirectX 12, although it is turned on");
            AppNotifications.RecordInfo(NotificationKey, Strings.Ui_Bootstrapper_DirectX12, Strings.Ui_Bootstrapper_DirectX12_Unavailable);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ArgumentException)
        {
        }
    }

    private static bool CanUse(string executable)
    {
        const string LOG_IDENT = "RobloxDirectX12::CanUse";

        if (!File.Exists(executable))
            return false;
        if (App.GlobalSettings.GetBool("VREnabled"))
        {
            App.Logger.WriteLine(LOG_IDENT, "Roblox VR only works with DirectX 11, so DirectX 12 is skipped");
            return false;
        }
        using RegistryKey? layers = Registry.LocalMachine.OpenSubKey(LayersKey);
        if (layers?.GetValue(executable) is string options && HasFullscreenOption(options))
        {
            App.Logger.WriteLine(LOG_IDENT, "Fullscreen optimizations are turned off for all users, which breaks DirectX 12, so it is skipped");
            return false;
        }
        return true;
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
        App.Logger.WriteLine(
            "RobloxDirectX12::FitsSystemCodePage",
            "Windows cannot use DirectX 12 for Roblox here, its folder name has letters outside the language setting of this PC"
        );
        return false;
    }

    private static bool CheckGraphicsSupport()
    {
        const string LOG_IDENT = "RobloxDirectX12::CheckGraphicsSupport";

        if (!Platform.IsWindows)
            return false;
        try
        {
            ReadOnlySpan<byte> runtime = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "d3d11.dll"));
            if (!File.Exists(TranslatorPath) || runtime.IndexOf("UseD3D12\0"u8) < 0)
            {
                App.Logger.WriteLine(LOG_IDENT, "This Windows version cannot run Roblox on DirectX 12");
                return false;
            }
            using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint index = 0; factory.EnumAdapters1(index, out IDXGIAdapter1? adapter).Success && adapter != null; index++)
            {
                using (adapter)
                {
                    AdapterDescription1 card = adapter.Description1;
                    if ((card.Flags & AdapterFlags.Software) != 0)
                        continue;
                    bool supported = D3D12CreateDevice(adapter.NativePointer, FeatureLevel110, DeviceInterface, IntPtr.Zero) >= 0;
                    App.Logger.WriteLine(LOG_IDENT, card.Description + (supported ? " supports DirectX 12" : " does not support DirectX 12"));
                    return supported;
                }
            }
            App.Logger.WriteLine(LOG_IDENT, "No graphics card was found for DirectX 12");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        return false;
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
