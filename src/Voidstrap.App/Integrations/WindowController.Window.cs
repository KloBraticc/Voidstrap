using System.Runtime.InteropServices;
using RobloxFullscreen = Voidstrap.Integrations.Fullscreen.RobloxFullscreen;

namespace Voidstrap.Integrations;

public sealed partial class WindowController
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const nint WS_EX_LAYERED = 0x00080000;
    private const nint WS_CAPTION = 0x00C00000;
    private const nint WS_FRAME = WS_CAPTION | 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000;
    private const uint LWA_COLORKEY = 0x00000001;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint SWP_NOSENDCHANGING = 0x0400;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private const uint SWP_KEEP = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
    private const uint MONITOR_DEFAULTTONULL = 0;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint WPF_RESTORETOMAXIMIZED = 2;
    private const uint WPF_ASYNCWINDOWPLACEMENT = 4;
    private const uint SW_SHOWMAXIMIZED = 3;
    private const uint SW_SHOWNOACTIVATE = 4;
    private const uint SW_SHOWMINNOACTIVE = 7;
    private const uint RDW_REPAINT = 0x0001 | 0x0004 | 0x0080 | 0x0400;

    private IntPtr _hwnd;
    private bool _boundsTaken;
    private Rect _originalBounds;
    private bool _originalMaximized;
    private IntPtr _monitor;
    private Rect _target;
    private bool _frameTaken;
    private nint _frameStyle;
    private bool _layerTaken;
    private bool _wasLayered;
    private uint _originalColor;
    private byte _originalAlpha;
    private uint _originalLayerFlags;
    private string? _shownTitle;
    private bool _startedFullscreen;

    private bool Untouched => !_boundsTaken && !_frameTaken && !_layerTaken && _shownTitle == null;

    [StructLayout(LayoutKind.Sequential)]
    private record struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;

        public readonly Rect Offset(int x, int y) => new() { Left = Left + x, Top = Top + y, Right = Right + x, Bottom = Bottom + y };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds;
        public Rect WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Size;
        public uint Flags;
        public uint ShowCommand;
        public int MinimizedX;
        public int MinimizedY;
        public int MaximizedX;
        public int MaximizedY;
        public Rect Normal;
    }

    private bool Apply(in Request wanted)
    {
        const string LOG_IDENT = "WindowController::Apply";
        bool idle = !wanted.HasBounds && !wanted.Borderless && wanted.Title == null && wanted.Solid;
        if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd))
        {
            Forget();
            _hwnd = idle ? IntPtr.Zero : _findWindow();
            if (_hwnd == IntPtr.Zero)
                return idle;
        }
        bool untouched = Untouched;
        if (idle && untouched)
            return true;
        if (untouched)
        {
            _startedFullscreen = CoversMonitor();
            App.Logger.WriteLine(LOG_IDENT, "The game is changing the Roblox window");
        }

        ApplyTitle(wanted.Title);
        ApplyTransparency(wanted);
        bool settled = ApplyFrame(wanted.Borderless);
        settled &= wanted.HasBounds ? ApplyBounds(wanted) : RestoreBounds();

        if (idle && settled)
            App.Logger.WriteLine(LOG_IDENT, "The Roblox window is back to how it was");
        return settled;
    }

    private void Forget()
    {
        _boundsTaken = false;
        _frameTaken = false;
        _layerTaken = false;
        _shownTitle = null;
        RobloxFullscreen.Yield(false);
    }

    private void ApplyTitle(string? title)
    {
        if (_shownTitle == title)
            return;
        _setTitle(_hwnd, title);
        _shownTitle = title;
    }

    private void ApplyTransparency(in Request wanted)
    {
        nint style = GetWindowLongPtrW(_hwnd, GWL_EXSTYLE);
        bool layered = (style & WS_EX_LAYERED) != 0;
        if (wanted.Solid)
        {
            if (!_layerTaken)
                return;
            _layerTaken = false;
            if (_wasLayered)
            {
                SetLayeredWindowAttributes(_hwnd, _originalColor, _originalAlpha, _originalLayerFlags);
                return;
            }
            SetWindowLongPtrW(_hwnd, GWL_EXSTYLE, style & ~WS_EX_LAYERED);
            RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, RDW_REPAINT);
            return;
        }
        if (!_layerTaken)
        {
            _wasLayered = layered && GetLayeredWindowAttributes(_hwnd, out _originalColor, out _originalAlpha, out _originalLayerFlags);
            _layerTaken = true;
        }
        if (!layered)
            SetWindowLongPtrW(_hwnd, GWL_EXSTYLE, style | WS_EX_LAYERED);
        byte alpha = (byte)Math.Max(MinAlpha, Math.Round(Math.Clamp(wanted.Transparency ?? 1, 0, 1) * byte.MaxValue));
        SetLayeredWindowAttributes(_hwnd, wanted.Color ?? 0, alpha, wanted.ColorKey ? LWA_COLORKEY : LWA_ALPHA);
    }

    private bool ApplyFrame(bool borderless)
    {
        nint style = GetWindowLongPtrW(_hwnd, GWL_STYLE);
        if (borderless)
        {
            if (!_frameTaken)
            {
                _frameStyle = style & WS_FRAME;
                _frameTaken = true;
            }
            if ((style & WS_FRAME) != 0)
                SetFrame(style & ~WS_FRAME);
            return true;
        }
        if (!_frameTaken)
            return true;
        if (EnteredFullscreen())
            return false;
        SetFrame(style | _frameStyle);
        _frameTaken = false;
        return true;
    }

    private void SetFrame(nint style)
    {
        SetWindowLongPtrW(_hwnd, GWL_STYLE, style);
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_KEEP | SWP_NOMOVE | SWP_NOSIZE | SWP_FRAMECHANGED);
    }

    private bool ApplyBounds(in Request wanted)
    {
        if (!_boundsTaken)
        {
            RobloxFullscreen.Yield(true);
            (_originalBounds, _originalMaximized) = ReadBounds(_hwnd);
            _monitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            _boundsTaken = true;
        }
        if (!TryGetMonitor(_monitor, out MonitorInfo monitor))
        {
            _monitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            if (!TryGetMonitor(_monitor, out monitor))
                return false;
        }
        Rect current = ReadBounds(_hwnd).Bounds;
        Rect screen = monitor.Bounds;
        double scaleX = wanted.ScaleWidth is double scaleWidth ? screen.Width / scaleWidth : 1;
        double scaleY = wanted.ScaleHeight is double scaleHeight ? screen.Height / scaleHeight : 1;
        int width = Fit(wanted.Width * scaleX ?? current.Width, MinWidth, GetSystemMetrics(78));
        int height = Fit(wanted.Height * scaleY ?? current.Height, MinHeight, GetSystemMetrics(79));
        int left = Fit(screen.Left + wanted.X * scaleX ?? current.Left, screen.Left + MinWidth - width, screen.Right - MinWidth);
        int top = Fit(screen.Top + wanted.Y * scaleY ?? current.Top, screen.Top + MinHeight - height, screen.Bottom - MinHeight);
        _target = new Rect { Left = left, Top = top, Right = left + width, Bottom = top + height };
        Place(_hwnd, _target, false);
        return true;
    }

    private static int Fit(double value, int minimum, int maximum)
    {
        return double.IsNaN(value) ? minimum : (int)Math.Round(Math.Clamp(value, minimum, Math.Max(minimum, maximum)));
    }

    private bool RestoreBounds()
    {
        if (!_boundsTaken)
            return true;
        if (EnteredFullscreen())
            return false;
        Rect bounds = _originalBounds;
        if (MonitorFromRect(bounds, MONITOR_DEFAULTTONULL) == IntPtr.Zero && TryGetMonitor(MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST), out MonitorInfo monitor))
            bounds = bounds.Offset(monitor.WorkArea.Left - bounds.Left, monitor.WorkArea.Top - bounds.Top);
        Place(_hwnd, bounds, _originalMaximized || IsZoomed(_hwnd));
        _boundsTaken = false;
        RobloxFullscreen.Yield(false);
        return true;
    }

    internal static bool FillsScreen(IntPtr hwnd)
    {
        if ((GetWindowLongPtrW(hwnd, GWL_STYLE) & WS_CAPTION) == WS_CAPTION)
            return false;
        Rect bounds = ReadBounds(hwnd).Bounds;
        return TryGetMonitor(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), out MonitorInfo monitor)
            && bounds.Left <= monitor.Bounds.Left
            && bounds.Top <= monitor.Bounds.Top
            && bounds.Right >= monitor.Bounds.Right
            && bounds.Bottom >= monitor.Bounds.Bottom;
    }

    internal static void FillScreen(IntPtr hwnd, DisplayInfo screen)
    {
        Rect bounds = new() { Right = screen.Width, Bottom = screen.Height };
        Place(hwnd, bounds.Offset(screen.X, screen.Y), false, SWP_ASYNCWINDOWPOS, WPF_ASYNCWINDOWPLACEMENT);
    }

    private static void Place(IntPtr hwnd, in Rect bounds, bool maximized, uint moveFlags = 0, uint placementFlags = 0)
    {
        bool minimized = IsIconic(hwnd);
        if (minimized || maximized || IsZoomed(hwnd))
        {
            WindowPlacement placement = new() { Size = Marshal.SizeOf<WindowPlacement>() };
            GetWindowPlacement(hwnd, ref placement);
            (int x, int y) = WorkspaceOffset(MonitorFromRect(bounds, MONITOR_DEFAULTTONEAREST));
            placement.Normal = bounds.Offset(-x, -y);
            placement.Flags = placementFlags | (minimized && maximized ? WPF_RESTORETOMAXIMIZED : 0);
            placement.ShowCommand =
                minimized ? SW_SHOWMINNOACTIVE
                : maximized ? SW_SHOWMAXIMIZED
                : SW_SHOWNOACTIVATE;
            SetWindowPlacement(hwnd, placement);
        }
        if (minimized || maximized || (GetWindowRect(hwnd, out Rect current) && current == bounds))
            return;
        SetWindowPos(hwnd, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_KEEP | SWP_NOSENDCHANGING | moveFlags);
    }

    private static (Rect Bounds, bool Maximized) ReadBounds(IntPtr hwnd)
    {
        bool minimized = IsIconic(hwnd);
        bool maximized = IsZoomed(hwnd);
        if (!minimized && !maximized && GetWindowRect(hwnd, out Rect bounds))
            return (bounds, false);
        WindowPlacement placement = new() { Size = Marshal.SizeOf<WindowPlacement>() };
        GetWindowPlacement(hwnd, ref placement);
        (int x, int y) = WorkspaceOffset(MonitorFromRect(placement.Normal, MONITOR_DEFAULTTONEAREST));
        return (placement.Normal.Offset(x, y), maximized || (placement.Flags & WPF_RESTORETOMAXIMIZED) != 0);
    }

    private static (int X, int Y) WorkspaceOffset(IntPtr monitor)
    {
        return TryGetMonitor(monitor, out MonitorInfo info)
            ? (info.WorkArea.Left - info.Bounds.Left, info.WorkArea.Top - info.Bounds.Top)
            : (0, 0);
    }

    private bool EnteredFullscreen()
    {
        return !_startedFullscreen && CoversMonitor() && !(_boundsTaken && GetWindowRect(_hwnd, out Rect current) && current == _target);
    }

    private bool CoversMonitor()
    {
        return (GetWindowLongPtrW(_hwnd, GWL_STYLE) & WS_CAPTION) != WS_CAPTION
            && GetWindowRect(_hwnd, out Rect current)
            && TryGetMonitor(MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST), out MonitorInfo monitor)
            && current == monitor.Bounds;
    }

    private static bool TryGetMonitor(IntPtr monitor, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtrW(IntPtr hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPlacement(IntPtr hWnd, in WindowPlacement placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromRect(in Rect rect, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(IntPtr hWnd);
}
