using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.Integrations.Overlays
{
    public readonly partial struct RobloxWindowRect
    {
        public readonly IntPtr Hwnd;
        public readonly int Left;
        public readonly int Top;
        public readonly int Width;
        public readonly int Height;
        public readonly bool Valid;
        public readonly bool Foreground;

        public RobloxWindowRect(IntPtr hwnd, int left, int top, int width, int height, bool valid, bool foreground)
        {
            Hwnd = hwnd;
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            Valid = valid;
            Foreground = foreground;
        }

        public bool Matches(in RobloxWindowRect other)
        {
            return Hwnd == other.Hwnd
                && Left == other.Left
                && Top == other.Top
                && Width == other.Width
                && Height == other.Height
                && Valid == other.Valid
                && Foreground == other.Foreground;
        }
    }

    public static partial class RobloxWindowTracker
    {
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_DESTROY = 0x8001;
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const int OBJID_WINDOW = 0;

        private static readonly object _sync = new object();

        // Kept alive for the whole process: Windows can still deliver queued events after a hook is removed,
        // and a callback into a collected delegate terminates the process
        private static readonly WinEventProc _locationProc = OnLocationEvent;
        private static readonly WinEventProc _foregroundProc = OnForegroundEvent;
        private static IntPtr _locationHook;
        private static IntPtr _destroyHook;
        private static IntPtr _foregroundHook;

        private static DispatcherTimer? _discoveryTimer;
        private static IntPtr _hwnd;
        private static uint _pid;
        private static RobloxWindowRect _current;
        private static volatile bool _started;
        private static int _publishPending;
        private static int _destroyPending;
        private static IntPtr _destroyedHwnd;
        private static int _ensurePending;
        private static int _discoveryPending;
        private static long _trackingGeneration;
        private static int _consumerCount;
        private static Voidstrap.Platform.Linux.LinuxWindowInterop.RuntimeWindowWatch? _linuxWatch;

        public static event EventHandler<RobloxWindowRect>? Changed;

        public static IDisposable Acquire()
        {
            lock (_sync)
                _consumerCount++;
            Ensure();
            return new TrackerLease();
        }

        public static RobloxWindowRect Current
        {
            get
            {
                lock (_sync)
                    return _current;
            }
        }

        public static void Ensure()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            if (!dispatcher.CheckAccess())
            {
                if (Interlocked.Exchange(ref _ensurePending, 1) != 0)
                    return;
                try
                {
                    dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushEnsure));
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Exchange(ref _ensurePending, 0);
                }
                return;
            }

            lock (_sync)
            {
                if (_started)
                    return;
                _started = true;
                Interlocked.Increment(ref _trackingGeneration);
            }

            if (Voidstrap.Utility.Platform.IsWindows)
            {
                _foregroundHook = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND,
                    EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _foregroundProc,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT
                );
            }

            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                _linuxWatch ??= Voidstrap.Platform.Linux.LinuxWindowInterop.WatchRuntimeWindow(OnLinuxWindowChanged);

            _discoveryTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(Voidstrap.Utility.Platform.IsMacOS ? 500 : 1000),
            };
            _discoveryTimer.Tick += OnDiscoveryTick;
            _discoveryTimer.Start();

            OnDiscoveryTick(null, EventArgs.Empty);
        }

        public static void Refresh()
        {
            if (!_started)
                return;
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && dispatcher.CheckAccess())
                Publish();
            else
                QueuePublish(IntPtr.Zero, false);
        }

        private static void FlushEnsure()
        {
            Interlocked.Exchange(ref _ensurePending, 0);
            Ensure();
        }

        public static void Shutdown()
        {
            lock (_sync)
                _consumerCount = 0;
            StopTracking(true);
        }

        private static void ReleaseConsumer()
        {
            bool stop;
            lock (_sync)
            {
                if (_consumerCount > 0)
                    _consumerCount--;
                stop = _consumerCount == 0;
            }
            if (!stop)
                return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;
            if (dispatcher.CheckAccess())
            {
                StopIfUnused();
                return;
            }
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(StopIfUnused));
            }
            catch (InvalidOperationException) { }
        }

        private static void StopIfUnused()
        {
            lock (_sync)
            {
                if (_consumerCount != 0)
                    return;
            }
            StopTracking(false);
        }

        private static void StopTracking(bool clearHandlers)
        {
            lock (_sync)
            {
                if (!_started)
                {
                    if (clearHandlers)
                        Changed = null;
                    return;
                }
                _started = false;
                Interlocked.Increment(ref _trackingGeneration);
            }

            var timer = _discoveryTimer;
            _discoveryTimer = null;
            if (timer != null)
            {
                try
                {
                    timer.Stop();
                    timer.Tick -= OnDiscoveryTick;
                }
                catch { }
            }

            ReleaseLocationHook();

            if (_foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }

            _hwnd = IntPtr.Zero;
            _pid = 0;
            lock (_sync)
                _current = default;
            Interlocked.Exchange(ref _publishPending, 0);
            Interlocked.Exchange(ref _destroyPending, 0);
            Interlocked.Exchange(ref _ensurePending, 0);
            _destroyedHwnd = IntPtr.Zero;
            if (clearHandlers)
                Changed = null;
        }

        private sealed partial class TrackerLease : IDisposable
        {
            private int _released;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0)
                    ReleaseConsumer();
            }
        }

        private static void ReleaseLocationHook()
        {
            if (_locationHook != IntPtr.Zero)
            {
                UnhookWinEvent(_locationHook);
                _locationHook = IntPtr.Zero;
            }
            if (_destroyHook != IntPtr.Zero)
            {
                UnhookWinEvent(_destroyHook);
                _destroyHook = IntPtr.Zero;
            }
        }

        private static void OnDiscoveryTick(object? sender, EventArgs e)
        {
            if (!_started)
                return;

            if (!Voidstrap.Utility.Platform.IsWindows)
            {
                Publish();
                SetDiscoveryInterval(Voidstrap.Utility.Platform.IsMacOS && Current.Valid ? 250 : 1000);
                return;
            }

            SetDiscoveryInterval(1000);

            if (Interlocked.Exchange(ref _discoveryPending, 1) != 0)
                return;
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                Interlocked.Exchange(ref _discoveryPending, 0);
                return;
            }
            IntPtr tracked = _hwnd;
            long generation = Interlocked.Read(ref _trackingGeneration);
            Task.Run(() => Discover(tracked, dispatcher, generation));
        }

        private static void Discover(IntPtr tracked, Dispatcher dispatcher, long generation)
        {
            IntPtr found = IntPtr.Zero;
            uint pid = 0;
            bool trackedVisible = false;
            try
            {
                trackedVisible = tracked != IntPtr.Zero && IsWindow(tracked) && IsWindowVisible(tracked);
                found = FindRobloxWindow(out pid);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("RobloxWindowTracker::Discover", "The Roblox window could not be searched for: " + ex.Message);
            }
            try
            {
                dispatcher.BeginInvoke(new Action(() => ApplyDiscovery(tracked, trackedVisible, found, pid, generation)));
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref _discoveryPending, 0);
            }
        }

        private static void ApplyDiscovery(IntPtr tracked, bool trackedVisible, IntPtr found, uint pid, long generation)
        {
            Interlocked.Exchange(ref _discoveryPending, 0);
            if (!_started || generation != Interlocked.Read(ref _trackingGeneration))
                return;
            if (!trackedVisible && _hwnd == tracked && _hwnd != IntPtr.Zero)
            {
                ReleaseLocationHook();
                _hwnd = IntPtr.Zero;
                _pid = 0;
            }
            if (found == IntPtr.Zero)
            {
                ReleaseLocationHook();
                _hwnd = IntPtr.Zero;
                _pid = 0;
                Publish();
                return;
            }

            if (found != _hwnd || pid != _pid)
            {
                ReleaseLocationHook();
                _hwnd = found;
                _pid = pid;
                _destroyHook = SetWinEventHook(
                    EVENT_OBJECT_DESTROY,
                    EVENT_OBJECT_DESTROY,
                    IntPtr.Zero,
                    _locationProc,
                    pid,
                    0,
                    WINEVENT_OUTOFCONTEXT
                );
                _locationHook = SetWinEventHook(
                    EVENT_OBJECT_LOCATIONCHANGE,
                    EVENT_OBJECT_LOCATIONCHANGE,
                    IntPtr.Zero,
                    _locationProc,
                    pid,
                    0,
                    WINEVENT_OUTOFCONTEXT
                );
            }

            Publish();
        }

        private static void SetDiscoveryInterval(int milliseconds)
        {
            if (_discoveryTimer == null)
                return;
            TimeSpan interval = TimeSpan.FromMilliseconds(milliseconds);
            if (_discoveryTimer.Interval != interval)
                _discoveryTimer.Interval = interval;
        }

        // Called by Windows: an exception escaping here would terminate the process, so nothing may throw
        private static void OnLocationEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (!_started || hwnd != _hwnd || idObject != OBJID_WINDOW)
                    return;

                if (eventType == EVENT_OBJECT_DESTROY)
                {
                    QueuePublish(hwnd, true);
                    return;
                }

                if (eventType == EVENT_OBJECT_LOCATIONCHANGE)
                    QueuePublish(hwnd, false);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("RobloxWindowTracker::OnLocationEvent", "A window move could not be handled: " + ex.Message);
            }
        }

        private static void OnForegroundEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (_started)
                    QueuePublish(IntPtr.Zero, false);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("RobloxWindowTracker::OnForegroundEvent", "A foreground change could not be handled: " + ex.Message);
            }
        }

        private static void OnLinuxWindowChanged() => QueuePublish(IntPtr.Zero, false);

        internal static DispatcherPriority FollowPriority =>
            Voidstrap.Utility.Platform.IsWindows ? DispatcherPriority.Render : DispatcherPriority.Background;

        private static void QueuePublish(IntPtr hwnd, bool destroyed)
        {
            if (!_started)
                return;
            if (destroyed)
            {
                _destroyedHwnd = hwnd;
                Interlocked.Exchange(ref _destroyPending, 1);
            }
            if (Interlocked.Exchange(ref _publishPending, 1) != 0)
                return;

            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                Interlocked.Exchange(ref _publishPending, 0);
                return;
            }
            try
            {
                dispatcher.BeginInvoke(FollowPriority, new Action(FlushPublish));
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref _publishPending, 0);
            }
        }

        private static void FlushPublish()
        {
            Interlocked.Exchange(ref _publishPending, 0);
            if (!_started)
                return;
            if (Interlocked.Exchange(ref _destroyPending, 0) != 0 && _destroyedHwnd == _hwnd)
            {
                ReleaseLocationHook();
                _hwnd = IntPtr.Zero;
                _pid = 0;
            }
            Publish();
        }

        private static void Publish()
        {
            if (!_started)
                return;

            RobloxWindowRect next = Measure();
            EventHandler<RobloxWindowRect>? handlers;
            lock (_sync)
            {
                if (next.Matches(_current))
                    return;
                _current = next;
                handlers = Changed;
            }
            if (handlers == null)
                return;
            foreach (EventHandler<RobloxWindowRect> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(null, next);
                }
                catch (Exception ex)
                {
                    App.Logger?.WriteWarning("RobloxWindowTracker::Publish", "An overlay could not follow the Roblox window: " + ex.Message);
                }
            }
        }

        private static RobloxWindowRect Measure()
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                return MeasureLinux();
            if (Voidstrap.Utility.Platform.IsMacOS)
                return MeasureMac();

            IntPtr hwnd = _hwnd;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                return new RobloxWindowRect(hwnd, 0, 0, 0, 0, false, false);

            if (!GetClientRect(hwnd, out RECT client))
                return new RobloxWindowRect(hwnd, 0, 0, 0, 0, false, false);

            int width = client.Right - client.Left;
            int height = client.Bottom - client.Top;
            if (width <= 0 || height <= 0)
                return new RobloxWindowRect(hwnd, 0, 0, 0, 0, false, false);

            POINT origin = new POINT { X = client.Left, Y = client.Top };
            if (!ClientToScreen(hwnd, ref origin))
                return new RobloxWindowRect(hwnd, 0, 0, 0, 0, false, false);

            return new RobloxWindowRect(hwnd, origin.X, origin.Y, width, height, true, IsRobloxForeground());
        }

        private static RobloxWindowRect MeasureLinux()
        {
            Voidstrap.Platform.Linux.LinuxWindowGeometry geometry = Voidstrap.Platform.Linux.LinuxWindowInterop.FindRuntimeWindow(_hwnd);
            _linuxWatch?.Follow(geometry.Window);
            if (!geometry.Valid)
            {
                _hwnd = IntPtr.Zero;
                _pid = 0;
                if (
                    (OverlayHub.InGame || LinuxGameOverlay.Active)
                    && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
                    && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
                    && Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetPrimaryMonitorBounds(
                        out int monitorLeft,
                        out int monitorTop,
                        out int monitorWidth,
                        out int monitorHeight
                    )
                )
                {
                    nint focus = Voidstrap.Platform.Linux.LinuxWindowInterop.GetSessionFocusWindow();
                    bool nativeWindowActive = Voidstrap.Platform.Linux.LinuxWindowInterop.IsNativeSessionForeground(
                        focus,
                        OverlayDiagnostics.IsOverlayHandle(focus)
                    );
                    return new RobloxWindowRect(
                        IntPtr.Zero,
                        monitorLeft,
                        monitorTop,
                        monitorWidth,
                        monitorHeight,
                        true,
                        nativeWindowActive
                    );
                }
                return new RobloxWindowRect(IntPtr.Zero, 0, 0, 0, 0, false, false);
            }

            _hwnd = geometry.Window;
            _pid = (uint)geometry.ProcessId;
            nint inputFocus = Voidstrap.Platform.Linux.LinuxWindowInterop.GetFocusedWindow();
            nint active = Voidstrap.Platform.Linux.LinuxWindowInterop.GetActiveTopLevelWindow();
            bool focused =
                Voidstrap.Platform.Linux.LinuxWindowInterop.IsSameOrDescendantWindow(inputFocus, geometry.Window)
                || Voidstrap.Platform.Linux.LinuxWindowInterop.IsSameOrDescendantWindow(active, geometry.Window)
                || OverlayDiagnostics.IsOverlayHandle(inputFocus)
                || OverlayDiagnostics.IsOverlayHandle(active);
            return new RobloxWindowRect(geometry.Window, geometry.Left, geometry.Top, geometry.Width, geometry.Height, true, focused);
        }

        internal static int MacProcessId => Voidstrap.Utility.Platform.IsMacOS ? (int)_pid : 0;

        private const int MacTitleBarHeight = 28;

        private static int _macTitleBar;

        internal static int MacTitleBarOffset => Volatile.Read(ref _macTitleBar);

        private static RobloxWindowRect MeasureMac()
        {
            int pid = (int)_pid;
            Voidstrap.Platform.MacOS.MacOSScreenWindow? window =
                pid > 0 && IsProcessAlive(pid) ? Voidstrap.Platform.MacOS.MacOSOverlayWindow.FindLargestWindow(pid) : null;
            if (window is null)
            {
                pid = 0;
                foreach (Process process in Process.GetProcessesByName(Voidstrap.Utility.Platform.RobloxPlayerProcessName))
                {
                    using (process)
                    {
                        if (
                            Voidstrap.Platform.MacOS.MacOSOverlayWindow.FindLargestWindow(process.Id) is not { } candidate
                            || (window is { } current && candidate.Width * candidate.Height <= current.Width * current.Height)
                        )
                            continue;
                        pid = process.Id;
                        window = candidate;
                    }
                }
                _pid = (uint)pid;
            }
            if (window is not { } found)
            {
                _hwnd = IntPtr.Zero;
                Volatile.Write(ref _macTitleBar, 0);
                return new RobloxWindowRect(IntPtr.Zero, 0, 0, 0, 0, false, false);
            }
            _hwnd = new IntPtr(found.Number);
            bool foreground =
                Voidstrap.Platform.MacOS.MacOSOverlayWindow.FrontmostWindowOwner() == pid || Voidstrap.UI.PortableOverlay.IsForeground();
            int titleBar =
                found.Height > MacTitleBarHeight * 4
                && !Voidstrap.Platform.MacOS.MacOSWindow.IsScreenSized(new(found.Left, found.Top, found.Width, found.Height))
                    ? MacTitleBarHeight
                    : 0;
            Volatile.Write(ref _macTitleBar, titleBar);
            return new RobloxWindowRect(
                _hwnd,
                (int)Math.Round(found.Left),
                (int)Math.Round(found.Top) + titleBar,
                (int)Math.Round(found.Width),
                (int)Math.Round(found.Height) - titleBar,
                true,
                foreground
            );
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        public static bool IsRobloxForeground()
        {
            if (!Voidstrap.Utility.Platform.IsWindows)
                return Current.Foreground;

            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
                return false;
            if (foreground == _hwnd)
                return true;
            if (OverlayDiagnostics.IsOverlayHandle(foreground))
                return true;

            GetWindowThreadProcessId(foreground, out uint pid);
            if (pid != 0 && pid == _pid)
                return true;
            return IsHiddenShellForeground(foreground, _hwnd);
        }

        public static bool IsRobloxWindowActive()
        {
            if (!Voidstrap.Utility.Platform.IsWindows)
                return Current.Foreground;
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
                return false;
            if (foreground == _hwnd)
                return true;
            GetWindowThreadProcessId(foreground, out uint pid);
            return pid != 0 && pid == _pid;
        }

        public static bool IsHiddenShellForeground(IntPtr foreground, IntPtr roblox)
        {
            if (!Voidstrap.Utility.Platform.IsWindows || foreground == IntPtr.Zero || roblox == IntPtr.Zero || foreground == roblox)
                return false;
            if (!IsWindow(roblox) || !IsWindowVisible(roblox) || IsIconic(roblox))
                return false;
            if (IsShellWindow(foreground))
                return false;
            if (DwmGetWindowAttribute(foreground, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            return IsOverlayCovering(foreground, roblox);
        }

        private static readonly string[] ShellWindowClasses =
        [
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "XamlExplorerHostIslandWindow",
            "MultitaskingViewFrame",
            "TaskSwitcherWnd",
            "TaskListThumbnailWnd",
            "ForegroundStaging",
            "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland",
            "Windows.UI.Core.CoreWindow",
            "Shell_InputSwitchTopLevelWindow",
            "Progman",
            "WorkerW",
        ];

        [ThreadStatic]
        private static char[]? _shellClassName;

        private static bool IsShellWindow(IntPtr hwnd)
        {
            char[] buffer = _shellClassName ??= new char[64];
            int length = Math.Clamp(GetClassName(hwnd, buffer, buffer.Length), 0, buffer.Length);
            ReadOnlySpan<char> name = buffer.AsSpan(0, length);
            foreach (string shellClass in ShellWindowClasses)
            {
                if (name.SequenceEqual(shellClass))
                    return true;
            }
            return false;
        }

        private static bool IsOverlayCovering(IntPtr foreground, IntPtr roblox)
        {
            long exStyle = GetWindowLongPtr(foreground, GwlExStyle).ToInt64();
            if ((exStyle & WsExTopmost) == 0 || (exStyle & (WsExLayered | WsExToolWindow | WsExNoActivate | WsExTransparent)) == 0)
                return false;
            if (!GetWindowRect(foreground, out RECT overlay) || !GetWindowRect(roblox, out RECT game))
                return false;
            int width = Math.Min(overlay.Right, game.Right) - Math.Max(overlay.Left, game.Left);
            int height = Math.Min(overlay.Bottom, game.Bottom) - Math.Max(overlay.Top, game.Top);
            return width > 0 && height > 0;
        }

        public static bool IsProcessForeground(int processId)
        {
            if (processId <= 0)
                return false;
            if (Voidstrap.Utility.Platform.IsMacOS)
                return Voidstrap.Platform.MacOS.MacOSOverlayWindow.FrontmostWindowOwner() == processId;
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                return Voidstrap.Platform.Linux.LinuxWindowInterop.IsRuntimeWindowActive();
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
                return false;
            GetWindowThreadProcessId(foreground, out uint processIdAtForeground);
            if (processIdAtForeground == (uint)processId)
                return true;
            return _pid == (uint)processId && IsHiddenShellForeground(foreground, _hwnd);
        }

        private static readonly HashSet<uint> _findPids = new HashSet<uint>();
        private static EnumWindowsProc? _enumProc;
        private static readonly char[] _className = new char[64];
        private static IntPtr _findBest;
        private static uint _findBestPid;
        private static long _findBestArea;

        private static IntPtr FindRobloxWindow(out uint pid)
        {
            pid = 0;

            _findPids.Clear();
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName("RobloxPlayerBeta");
            }
            catch
            {
                return IntPtr.Zero;
            }
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        _findPids.Add((uint)process.Id);
                    }
                    catch { }
                }
            }
            finally
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch { }
                }
            }
            if (_findPids.Count == 0)
                return IntPtr.Zero;

            _findBest = IntPtr.Zero;
            _findBestPid = 0;
            _findBestArea = 0;

            if (_enumProc == null)
                _enumProc = EnumWindowCallback;
            try
            {
                _ = EnumWindows(Marshal.GetFunctionPointerForDelegate(_enumProc), IntPtr.Zero);
            }
            catch { }

            pid = _findBestPid;
            return _findBest;
        }

        private static bool EnumWindowCallback(IntPtr hwnd, IntPtr lparam)
        {
            try
            {
                return InspectWindow(hwnd);
            }
            catch
            {
                return true;
            }
        }

        private static bool InspectWindow(IntPtr hwnd)
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out uint wpid);
            if (wpid == 0 || !_findPids.Contains(wpid))
                return true;

            int classLength = GetClassName(hwnd, _className, _className.Length);
            if (!_className.AsSpan(0, Math.Clamp(classLength, 0, _className.Length)).SequenceEqual("WINDOWSCLIENT"))
                return true;

            if (!GetClientRect(hwnd, out RECT rc))
                return true;
            long area = (long)(rc.Right - rc.Left) * (rc.Bottom - rc.Top);
            if (area > _findBestArea)
            {
                _findBestArea = area;
                _findBest = hwnd;
                _findBestPid = wpid;
            }
            return true;
        }

        private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lparam);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool EnumWindows(IntPtr callback, IntPtr lparam);

        [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);

        [LibraryImport("user32.dll")]
        private static partial IntPtr SetWinEventHook(
            uint eventMin,
            uint eventMax,
            IntPtr module,
            WinEventProc callback,
            uint pid,
            uint thread,
            uint flags
        );

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool UnhookWinEvent(IntPtr hook);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetClientRect(IntPtr hwnd, out RECT rect);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool ClientToScreen(IntPtr hwnd, ref POINT point);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsWindow(IntPtr hwnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsWindowVisible(IntPtr hwnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsIconic(IntPtr hwnd);

        private const int DwmwaCloaked = 14;

        private const int GwlExStyle = -20;
        private const long WsExTopmost = 0x8;
        private const long WsExTransparent = 0x20;
        private const long WsExToolWindow = 0x80;
        private const long WsExLayered = 0x80000;
        private const long WsExNoActivate = 0x8000000;

        [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static partial IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [LibraryImport("dwmapi.dll")]
        private static partial int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        [LibraryImport("user32.dll")]
        private static partial IntPtr GetForegroundWindow();

        [LibraryImport("user32.dll")]
        private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        [StructLayout(LayoutKind.Sequential)]
        private partial struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private partial struct POINT
        {
            public int X;
            public int Y;
        }
    }

    internal enum RobloxOverlayPlacement
    {
        Fill,
        Center,
        TopRight,
        BottomCenter,
        TopStrip,
        BottomStrip,
        LeftStrip,
        RightStrip,
    }

    internal sealed partial class RobloxOverlayAnchor : IDisposable
    {
        private const int SWP_NOACTIVATE = 0x0010;
        private const int SWP_NOZORDER = 0x0004;
        private const int SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private readonly Window _window;
        private readonly bool _hideWhenUnfocused;
        private readonly bool _keepZOrder;
        private readonly RobloxOverlayPlacement _placement;
        private readonly Func<RobloxWindowRect, double, double, int, int, (int Left, int Top)>? _customPosition;
        private readonly Func<RobloxWindowRect, RobloxWindowRect>? _area;
        private readonly IDisposable _trackerLease;
        private readonly object _applySync = new object();
        private IntPtr _hwnd;
        private bool _disposed;
        private bool _sourceReady;
        private RobloxWindowRect _pendingRect;
        private int _applyPending;

        public RobloxOverlayAnchor(
            Window window,
            bool hideWhenUnfocused = true,
            RobloxOverlayPlacement placement = RobloxOverlayPlacement.Fill,
            bool keepZOrder = false,
            Func<RobloxWindowRect, double, double, int, int, (int Left, int Top)>? customPosition = null,
            Func<RobloxWindowRect, RobloxWindowRect>? area = null
        )
        {
            _window = window;
            _hideWhenUnfocused = hideWhenUnfocused;
            _keepZOrder = keepZOrder;
            _placement = placement;
            _customPosition = customPosition;
            _area = area;
            if (Voidstrap.Utility.Platform.IsMacOS)
            {
                _window.WindowStartupLocation = WindowStartupLocation.Manual;
                _window.ShowActivated = false;
                _window.ShowInTaskbar = false;
                _window.Topmost = true;
                Voidstrap.UI.PortableOverlay.Prepare(_window);
            }
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                _window.WindowStartupLocation = WindowStartupLocation.Manual;
                _window.Left = LinuxParkedPosition;
                _window.Top = LinuxParkedPosition;
                _window.ShowActivated = false;
                _window.ShowInTaskbar = false;
                _window.Topmost = true;
                Voidstrap.UI.LinuxTextGuard.SetPreserveCompactLayout(_window, true);
            }

            _window.SourceInitialized += OnSourceInitialized;
            _window.Loaded += OnWindowLoaded;
            _window.Closed += OnWindowClosed;

            RobloxWindowTracker.Changed += OnTrackerChanged;
            _trackerLease = RobloxWindowTracker.Acquire();
            _hwnd = Voidstrap.UI.PortableOverlay.Active
                ? Voidstrap.UI.PortableOverlay.Handle(_window)
                : new WindowInteropHelper(_window).Handle;
            _sourceReady = _hwnd != IntPtr.Zero;
            if (_sourceReady)
                OverlayDiagnostics.RegisterOverlayHandle(_hwnd);
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _sourceReady = true;
            _hwnd = Voidstrap.UI.PortableOverlay.Active
                ? Voidstrap.UI.PortableOverlay.Handle(_window)
                : new WindowInteropHelper(_window).Handle;
            OverlayDiagnostics.RegisterOverlayHandle(_hwnd);
            Apply(RobloxWindowTracker.Current);
        }

        private void OnWindowClosed(object? sender, EventArgs e) => Dispose();

        private void OnWindowLoaded(object? sender, RoutedEventArgs e) => Refresh();

        private void OnTrackerChanged(object? sender, RobloxWindowRect rect)
        {
            if (_disposed || _window.Dispatcher.HasShutdownStarted || _window.Dispatcher.HasShutdownFinished)
                return;

            if (!_window.Dispatcher.CheckAccess())
            {
                lock (_applySync)
                    _pendingRect = rect;
                if (Interlocked.Exchange(ref _applyPending, 1) != 0)
                    return;
                try
                {
                    _window.Dispatcher.BeginInvoke(RobloxWindowTracker.FollowPriority, new Action(FlushApply));
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Exchange(ref _applyPending, 0);
                }
                return;
            }
            Apply(rect);
        }

        private void FlushApply()
        {
            Interlocked.Exchange(ref _applyPending, 0);
            RobloxWindowRect rect;
            lock (_applySync)
                rect = _pendingRect;
            Apply(rect);
        }

        public void Refresh()
        {
            if (_disposed || (!_sourceReady && _hwnd == IntPtr.Zero))
                return;
            OnTrackerChanged(null, RobloxWindowTracker.Current);
        }

        private void Apply(RobloxWindowRect rect)
        {
            if (_disposed || !_sourceReady || _window.Dispatcher.HasShutdownStarted || _window.Dispatcher.HasShutdownFinished)
                return;

            if (_area != null)
                rect = _area(rect);

            if (Voidstrap.Utility.Platform.IsMacOS)
            {
                if (_window is Voidstrap.UI.Elements.Overlay.SessionDock)
                {
                    if (rect.Valid && rect.Foreground)
                    {
                        int dockWidth = Math.Max(
                            1,
                            (int)
                                Math.Ceiling(
                                    ResolveLogicalLength(_window.Width, _window.ActualWidth, _window.DesiredSize.Width, _window.MinWidth)
                                )
                        );
                        int dockHeight = Math.Max(
                            1,
                            (int)
                                Math.Ceiling(
                                    ResolveLogicalLength(
                                        _window.Height,
                                        _window.ActualHeight,
                                        _window.DesiredSize.Height,
                                        _window.MinHeight
                                    )
                                )
                        );
                        (int macLeft, int macTop) =
                            _customPosition != null
                                ? _customPosition(rect, 1d, 1d, dockWidth, dockHeight)
                                : (
                                    rect.Left + Math.Max(0, (rect.Width - dockWidth) / 2),
                                    rect.Top + Math.Max(0, rect.Height - dockHeight - 10)
                                );
                        Voidstrap.UI.PortableOverlay.Place(_window, macLeft, macTop, _window.Width, _window.Height, raise: !_keepZOrder);
                    }
                    else if (_window.IsVisible)
                        _window.Hide();
                }
                else
                    ApplyMac(rect);
                return;
            }

            if (_hwnd == IntPtr.Zero && !Voidstrap.Utility.Platform.UsesLinuxHost)
                return;

            try
            {
                if (!rect.Valid || (_hideWhenUnfocused && !rect.Foreground))
                {
                    if (Voidstrap.Utility.Platform.UsesLinuxHost)
                    {
                        if (!rect.Valid && TryApplyLinuxCenterFallback())
                            return;
                        ParkLinuxOverlay();
                        return;
                    }

                    if (_window.IsVisible)
                        _window.Hide();
                    return;
                }

                if (!_window.IsVisible)
                    _window.Show();

                int width = rect.Width;
                int height = rect.Height;
                int left = rect.Left;
                int top = rect.Top;
                if (_placement != RobloxOverlayPlacement.Fill)
                {
                    DpiScale dpi = VisualTreeHelper.GetDpi(_window);
                    double logicalWidth = ResolveLogicalLength(
                        _window.Width,
                        _window.ActualWidth,
                        _window.DesiredSize.Width,
                        _window.MinWidth
                    );
                    double logicalHeight = ResolveLogicalLength(
                        _window.Height,
                        _window.ActualHeight,
                        _window.DesiredSize.Height,
                        _window.MinHeight
                    );
                    double scaleX = Voidstrap.Utility.Platform.UsesLinuxHost ? 1d : dpi.DpiScaleX;
                    double scaleY = Voidstrap.Utility.Platform.UsesLinuxHost ? 1d : dpi.DpiScaleY;
                    (left, top, width, height) = Arrange(
                        rect,
                        scaleX,
                        scaleY,
                        Math.Max(1, (int)Math.Ceiling(logicalWidth * scaleX - 0.01)),
                        Math.Max(1, (int)Math.Ceiling(logicalHeight * scaleY - 0.01))
                    );
                }
                if (Voidstrap.Utility.Platform.UsesLinuxHost)
                {
                    ApplyLinuxGeometry(left, top, Math.Max(1, width), Math.Max(1, height));
                    return;
                }
                SetWindowPos(
                    _hwnd,
                    HWND_TOPMOST,
                    left,
                    top,
                    width,
                    height,
                    (uint)(SWP_NOACTIVATE | SWP_SHOWWINDOW | (_keepZOrder ? SWP_NOZORDER : 0))
                );
            }
            catch (InvalidOperationException) { }
        }

        private bool FollowsSize =>
            _placement
                is RobloxOverlayPlacement.Fill
                    or RobloxOverlayPlacement.TopStrip
                    or RobloxOverlayPlacement.BottomStrip
                    or RobloxOverlayPlacement.LeftStrip
                    or RobloxOverlayPlacement.RightStrip;

        private (int Left, int Top, int Width, int Height) Arrange(in RobloxWindowRect rect, double scaleX, double scaleY, int width, int height)
        {
            if (_customPosition != null)
            {
                (int left, int top) = _customPosition(rect, scaleX, scaleY, width, height);
                return (left, top, width, height);
            }

            int horizontalMargin = Math.Max(1, (int)Math.Round(12 * scaleX));
            int verticalMargin = Math.Max(1, (int)Math.Round(10 * scaleY));
            int right = rect.Left + rect.Width - width;
            int bottom = rect.Top + rect.Height - height;
            return _placement switch
            {
                RobloxOverlayPlacement.Center => (
                    rect.Left + (rect.Width - width) / 2,
                    rect.Top + (rect.Height - height) / 2,
                    width,
                    height
                ),
                RobloxOverlayPlacement.BottomCenter => (
                    rect.Left + Math.Max(0, (rect.Width - width) / 2),
                    Math.Max(rect.Top, bottom - verticalMargin),
                    width,
                    height
                ),
                RobloxOverlayPlacement.TopStrip => (rect.Left, rect.Top, rect.Width, height),
                RobloxOverlayPlacement.BottomStrip => (rect.Left, bottom, rect.Width, height),
                RobloxOverlayPlacement.LeftStrip => (rect.Left, rect.Top, width, rect.Height),
                RobloxOverlayPlacement.RightStrip => (right, rect.Top, width, rect.Height),
                _ => (right - horizontalMargin, rect.Top + verticalMargin, width, height),
            };
        }

        private nint _macWindow;

        private bool _macShown;

        private DispatcherTimer? _macRetry;

        private int _macRetryAttempts;

        private void ApplyMac(RobloxWindowRect rect)
        {
            nint native = _macWindow;
            if (!Voidstrap.Platform.MacOS.MacOSOverlayWindow.IsWindow(native))
            {
                native = Voidstrap.UI.MacWindowMode.ResolveNativeWindow(_window);
                if (native == 0)
                {
                    ArmMacRetry();
                    return;
                }
                _macWindow = native;
                StopMacRetry();
                Voidstrap.Platform.MacOS.MacOSOverlayWindow.Configure(native, true);
                App.Logger?.WriteLine("RobloxOverlayAnchor", "Attached the macOS overlay " + _window.Title + " to the Roblox window");
            }

            if (!rect.Valid || (_hideWhenUnfocused && !rect.Foreground))
            {
                if (_window.IsVisible)
                    _window.Hide();
                if (Voidstrap.Platform.MacOS.MacOSOverlayWindow.IsWindow(native))
                    Voidstrap.Platform.MacOS.MacOSOverlayWindow.Hide(native);
                _macShown = false;
                return;
            }

            int width = rect.Width;
            int height = rect.Height;
            int left = rect.Left;
            int top = rect.Top;
            if (_placement != RobloxOverlayPlacement.Fill)
            {
                width = Math.Max(
                    1,
                    (int)Math.Ceiling(ResolveLogicalLength(_window.Width, _window.ActualWidth, _window.DesiredSize.Width, _window.MinWidth))
                );
                height = Math.Max(
                    1,
                    (int)
                        Math.Ceiling(
                            ResolveLogicalLength(_window.Height, _window.ActualHeight, _window.DesiredSize.Height, _window.MinHeight)
                        )
                );
                (left, top, width, height) = Arrange(rect, 1d, 1d, width, height);
            }

            if (!(Math.Abs(_window.Left - left) <= 0.5))
                _window.Left = left;
            if (!(Math.Abs(_window.Top - top) <= 0.5))
                _window.Top = top;
            if (FollowsSize)
            {
                if (!(Math.Abs(_window.Width - width) <= 0.5))
                    _window.Width = width;
                if (!(Math.Abs(_window.Height - height) <= 0.5))
                    _window.Height = height;
            }
            if (!_window.IsVisible)
                _window.Show();
            native = Voidstrap.UI.PortableOverlay.Handle(_window);
            if (native == 0)
            {
                ArmMacRetry();
                return;
            }
            _macWindow = native;
            Voidstrap.UI.PortableOverlay.MarkPassive(_window);
            Voidstrap.Platform.MacOS.MacOSOverlayWindow.Configure(native, true);
            Voidstrap.Platform.MacOS.MacOSOverlayWindow.MoveTo(native, left, top, width, height);
            if (!_macShown)
            {
                Voidstrap.Platform.MacOS.MacOSOverlayWindow.ShowWithoutActivating(native);
                _macShown = true;
            }
        }

        private void ArmMacRetry()
        {
            if (_disposed || _macRetry != null || _macRetryAttempts > 40)
                return;
            _macRetry = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(500),
            };
            _macRetry.Tick += OnMacRetryTick;
            _macRetry.Start();
        }

        private void StopMacRetry()
        {
            if (_macRetry == null)
                return;
            _macRetry.Stop();
            _macRetry.Tick -= OnMacRetryTick;
            _macRetry = null;
        }

        private void OnMacRetryTick(object? sender, EventArgs e)
        {
            if (_disposed || ++_macRetryAttempts > 40)
            {
                StopMacRetry();
                return;
            }
            Apply(RobloxWindowTracker.Current);
        }

        private nint _linuxHandle;

        private nint ResolveLinuxHandle()
        {
            if (_linuxHandle != 0 && Voidstrap.Platform.Linux.LinuxWindowInterop.IsLiveWindow(_linuxHandle))
                return _linuxHandle;
            if (_hwnd != IntPtr.Zero && Voidstrap.Platform.Linux.LinuxWindowInterop.IsLiveWindow(_hwnd))
            {
                _linuxHandle = _hwnd;
                return _linuxHandle;
            }

            string title = _window.Title;

            if (string.IsNullOrWhiteSpace(title))
                return 0;

            _linuxHandle = Voidstrap.Platform.Linux.LinuxWindowInterop.FindOwnWindowByTitle(title);
            return _linuxHandle;
        }

        private bool _linuxPrepared;

        private const int LinuxParkedPosition = -32000;

        private bool _linuxParked;
        private (nint Handle, int Left, int Top, int Width, int Height)? _lastLinuxGeometry;

        private bool TryApplyLinuxCenterFallback()
        {
            if (
                _placement != RobloxOverlayPlacement.Center
                || !OverlayHub.InGame
                || !Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetScreenBounds(out int screenWidth, out int screenHeight)
            )
                return false;

            double logicalWidth = ResolveLogicalLength(_window.Width, _window.ActualWidth, _window.DesiredSize.Width, _window.MinWidth);
            double logicalHeight = ResolveLogicalLength(
                _window.Height,
                _window.ActualHeight,
                _window.DesiredSize.Height,
                _window.MinHeight
            );
            int width = Math.Max(1, (int)Math.Ceiling(logicalWidth));
            int height = Math.Max(1, (int)Math.Ceiling(logicalHeight));
            RobloxWindowRect screenRect = new(0, 0, 0, screenWidth, screenHeight, true, true);
            (int left, int top) =
                _customPosition != null
                    ? _customPosition(screenRect, 1d, 1d, width, height)
                    : ((screenWidth - width) / 2, (screenHeight - height) / 2);
            ApplyLinuxGeometry(left, top, width, height);
            return true;
        }

        private void ParkLinuxOverlay()
        {
            if (_window is Voidstrap.UI.Elements.Crosshair.CrosshairWindow crosshair)
                crosshair.SetLinuxPresentation(false);
            if (_linuxParked)
                return;

            nint handle = ResolveLinuxHandle();

            if (handle == 0)
            {
                ArmLinuxRetry();
                return;
            }

            if (Voidstrap.Platform.Linux.LinuxWindowInterop.TryMoveResize(handle, LinuxParkedPosition, LinuxParkedPosition, 1, 1))
            {
                _lastLinuxGeometry = null;
                SyncLinuxWindowBounds(LinuxParkedPosition, LinuxParkedPosition, 0, 0, false);
                _linuxParked = true;
                StopLinuxRetry();
                return;
            }

            ArmLinuxRetry();
        }

        private const int MaxLinuxRetries = 60;

        private DispatcherTimer? _linuxRetryTimer;

        private int _linuxRetryAttempts;

        private void ArmLinuxRetry()
        {
            if (_disposed || _linuxRetryTimer != null)
                return;

            _linuxRetryTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(150),
            };
            _linuxRetryTimer.Tick += OnLinuxRetryTick;
            _linuxRetryTimer.Start();
        }

        private void StopLinuxRetry()
        {
            _linuxRetryAttempts = 0;
            if (_linuxRetryTimer == null)
                return;

            _linuxRetryTimer.Stop();
            _linuxRetryTimer.Tick -= OnLinuxRetryTick;
            _linuxRetryTimer = null;
        }

        private void OnLinuxRetryTick(object? sender, EventArgs e)
        {
            if (_disposed)
            {
                StopLinuxRetry();
                return;
            }

            _linuxRetryAttempts++;
            if (_linuxRetryAttempts > MaxLinuxRetries)
            {
                StopLinuxRetry();
                App.Logger?.WriteWarning("RobloxOverlayAnchor", "The overlay surface never became addressable for " + _window.Title);
                return;
            }

            int attempts = _linuxRetryAttempts;
            StopLinuxRetry();
            _linuxRetryAttempts = attempts;
            Apply(RobloxWindowTracker.Current);
        }

        private void ApplyLinuxGeometry(int left, int top, int width, int height)
        {
            nint handle = ResolveLinuxHandle();

            if (handle == 0)
            {
                ArmLinuxRetry();
                return;
            }

            if (!_linuxPrepared)
                _linuxPrepared = Voidstrap.Platform.Linux.LinuxWindowInterop.TryPrepareOverlayWindow(handle);

            if (
                !_linuxParked
                && _lastLinuxGeometry is { } previous
                && previous.Handle == handle
                && previous.Left == left
                && previous.Top == top
                && previous.Width == width
                && previous.Height == height
            )
            {
                StopLinuxRetry();
                if (_window is Voidstrap.UI.Elements.Crosshair.CrosshairWindow visibleCrosshair)
                    visibleCrosshair.SetLinuxPresentation(true);
                return;
            }

            if (!Voidstrap.Platform.Linux.LinuxWindowInterop.TryMoveResize(handle, left, top, width, height))
            {
                _lastLinuxGeometry = null;
                if (_window is Voidstrap.UI.Elements.Crosshair.CrosshairWindow hiddenCrosshair)
                    hiddenCrosshair.SetLinuxPresentation(false);
                ArmLinuxRetry();
                return;
            }
            _lastLinuxGeometry = (handle, left, top, width, height);
            if (!_keepZOrder)
                Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetAlwaysOnTop(handle);
            SyncLinuxWindowBounds(left, top, width, height, FollowsSize);
            ReportLinuxGeometry(handle, left, top, width, height);
            _linuxParked = false;
            StopLinuxRetry();
            if (_window is Voidstrap.UI.Elements.Crosshair.CrosshairWindow crosshair)
                crosshair.SetLinuxPresentation(true);
        }

        private void SyncLinuxWindowBounds(int left, int top, int width, int height, bool size)
        {
            if (!(Math.Abs(_window.Left - left) <= 0.5))
                _window.Left = left;
            if (!(Math.Abs(_window.Top - top) <= 0.5))
                _window.Top = top;
            if (!size)
                return;
            if (!(Math.Abs(_window.Width - width) <= 0.5))
                _window.Width = width;
            if (!(Math.Abs(_window.Height - height) <= 0.5))
                _window.Height = height;
        }

        private long _lastGeometryReport;

        private void ReportLinuxGeometry(nint handle, int left, int top, int width, int height)
        {
            long now = Environment.TickCount64;
            if (now - _lastGeometryReport < 4000)
                return;

            _lastGeometryReport = now;
            bool read = Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetWindowGeometry(
                handle,
                out int actualLeft,
                out int actualTop,
                out int actualWidth,
                out int actualHeight
            );
            App.Logger?.WriteLine(
                "RobloxOverlayAnchor",
                _window.Title
                    + " asked for "
                    + left
                    + ","
                    + top
                    + " "
                    + width
                    + "x"
                    + height
                    + (
                        read
                            ? ", landed at " + actualLeft + "," + actualTop + " " + actualWidth + "x" + actualHeight
                            : ", geometry unreadable"
                    )
                    + ", prepared "
                    + _linuxPrepared
                    + ", reparented "
                    + Voidstrap.Platform.Linux.LinuxWindowInterop.IsReparentedWindow(handle)
            );
        }

        private static double ResolveLogicalLength(double configured, double actual, double desired, double minimum)
        {
            double value = !double.IsNaN(configured) && configured > 0 ? configured : actual;
            if (value <= 0)
                value = desired;
            if (value <= 0)
                value = minimum;
            return Math.Max(1, value);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Interlocked.Exchange(ref _applyPending, 0);
            StopLinuxRetry();
            StopMacRetry();

            RobloxWindowTracker.Changed -= OnTrackerChanged;
            _trackerLease.Dispose();
            OverlayDiagnostics.UnregisterOverlayHandle(_hwnd);
            if (Voidstrap.Utility.Platform.IsMacOS)
                Voidstrap.UI.PortableOverlay.Release(_window);
            if (_linuxHandle != 0 && _linuxHandle != _hwnd)
                OverlayDiagnostics.UnregisterOverlayHandle(_linuxHandle);
            _window.SourceInitialized -= OnSourceInitialized;
            _window.Loaded -= OnWindowLoaded;
            _window.Closed -= OnWindowClosed;
        }

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    }
}
