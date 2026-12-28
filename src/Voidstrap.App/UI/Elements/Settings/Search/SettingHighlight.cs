using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed class SettingHighlight : Adorner
{
    private const double Spread = 2;

    private const double Corner = 7;

    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(1100);

    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(700);

    private readonly AdornerLayer _layer;

    private readonly Brush _brush;

    private SettingHighlight(FrameworkElement target, AdornerLayer layer)
        : base(target)
    {
        _layer = layer;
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
        Rect bounds = new(AdornedElement.RenderSize);
        bounds.Inflate(Spread, Spread);
        drawingContext.DrawRoundedRectangle(null, new Pen(_brush, 2), bounds, Corner, Corner);
        drawingContext.PushOpacity(0.12);
        drawingContext.DrawRoundedRectangle(_brush, null, bounds, Corner, Corner);
        drawingContext.Pop();
    }

    private void Fade_Completed(object? sender, EventArgs e) => _layer.Remove(this);
}
