using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Voidstrap.Integrations.Overlays
{
    public static partial class OverlayDiagnostics
    {
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const uint GW_OWNER = 4;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly object _handleLock = new object();
        private static readonly System.Collections.Generic.HashSet<IntPtr> _registeredHandles =
            new System.Collections.Generic.HashSet<IntPtr>();
        private static readonly System.Collections.Generic.HashSet<IntPtr> _discoveredHandles =
            new System.Collections.Generic.HashSet<IntPtr>();
        private static IntPtr[] _overlayHandles = Array.Empty<IntPtr>();
        private static int _raisePending;

        public static void RegisterOverlayHandle(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
                return;
            lock (_handleLock)
            {
                _registeredHandles.Add(handle);
                PublishHandlesLocked();
            }
            RaiseHandle(handle);
        }

        public static void UnregisterOverlayHandle(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
                return;
            lock (_handleLock)
            {
                _registeredHandles.Remove(handle);
                PublishHandlesLocked();
            }
        }

        public static void RaiseOverlayWindows()
        {
            var app = Application.Current;
            if (app?.Dispatcher == null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
                return;

            if (!app.Dispatcher.CheckAccess())
            {
                if (Interlocked.Exchange(ref _raisePending, 1) != 0)
                    return;
                try
                {
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushRaiseOverlayWindows));
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Exchange(ref _raisePending, 0);
                }
                return;
            }

            RaiseOverlayWindowsCore(app);
        }

        private static void FlushRaiseOverlayWindows()
        {
            Interlocked.Exchange(ref _raisePending, 0);
            var app = Application.Current;
            if (app?.Dispatcher == null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
                return;
            RaiseOverlayWindowsCore(app);
        }

        private static void RaiseOverlayWindowsCore(Application app)
        {
            var handles = new System.Collections.Generic.List<IntPtr>();
            foreach (Window window in app.Windows)
            {
                if (window == null || !window.IsVisible || !IsOverlayWindow(window))
                    continue;
                try
                {
                    IntPtr handle = Voidstrap.UI.PortableOverlay.Active
                        ? Voidstrap.UI.PortableOverlay.Handle(window)
                        : new WindowInteropHelper(window).Handle;
                    if (handle != IntPtr.Zero)
                    {
                        handles.Add(handle);
                        RaiseHandle(handle);
                    }
                }
                catch { }
            }
            lock (_handleLock)
            {
                _discoveredHandles.Clear();
                foreach (IntPtr handle in handles)
                    _discoveredHandles.Add(handle);
                PublishHandlesLocked();
            }
        }

        private static void PublishHandlesLocked()
        {
            _registeredHandles.RemoveWhere(handle => !IsLiveHandle(handle));
            _discoveredHandles.RemoveWhere(handle => !IsLiveHandle(handle));
            var combined = new System.Collections.Generic.HashSet<IntPtr>(_registeredHandles);
            foreach (IntPtr handle in _discoveredHandles)
                combined.Add(handle);
            Volatile.Write(ref _overlayHandles, combined.ToArray());
        }

        private static bool IsLiveHandle(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
                return false;
            if (Voidstrap.Utility.Platform.IsMacOS)
                return Voidstrap.Platform.MacOS.MacOSOverlayWindow.IsWindow(handle);
            return Voidstrap.Utility.Platform.UsesLinuxHost
                ? Voidstrap.Platform.Linux.LinuxWindowInterop.IsPreparedOverlayWindow(handle)
                    || Voidstrap.Platform.Linux.LinuxWindowInterop.IsLiveWindow(handle)
                : IsWindow(handle);
        }

        private static void RaiseHandle(IntPtr handle)
        {
            if (Voidstrap.Utility.Platform.IsMacOS)
            {
                if (Voidstrap.Platform.MacOS.MacOSOverlayWindow.IsVisible(handle))
                    Voidstrap.Platform.MacOS.MacOSOverlayWindow.ShowWithoutActivating(handle);
                return;
            }
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                if (Voidstrap.Platform.Linux.LinuxWindowInterop.IsPreparedOverlayWindow(handle))
                    Voidstrap.Platform.Linux.LinuxWindowInterop.TryRaiseWindow(handle);
                else
                    Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetAlwaysOnTop(handle);
                return;
            }
            SetWindowPos(handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        public static bool IsOverlayHandle(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
                return false;
            IntPtr[] overlays = Volatile.Read(ref _overlayHandles);
            foreach (IntPtr overlay in overlays)
                if (
                    overlay == handle
                    || Voidstrap.Utility.Platform.UsesLinuxHost
                        && Voidstrap.Platform.Linux.LinuxWindowInterop.IsSameOrDescendantWindow(handle, overlay)
                )
                    return true;
            if (!Voidstrap.Utility.Platform.IsWindows)
                return false;
            IntPtr current = handle;
            for (int depth = 0; depth < 8; depth++)
            {
                current = GetWindow(current, GW_OWNER);
                if (current == IntPtr.Zero)
                    return false;
                foreach (IntPtr overlay in overlays)
                    if (overlay == current)
                        return true;
            }
            return false;
        }

        private static bool IsOverlayWindow(Window window)
        {
            string ns = window.GetType().Namespace ?? "";
            string name = window.GetType().Name;
            return ns.Contains("Overlay") || name.Contains("Overlay") || name.Contains("Crosshair") || name.Contains("Cursor");
        }

        [LibraryImport("user32.dll", EntryPoint = "SetWindowPos")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool NativeSetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [LibraryImport("user32.dll", EntryPoint = "IsWindow")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool NativeIsWindow(IntPtr hwnd);

        [LibraryImport("user32.dll", EntryPoint = "GetWindow")]
        private static partial IntPtr GetWindow(IntPtr hwnd, uint command);

        private static bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags)
        {
            return Voidstrap.Utility.Platform.IsWindows && NativeSetWindowPos(hwnd, insertAfter, x, y, cx, cy, flags);
        }

        private static bool IsWindow(IntPtr hwnd)
        {
            if (!Voidstrap.Utility.Platform.IsWindows)
                return hwnd != IntPtr.Zero;

            return NativeIsWindow(hwnd);
        }
    }
}
