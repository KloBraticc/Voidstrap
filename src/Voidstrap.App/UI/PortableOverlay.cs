using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Media;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.Linux;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.UI;

internal static class PortableOverlay
{
    private sealed class State
    {
        public nint Handle;
        public (int Left, int Top, int Width, int Height)? Bounds;
        public (int Width, int Height, int Radius)? RoundedCorners;
        public bool ClickThrough;
        public bool Passive;
        public bool DesktopSurface;
    }

    private static readonly ConditionalWeakTable<Window, State> States = new();

    public static bool Active => Voidstrap.Utility.Platform.UsesLinuxHost || Voidstrap.Utility.Platform.IsMacOS;

    public static DpiScale Scale(Visual visual) => Active ? new DpiScale(1, 1) : VisualTreeHelper.GetDpi(visual);

    public static void Prepare(Window window, bool compositeIntoGame = false)
    {
        if (!Active)
            return;
        States.GetOrCreateValue(window).DesktopSurface = !compositeIntoGame;
        LinuxWebImageSource.AttachWindow(window);
        LinuxOverlaySurface.ReleaseMainWindowClaim(window);
        LinuxWindowUpdatePump.Attach(window);
        LinuxOverlayToolTips.Attach(window);
        LinuxTextGuard.SetPreserveCompactLayout(window, true);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Topmost = true;
    }

    public static bool IsDesktopSurface(Window window) => States.TryGetValue(window, out State? state) && state.DesktopSurface;

    public static nint Handle(Window window)
    {
        nint handle = Voidstrap.Utility.Platform.UsesLinuxHost ? LinuxWindowMode.ResolveExactNativeWindow(window)
            : Voidstrap.Utility.Platform.IsMacOS ? MacWindowMode.ResolveNativeWindow(window) : 0;
        State state = States.GetOrCreateValue(window);
        if (handle != state.Handle)
        {
            OverlayDiagnostics.UnregisterOverlayHandle(state.Handle);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                LinuxWindowInterop.ForgetPreparedOverlayWindow(state.Handle);
            state.Handle = handle;
            state.Bounds = null;
            state.RoundedCorners = null;
            if (handle != 0)
            {
                OverlayDiagnostics.RegisterOverlayHandle(handle);
                if (Voidstrap.Utility.Platform.UsesLinuxHost)
                {
                    LinuxWindowInterop.TryPrepareOverlayWindow(handle);
                    ApplyLinuxInputShape(handle, state.ClickThrough);
                }
                else
                    MacOSOverlayWindow.Configure(handle, false, MacOSOverlayWindow.InteractiveWindowLevel);
            }
        }
        return handle;
    }

