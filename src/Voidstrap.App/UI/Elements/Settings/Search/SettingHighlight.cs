using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed class SettingHighlight : Adorner
{
    private const double Spread = 2;

    private const double DefaultCorner = 4;

    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(1100);

    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(700);

    private readonly AdornerLayer _layer;

    private readonly Brush _brush;

    private readonly FrameworkElement _card;

    private SettingHighlight(FrameworkElement target, AdornerLayer layer)
        : base(target)
    {
        _layer = layer;
        _card = FindCard(target, target.RenderSize) ?? target;
        _brush = target.TryFindResource("SystemAccentBrush") as Brush ?? Brushes.DodgerBlue;
        IsHitTestVisible = false;
    }

    public static void Show(FrameworkElement target)
    {
        if (AdornerLayer.GetAdornerLayer(target) is not { } layer)
            return;
        SettingHighlight highlight = new(target, layer);
        layer.Add(highlight);
        DoubleAnimation fade = new(1, 0, FadeTime) { BeginTime = HoldTime };
        fade.Completed += highlight.Fade_Completed;
        highlight.BeginAnimation(OpacityProperty, fade);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        Rect bounds = new(_card.RenderSize);
        if (_card != AdornedElement && _card.IsDescendantOf(AdornedElement))
            bounds = _card.TransformToAncestor(AdornedElement).TransformBounds(bounds);
        bounds.Inflate(Spread, Spread);
        double corner = Spread + (_card is Border border ? border.CornerRadius.TopLeft : DefaultCorner);
        drawingContext.DrawRoundedRectangle(null, new Pen(_brush, 2), bounds, corner, corner);
        drawingContext.PushOpacity(0.12);
        drawingContext.DrawRoundedRectangle(_brush, null, bounds, corner, corner);
        drawingContext.Pop();
    }

    private static Border? FindCard(DependencyObject element, Size area)
    {
        if (element is Border { IsVisible: true, Background: not null and not SolidColorBrush { Color.A: 0 } } border
            && border.ActualWidth >= area.Width * 0.8
            && border.ActualHeight >= area.Height * 0.6)
            return border;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            if (FindCard(VisualTreeHelper.GetChild(element, index), area) is { } card)
                return card;
        }
        return null;
    }

    private void Fade_Completed(object? sender, EventArgs e) => _layer.Remove(this);
}
