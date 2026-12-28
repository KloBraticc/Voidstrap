using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voidstrap.Integrations.Keystrokes;

internal sealed class KeystrokePressTrail
{
    public const int MaxBars = 24;

    private const double TravelFraction = 0.82;

    private readonly double _height;
    private readonly double _durationMs;
    private readonly List<TrailBar> _bars = new(MaxBars);

    private sealed class TrailBar
    {
        public required Border Visual { get; init; }

        public required TranslateTransform Move { get; init; }

        public double BornAt { get; set; }

        public bool Active { get; set; }
    }

    public KeystrokePressTrail(Canvas canvas, double width, double height, double durationMs, Brush brush, double cornerRadius)
    {
        _height = Math.Max(1, height);
        _durationMs = Math.Max(1, durationMs);
        canvas.Width = Math.Max(1, width);
        canvas.Height = _height;
        canvas.ClipToBounds = true;
        canvas.IsHitTestVisible = false;

        double radius = Math.Clamp(cornerRadius, 0, Math.Min(width, _height) / 2);
        for (int index = 0; index < MaxBars; index++)
        {
            TranslateTransform move = new();
            Border visual = new()
            {
                Width = Math.Max(1, width),
                Height = _height,
                Background = brush,
                CornerRadius = new CornerRadius(radius),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
                Opacity = 0,
                Visibility = Visibility.Collapsed,
                RenderTransform = move,
            };
            canvas.Children.Add(visual);
            _bars.Add(new TrailBar { Visual = visual, Move = move });
        }
    }

    public int ActiveCount => _bars.Count(static bar => bar.Active);

    public void Spawn(double now)
    {
        TrailBar? bar = _bars.FirstOrDefault(static candidate => !candidate.Active);
        if (bar == null)
            bar = _bars.MinBy(static candidate => candidate.BornAt)!;
        bar.BornAt = now;
        bar.Active = true;
        bar.Visual.Visibility = Visibility.Visible;
        Apply(bar, 0);
    }

    public bool Tick(double now)
    {
        bool any = false;
        foreach (TrailBar bar in _bars)
        {
            if (!bar.Active)
                continue;
            double progress = (now - bar.BornAt) / _durationMs;
            if (progress >= 1)
            {
                bar.Active = false;
                bar.Visual.Opacity = 0;
                bar.Visual.Visibility = Visibility.Collapsed;
                continue;
            }
            Apply(bar, progress);
            any = true;
        }
        return any;
    }

    public void Clear()
    {
        foreach (TrailBar bar in _bars)
        {
            bar.Active = false;
            bar.Visual.Opacity = 0;
            bar.Visual.Visibility = Visibility.Collapsed;
        }
    }

    private void Apply(TrailBar bar, double progress)
    {
        double remaining = 1 - Math.Clamp(progress, 0, 1);
        double travel = 1 - remaining * remaining * remaining;
        bar.Move.Y = -_height * TravelFraction * travel;
        bar.Visual.Opacity = remaining * remaining;
    }
}
