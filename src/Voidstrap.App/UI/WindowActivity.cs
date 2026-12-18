using System.Windows;
using System.Windows.Input;

namespace Voidstrap.UI;

public static class WindowActivity
{
    private static bool _installed;

    private static long _lastInputTick = Environment.TickCount64;

    private static Window? _active;

    public static event EventHandler? Changed;

    public static TimeSpan IdleFor => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastInputTick));

    public static Window? Active
    {
        get
        {
            Window? window = _active;
            return window != null && window.IsActive && window.IsVisible ? window : null;
        }
    }

    public static Window? Last
    {
        get
        {
            Window? window = _active;
            return window != null && window.IsVisible ? window : null;
        }
    }

    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnFocus), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseMoveEvent, new MouseEventHandler(OnMouseMove), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(OnMouseDown), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnMouseWheel), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKeyDown), true);
    }

    private static void OnFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not Window window)
            return;
        Touch();
        if (ReferenceEquals(window, _active))
            return;
        _active = window;
        Changed?.Invoke(window, EventArgs.Empty);
    }

    private static void OnMouseMove(object sender, MouseEventArgs e) => Touch();

    private static void OnMouseDown(object sender, MouseButtonEventArgs e) => Touch();

    private static void OnMouseWheel(object sender, MouseWheelEventArgs e) => Touch();

    private static void OnKeyDown(object sender, KeyEventArgs e) => Touch();

    private static void Touch()
    {
        long now = Environment.TickCount64;
        long previous = Interlocked.Exchange(ref _lastInputTick, now);
        if (now - previous >= App.PresenceIdleMs)
            Changed?.Invoke(null, EventArgs.Empty);
    }
}
