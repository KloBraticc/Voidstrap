using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.Integrations.Keystrokes;

namespace Voidstrap.UI.Elements.Controls;

public sealed class KeystrokeTryPad : Border
{
    private static readonly SolidColorBrush PadBrush = CreatePadBrush();

    private readonly Viewbox _frame = new() { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(12), IsHitTestVisible = false };
    private readonly ScaleTransform _scale = new();
    private readonly TextBlock _hint;
    private Point? _lastMouse;

    public KeystrokeTryPad()
    {
        Background = PadBrush;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "CardStrokeColorDefaultBrush");

        View.LayoutTransform = _scale;
        _frame.Child = View;
        _hint = new TextBlock
        {
            Margin = new Thickness(12, 8, 12, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Foreground = Brushes.Gray,
            IsHitTestVisible = false,
        };
        _hint.SetBinding(TextBlock.TextProperty, LocalizedStrings.CreateBinding(nameof(Strings.Ui_Keystrokes_Editor_OverlayPreviewHint)));
        DockPanel.SetDock(_hint, Dock.Bottom);
        Child = new DockPanel { Children = { _hint, _frame } };
    }

    internal KeystrokeXmlView View { get; } = new();

    public bool PlaysSounds { get; set; }

    internal void ShowConfigured()
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new();
        _scale.ScaleX = _scale.ScaleY = layout.SafeKeystrokesScale;
        View.Opacity = layout.SafeKeystrokesOpacity;
        _frame.HorizontalAlignment = Nearest(layout.SafeKeystrokesHorizontal, HorizontalAlignment.Left, HorizontalAlignment.Center, HorizontalAlignment.Right);
        _frame.VerticalAlignment = Nearest(layout.SafeKeystrokesVertical, VerticalAlignment.Top, VerticalAlignment.Center, VerticalAlignment.Bottom);
        DockPanel.SetDock(_hint, _frame.VerticalAlignment == VerticalAlignment.Bottom ? Dock.Top : Dock.Bottom);
        View.LoadConfigured();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        CaptureMouse();
        Press(KeystrokeKeyNames.FromButton(e.ChangedButton), true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        Press(KeystrokeKeyNames.FromButton(e.ChangedButton), false);
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
            ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point now = e.GetPosition(this);
        if (_lastMouse is { } last)
            View.AddMouse(now.X - last.X, now.Y - last.Y);
        _lastMouse = now;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _lastMouse = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        PressKey(e, true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        PressKey(e, false);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        View.ReleaseKeys();
    }

    private void PressKey(KeyEventArgs e, bool isDown)
    {
        string? name = KeystrokeKeyNames.FromEvent(e);
        if (name == null || !View.Uses(name))
            return;
        if (!e.IsRepeat)
            Press(name, isDown);
        e.Handled = true;
    }

    private void Press(string? name, bool isDown)
    {
        if (name == null)
            return;
        View.SetKey(name, isDown);
        if (isDown && PlaysSounds)
            KeystrokeAudioService.PlayPress(name);
    }

    private static T Nearest<T>(double percent, T start, T middle, T end) => percent < 25 ? start : percent > 75 ? end : middle;

    private static SolidColorBrush CreatePadBrush()
    {
        SolidColorBrush brush = new(Color.FromRgb(0x14, 0x14, 0x16));
        brush.Freeze();
        return brush;
    }
}
