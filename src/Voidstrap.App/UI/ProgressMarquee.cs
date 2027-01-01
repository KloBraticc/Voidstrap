using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Voidstrap.UI;

internal sealed class ProgressMarquee : FrameworkElement
{
    private const double CornerRadius = 4;

    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill),
        typeof(Brush),
        typeof(ProgressMarquee),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender)
    );

    private readonly RectangleGeometry _block = new(Rect.Empty, CornerRadius, CornerRadius);

    public ProgressMarquee(ProgressBar bar)
    {
        IsHitTestVisible = false;
        SetBinding(FillProperty, new Binding(nameof(Control.Foreground)) { Source = bar });
    }

    private Brush? Fill => (Brush?)GetValue(FillProperty);

    public double Position => _block.Rect.IsEmpty ? 0 : _block.Rect.Right;

    public void Start(Size track, double blockWidth, TimeSpan duration, int frameRate)
    {
        double block = Math.Min(blockWidth, track.Width);
        double whole = track.Width + block;
        RectAnimationUsingKeyFrames slide = new() { Duration = duration, RepeatBehavior = RepeatBehavior.Forever };
        slide.KeyFrames.Add(new DiscreteRectKeyFrame(new Rect(0, 0, 0, track.Height), KeyTime.FromPercent(0)));
        slide.KeyFrames.Add(new LinearRectKeyFrame(new Rect(0, 0, block, track.Height), KeyTime.FromPercent(block / whole)));
        slide.KeyFrames.Add(new LinearRectKeyFrame(new Rect(track.Width - block, 0, block, track.Height), KeyTime.FromPercent(track.Width / whole)));
        slide.KeyFrames.Add(new LinearRectKeyFrame(new Rect(track.Width, 0, 0, track.Height), KeyTime.FromPercent(1)));
        Timeline.SetDesiredFrameRate(slide, frameRate);
        slide.Freeze();
        _block.BeginAnimation(RectangleGeometry.RectProperty, slide);
    }

    public void Stop() => _block.BeginAnimation(RectangleGeometry.RectProperty, null);

    protected override void OnRender(DrawingContext drawingContext) => drawingContext.DrawGeometry(Fill, null, _block);
}
