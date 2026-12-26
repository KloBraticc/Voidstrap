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
            App.Logger.WriteLine(LOG_IDENT, "The renderer has no present gate, windows can draw before Wayland is ready");
            return;
        }
        GateField.SetValue(null, (Func<ProGpuWpfWindowHost, bool>)CanDraw);
    }

    private static bool CanDraw(ProGpuWpfWindowHost host)
    {
        if (host.SilkWindow is not { Native.Wayland: not null } window)
            return LinuxFrameStall.CanDraw(host);
        if (!BlankHosts.TryGetValue(host, out _))
            return window.IsVisible && LinuxFrameStall.CanDraw(host);
        LinuxSharedGpuDevice.HostConsumeRenderMethod?.Invoke(host, null);
        return false;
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