    public static void SetLinuxClickThrough(Window window, bool clickThrough)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        nint handle = Handle(window);
        State state = States.GetOrCreateValue(window);
        if (state.ClickThrough == clickThrough)
            return;
        state.ClickThrough = clickThrough;
        ApplyLinuxInputShape(handle, clickThrough);
    }

    private static void ApplyLinuxInputShape(nint handle, bool clickThrough)
    {
        if (clickThrough)
            LinuxWindowInterop.TrySetClickThrough(handle);
        else
            LinuxWindowInterop.TryResetInputShape(handle);
    }

    public static void SetLinuxRoundedCorners(Window window, int width, int height, int radius)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        nint handle = Handle(window);
        State state = States.GetOrCreateValue(window);
        var corners = (width, height, radius);
        if (state.RoundedCorners != corners && LinuxWindowInterop.TrySetRoundedCorners(handle, width, height, radius))
            state.RoundedCorners = corners;
    }

    public static void Place(Window window, double left, double top, double width, double height, bool wake = true, bool raise = true)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        bool shown = !window.IsVisible;
        bool resized = window.Width != width || window.Height != height;
        if (window.Left != left)
            window.Left = left;
        if (window.Top != top)
            window.Top = top;
        if (window.Width != width)
            window.Width = width;
        if (window.Height != height)
            window.Height = height;
        if (shown)
            LinuxWindowUpdatePump.Show(window);
        nint handle = Handle(window);
        State state = States.GetOrCreateValue(window);
        var bounds = ((int)Math.Round(left), (int)Math.Round(top), (int)Math.Ceiling(width), (int)Math.Ceiling(height));
        bool moved = shown || state.Bounds != bounds;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            if (moved && LinuxWindowInterop.TryMoveResize(handle, bounds.Item1, bounds.Item2, bounds.Item3, bounds.Item4))
                state.Bounds = bounds;
            if (raise && moved)
                LinuxWindowInterop.TryShowOverlayWindow(handle);
        }
        else if (Voidstrap.Utility.Platform.IsMacOS)
        {
            if (moved)
            {
                MacOSOverlayWindow.MoveTo(handle, left, top, width, height);
                state.Bounds = bounds;
            }
            if (raise && moved)
                MacOSOverlayWindow.ShowWithoutActivating(handle);
        }
        if (wake && (shown || resized))
            LinuxOverlaySurface.WakePresentation(window);
    }

    public static void Slide(Window window, int left, int top, int width, int height)
    {
        nint handle = Handle(window);
        State state = States.GetOrCreateValue(window);
        if (handle == 0 || state.Bounds == (left, top, width, height))
            return;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            LinuxWindowInterop.TryMoveResize(handle, left, top, width, height);
        else if (Voidstrap.Utility.Platform.IsMacOS)
            MacOSOverlayWindow.MoveTo(handle, left, top, width, height);
        state.Bounds = (left, top, width, height);
    }

    public static bool TryGetPointer(out Point position, out bool pressed)
    {
        position = default;
        pressed = false;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            if (!LinuxWindowInterop.TryGetPointerPosition(out int x, out int y, out pressed))
                return false;
            position = new Point(x, y);
            return true;
        }
        if (!Voidstrap.Utility.Platform.IsMacOS)
            return false;
        (double macX, double macY) = MacOSWindow.MouseLocation();
        position = new Point(macX, MacOSWindow.PrimaryScreenHeight() - macY);
        pressed = MacOSWindow.IsLeftMouseDown();
        return true;
    }

    public static Task RunAsync(DispatcherObject owner, Func<Task> action)
    {
        if (!Active)
            return action();
        if (owner.Dispatcher.HasShutdownStarted || owner.Dispatcher.HasShutdownFinished)
            return Task.CompletedTask;
        if (!owner.Dispatcher.CheckAccess())
            return owner.Dispatcher.InvokeAsync(() => RunAsync(owner, action)).Task.Unwrap();
        SynchronizationContext? previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
            return action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void Focus(Window window)
    {
        nint handle = Handle(window);
        window.Activate();
        Raise(window);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            LinuxWindowInterop.TrySetAcceptsKeyboard(handle, true);
            LinuxWindowInterop.TryFocusWindow(handle);
        }
        else if (Voidstrap.Utility.Platform.IsMacOS)
            MacOSOverlayWindow.Focus(handle);
        if (!window.IsKeyboardFocusWithin)
            System.Windows.Input.Keyboard.Focus(window);
    }

    public static void ReturnFocus()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            LinuxWindowInterop.TryActivateWindow(RobloxWindowTracker.Current.Hwnd);
            LinuxWindowInterop.TryFocusWindow(RobloxWindowTracker.Current.Hwnd);
        }
        else if (Voidstrap.Utility.Platform.IsMacOS)
            MacOSOverlayWindow.ActivateProcess(RobloxWindowTracker.MacProcessId);
    }

    public static void ForgetBounds(Window window)
    {
        if (Active && States.TryGetValue(window, out State? state))
            state.Bounds = null;
    }

    public static void MarkPassive(Window window)
    {
        if (Active)
            States.GetOrCreateValue(window).Passive = true;
    }

    public static bool IsPassive(Window window) => Active && States.TryGetValue(window, out State? state) && state.Passive;

    public static bool IsForeground()
    {
        if (!Voidstrap.Utility.Platform.IsMacOS || MacOSOverlayWindow.FrontmostWindowOwner() != Environment.ProcessId)
            return false;
        bool visible = false;
        foreach (var pair in States)
        {
            if (!pair.Key.IsVisible || pair.Value.Passive)
                continue;
            visible = true;
            if (MacOSOverlayWindow.IsKeyWindow(pair.Value.Handle))
                return true;
        }
        if (!visible || Application.Current == null)
            return false;
        foreach (Window window in Application.Current.Windows)
        {
            if (window.IsVisible && !States.TryGetValue(window, out _)
                && MacOSOverlayWindow.IsKeyWindow(MacWindowMode.ResolveNativeWindow(window)))
                return false;
        }
        return true;
    }

    public static void Raise(Window window)
    {
        if (!window.IsVisible)
            return;
        nint handle = Handle(window);
        if (Voidstrap.Utility.Platform.UsesLinuxHost && window.IsVisible)
            LinuxWindowInterop.TryShowOverlayWindow(handle);
        else if (Voidstrap.Utility.Platform.IsMacOS)
        {
            MacOSOverlayWindow.Configure(handle, false, MacOSOverlayWindow.InteractiveWindowLevel);
            MacOSOverlayWindow.ShowWithoutActivating(handle);
        }
    }

    public static void Release(Window window)
    {
        if (!States.TryGetValue(window, out State? state))
            return;
        OverlayDiagnostics.UnregisterOverlayHandle(state.Handle);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            LinuxWindowInterop.ForgetPreparedOverlayWindow(state.Handle);
        States.Remove(window);
    }
}
