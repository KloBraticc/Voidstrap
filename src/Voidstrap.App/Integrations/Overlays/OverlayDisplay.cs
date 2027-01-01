using System.Runtime.InteropServices;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.Overlays
{
    public static class OverlayDisplay
    {
        internal static string? RobloxDeviceName()
        {
            if (!OperatingSystem.IsWindows())
                return null;
            IntPtr hwnd = RobloxWindow();
            if (hwnd == IntPtr.Zero)
                return null;
            var info = new Interop.MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<Interop.MONITORINFOEXW>() };
            return Interop.GetMonitorInfoW(Interop.MonitorFromWindow(hwnd, Interop.MONITOR_DEFAULTTONEAREST), ref info)
                ? info.szDevice
                : null;
        }

        internal static IntPtr RobloxWindow()
        {
            IntPtr hwnd = RobloxWindowTracker.Current.Hwnd;
            return hwnd != IntPtr.Zero ? hwnd : RobloxWindowFinder.Find(out _);
        }

        internal static RobloxWindowRect MonitorArea(IntPtr window)
        {
            var info = new Interop.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Interop.MONITORINFO>() };
            IntPtr monitor = Interop.MonitorFromWindow(window, Interop.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
                monitor = Interop.MonitorFromWindow(IntPtr.Zero, Interop.MONITOR_DEFAULTTONEAREST);
            if (!Interop.GetMonitorInfoW(monitor, ref info))
                return default;
            Interop.RECT bounds = info.rcMonitor;
            return new RobloxWindowRect(window, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, true, true);
        }
    }
}
