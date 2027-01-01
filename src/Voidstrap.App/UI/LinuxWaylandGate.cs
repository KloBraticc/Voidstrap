using System.Windows;
#if CROSSPLAT
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Media.ProGPU;
#endif

namespace Voidstrap.UI;

internal static class LinuxWaylandGate
{
#if CROSSPLAT
    private static readonly FieldInfo? GateField = typeof(ProGpuWpfWindowHost).GetField(
        "VoidstrapPresentGate",
        BindingFlags.Static | BindingFlags.Public
    );

    private static readonly ConditionalWeakTable<ProGpuWpfWindowHost, object> BlankHosts = new();

    internal static void Install()
    {
        const string LOG_IDENT = "LinuxWaylandGate::Install";
        if (GateField is null)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The renderer has no present gate, windows can draw before Wayland is ready");
            return;
        }
        GateField.SetValue(null, (Func<ProGpuWpfWindowHost, bool>)CanDraw);
    }

    private static bool CanDraw(ProGpuWpfWindowHost host)
    {
        // A window that is never shown must not draw on X11 either. It redrew constantly while Roblox started, and the
        // NVIDIA driver can lose the device every window shares when more than one of them draws.
        bool blank = BlankHosts.TryGetValue(host, out _);
        if (blank || LinuxSharedGpuDevice.IsWaitingToRecover(host))
        {
            LinuxSharedGpuDevice.HostConsumeRenderMethod?.Invoke(host, null);
            // It would collect everything that changes in the app for a frame that never comes, closed windows included.
            if (blank)
                _ = host.CompositionTarget?.WpfInvalidationTracker.ConsumeDirty();
            return false;
        }
        if (host.SilkWindow is { Native.Wayland: not null, IsVisible: false })
            return false;
        return LinuxFrameStall.CanDraw(host);
    }
#endif

    internal static void KeepBlank(Window window)
    {
#if CROSSPLAT
        if (ProGpuWpfDiagnostics.TryGetWindowHost(window, out ProGpuWpfWindowHost? host) && host is not null)
            BlankHosts.AddOrUpdate(host, BlankHosts);
#endif
    }
}
