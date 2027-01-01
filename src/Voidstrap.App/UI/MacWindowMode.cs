using System;
using System.Runtime.CompilerServices;
using System.Windows;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.UI;

internal static class MacWindowMode
{
    private sealed class State
    {
        public MacOSWindow.Rect Restore;
        public bool Maximized;
        public long ChangedAt;
    }

    private static readonly ConditionalWeakTable<Window, State> States = new();

    private sealed class PositionTracker
    {
        private readonly Window _window;
        private long _lastSync;

        public PositionTracker(Window window)
        {
            _window = window;
            _window.PreviewMouseMove += OnPreviewMouseMove;
            _window.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
            _window.Activated += OnActivated;
            _window.Closed += OnClosed;
        }

        private void OnPreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
                Sync(false);
        }

        private void OnPreviewMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => Sync(true);

        private void OnActivated(object? sender, EventArgs e) => Sync(true);

        public void Sync(bool force)
        {
            long now = Environment.TickCount64;
            if (!force && now - _lastSync < 200)
                return;
            _lastSync = now;
            nint native = ResolveNativeWindow(_window);
            if (native == 0 || MacOSWindow.IsMinimized(native))
                return;
            MacOSWindow.Rect frame = MacOSWindow.GetFrame(native);
            double top = MacOSWindow.PrimaryScreenHeight() - (frame.Y + frame.Height);
            if (Math.Abs(_window.Left - frame.X) > 1)
                _window.Left = frame.X;
            if (Math.Abs(_window.Top - top) > 1)
                _window.Top = top;
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _window.PreviewMouseMove -= OnPreviewMouseMove;
            _window.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
            _window.Activated -= OnActivated;
            _window.Closed -= OnClosed;
            Trackers.Remove(_window);
        }
    }

    private static readonly ConditionalWeakTable<Window, PositionTracker> Trackers = new();

    internal static void TrackPosition(Window window)
    {
        if (Trackers.TryGetValue(window, out _))
            return;
        Trackers.Add(window, new PositionTracker(window));
        nint native = ResolveNativeWindow(window);
        if (native != 0 && window.ResizeMode != ResizeMode.NoResize)
            MacOSWindow.EnableMinimize(native);
    }

    private sealed class DragSession
    {
        private const double Threshold = 4;
        private readonly Window _window;
        private readonly UIElement _target;
        private MacOSWindow.Rect _startFrame;
        private (double X, double Y) _startMouse;
        private bool _moving;

        public DragSession(Window window, UIElement target, MacOSWindow.Rect frame)
        {
            _window = window;
            _target = target;
            _startFrame = frame;
            _startMouse = MacOSWindow.MouseLocation();
            _target.PreviewMouseMove += OnMove;
            _target.PreviewMouseLeftButtonUp += OnUp;
            _target.LostMouseCapture += OnLostCapture;
            if (!_target.CaptureMouse())
                End();
        }

        private void OnMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            e.Handled = true;
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            {
                End();
                return;
            }
            nint native = ResolveNativeWindow(_window);
            if (native == 0)
                return;
            (double mouseX, double mouseY) = MacOSWindow.MouseLocation();
            double dx = mouseX - _startMouse.X;
            double dy = mouseY - _startMouse.Y;
            if (!_moving)
            {
                if (Math.Abs(dx) < Threshold && Math.Abs(dy) < Threshold)
                    return;
                _moving = true;
                if (IsMaximized(_window) && RestoreForDrag(_window, default))
                {
                    _startFrame = MacOSWindow.GetFrame(native);
                    _startMouse = (mouseX, mouseY);
                    return;
                }
            }
            MacOSWindow.SetFrame(native, new MacOSWindow.Rect(_startFrame.X + dx, _startFrame.Y + dy, _startFrame.Width, _startFrame.Height), false);
        }

        private void OnUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (_moving)
                e.Handled = true;
            End();
        }

        private void OnLostCapture(object sender, System.Windows.Input.MouseEventArgs e) => End();

        private void End()
        {
            _target.PreviewMouseMove -= OnMove;
            _target.PreviewMouseLeftButtonUp -= OnUp;
            _target.LostMouseCapture -= OnLostCapture;
            if (_target.IsMouseCaptured)
                _target.ReleaseMouseCapture();
            if (Trackers.TryGetValue(_window, out PositionTracker? tracker))
                tracker.Sync(true);
        }
    }

    private static int _dragPathLogged;

    private static void LogDragPath(string message)
    {
        if (System.Threading.Interlocked.Exchange(ref _dragPathLogged, 1) == 0)
            App.Logger?.WriteLine("MacWindowMode", message);
    }

    internal static bool BeginDrag(Window window, UIElement target)
    {
        nint native = ResolveNativeWindow(window);
        if (native == 0)
            return false;
        if (!IsMaximized(window) && MacOSWindow.PerformDrag(native))
        {
            LogDragPath("Windows are dragged natively by macOS");
            return true;
        }
        LogDragPath("Windows are dragged by Voidstrap because macOS had no mouse down event");
        _ = new DragSession(window, target, MacOSWindow.GetFrame(native));
        return true;
    }

    internal static nint ResolveNativeWindow(Window window)
    {
#if CROSSPLAT
		if (System.Windows.Media.ProGPU.ProGpuWpfDiagnostics.TryGetWindowHost(window, out System.Windows.Media.ProGPU.ProGpuWpfWindowHost? host)
			&& host?.SilkWindow?.Native?.Cocoa is { } cocoa
			&& cocoa != 0)
			return cocoa;
#endif
        return 0;
    }

    internal static bool IsMaximized(Window window)
    {
        return States.TryGetValue(window, out State? state) && state.Maximized;
    }

    internal static void Minimize(Window window)
    {
        nint native = ResolveNativeWindow(window);
        if (native == 0)
        {
            App.Logger?.WriteWarning("MacWindowMode::Minimize", "The native window could not be found");
            return;
        }
        MacOSWindow.Minimize(native);
    }

    internal static void ToggleMaximize(Window window)
    {
        if (window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize)
            return;
        nint native = ResolveNativeWindow(window);
        if (native == 0)
        {
            App.Logger?.WriteWarning("MacWindowMode::ToggleMaximize", "The native window could not be found");
            return;
        }
        State state = States.GetValue(window, CreateState);
        MacOSWindow.Rect frame = MacOSWindow.GetFrame(native);
        MacOSWindow.Rect work = MacOSWindow.GetWorkArea(native);
        bool maximize = !state.Maximized && !frame.Matches(LimitToMaxSize(window, work));
        if (maximize)
        {
            state.Restore = frame;
            MacOSWindow.SetFrame(native, LimitToMaxSize(window, work), true);
        }
        else
        {
            MacOSWindow.Rect restore = state.Restore.Width > 0 ? KeepOnScreen(state.Restore, work) : Centered(work, Math.Min(1071, work.Width * 0.85), Math.Min(690, work.Height * 0.85));
            MacOSWindow.SetFrame(native, restore, true);
        }
        SetMaximized(window, state, maximize);
    }

    internal static bool RestoreForDrag(Window window, Point pointer)
    {
        if (!States.TryGetValue(window, out State? state) || !state.Maximized)
            return false;
        nint native = ResolveNativeWindow(window);
        if (native == 0)
            return false;
        MacOSWindow.Rect frame = MacOSWindow.GetFrame(native);
        MacOSWindow.Rect work = MacOSWindow.GetWorkArea(native);
        MacOSWindow.Rect restore = state.Restore.Width > 0 ? KeepOnScreen(state.Restore, work) : Centered(work, Math.Min(1071, work.Width * 0.85), Math.Min(690, work.Height * 0.85));
        (double mouseX, double mouseY) = MacOSWindow.MouseLocation();
        double ratio = frame.Width > 0 ? Math.Clamp((mouseX - frame.X) / frame.Width, 0, 1) : 0.5;
        double offsetFromTop = Math.Max(8, frame.Y + frame.Height - mouseY);
        MacOSWindow.Rect moved = new(mouseX - restore.Width * ratio, mouseY + offsetFromTop - restore.Height, restore.Width, restore.Height);
        MacOSWindow.SetFrame(native, moved, false);
        SetMaximized(window, state, false);
        return true;
    }

    internal static void SyncAfterResize(Window window)
    {
        if (!States.TryGetValue(window, out State? state) || !state.Maximized || Environment.TickCount64 - state.ChangedAt < 700)
            return;
        nint native = ResolveNativeWindow(window);
        if (native == 0 || MacOSWindow.IsMinimized(native))
            return;
        if (!MacOSWindow.GetFrame(native).Matches(LimitToMaxSize(window, MacOSWindow.GetWorkArea(native))))
            SetMaximized(window, state, false);
    }

    private static void SetMaximized(Window window, State state, bool maximized)
    {
        if (Trackers.TryGetValue(window, out PositionTracker? tracker))
            tracker.Sync(true);
        state.Maximized = maximized;
        state.ChangedAt = Environment.TickCount64;
        LinuxTitleBar.RefreshMaximized(window, maximized);
        RoundedWindowChrome.Refresh(window);
    }

    private static State CreateState(Window window) => new();

    private static MacOSWindow.Rect LimitToMaxSize(Window window, MacOSWindow.Rect work)
    {
        double width = double.IsNaN(window.MaxWidth) || window.MaxWidth <= 0 ? work.Width : Math.Min(work.Width, window.MaxWidth);
        double height = double.IsNaN(window.MaxHeight) || window.MaxHeight <= 0 ? work.Height : Math.Min(work.Height, window.MaxHeight);
        if (width >= work.Width && height >= work.Height)
            return work;
        return Centered(work, width, height);
    }

    private static MacOSWindow.Rect KeepOnScreen(MacOSWindow.Rect restore, MacOSWindow.Rect work)
    {
        double width = Math.Min(restore.Width, work.Width);
        double height = Math.Min(restore.Height, work.Height);
        bool visible = restore.X < work.X + work.Width - 40
            && restore.X + restore.Width > work.X + 40
            && restore.Y < work.Y + work.Height
            && restore.Y + restore.Height > work.Y + 40;
        if (!visible)
            return Centered(work, width, height);
        double x = Math.Clamp(restore.X, work.X, work.X + work.Width - width);
        double y = Math.Clamp(restore.Y, work.Y, work.Y + work.Height - height);
        return new MacOSWindow.Rect(x, y, width, height);
    }

    private static MacOSWindow.Rect Centered(MacOSWindow.Rect work, double width, double height)
    {
        return new MacOSWindow.Rect(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height);
    }
}
