using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Voidstrap.UI.Elements.Overlay;

internal sealed class DockButtonMotion : IDisposable
{
    private const double HoverMilliseconds = 80;
    private const double PressMilliseconds = 55;
    private readonly ButtonBase _button;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _lift = new();
    private readonly OverlayMotion _hover;
    private readonly OverlayMotion _press;
    private UIElement? _fill;

    internal DockButtonMotion(ButtonBase button)
    {
        _button = button;
        _hover = new OverlayMotion(_ => Apply());
        _press = new OverlayMotion(_ => Apply());
        button.MouseEnter += OnPointerChanged;
        button.MouseLeave += OnPointerChanged;
        button.PreviewMouseLeftButtonDown += OnPressed;
        button.PreviewMouseLeftButtonUp += OnReleased;
        button.LostMouseCapture += OnPointerChanged;
        button.IsVisibleChanged += OnVisibleChanged;
    }

    private void OnPointerChanged(object sender, MouseEventArgs e)
    {
        _hover.To(_button.IsMouseOver ? 1 : 0, HoverMilliseconds);
        if (!_button.IsMouseOver || e.LeftButton != MouseButtonState.Pressed)
            _press.To(0, HoverMilliseconds);
    }

    private void OnPressed(object sender, MouseButtonEventArgs e) => _press.To(1, PressMilliseconds);

    private void OnReleased(object sender, MouseButtonEventArgs e) => _press.To(0, HoverMilliseconds);

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            return;
        _hover.Snap(0);
        _press.Snap(0);
    }

    private void Apply()
    {
        if (_fill == null)
        {
            _button.ApplyTemplate();
            if (_button.Template?.FindName("Hover", _button) is not UIElement fill
                || _button.Template.FindName("Glyph", _button) is not ContentPresenter glyph)
                return;
            glyph.RenderTransform = new TransformGroup { Children = { _scale, _lift } };
            _fill = fill;
        }
        _fill.Opacity = _hover.Value * (1 - 0.35 * _press.Value);
        _scale.ScaleX = _scale.ScaleY = 1 + 0.14 * _hover.Value - 0.2 * _press.Value;
        _lift.Y = -1.5 * _hover.Value * (1 - _press.Value);
    }

    public void Dispose()
    {
        _hover.Stop();
        _press.Stop();
        _button.MouseEnter -= OnPointerChanged;
        _button.MouseLeave -= OnPointerChanged;
        _button.PreviewMouseLeftButtonDown -= OnPressed;
        _button.PreviewMouseLeftButtonUp -= OnReleased;
        _button.LostMouseCapture -= OnPointerChanged;
        _button.IsVisibleChanged -= OnVisibleChanged;
    }
}
