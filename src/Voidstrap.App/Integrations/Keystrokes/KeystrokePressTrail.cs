using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voidstrap.Integrations.Keystrokes;

internal sealed class KeystrokePressTrail
{
    public const int MaxBars = 48;

    private readonly double _width;
    private readonly double _height;
    private readonly double _durationMs;
    private readonly double _minimumHeight;
    private readonly double _speed;
    private readonly List<TrailBlock> _blocks = new(MaxBars);

    private sealed class TrailBlock
    {
        public required Border Visual { get; init; }

        public double PressedAt { get; set; }

        public double ReleasedAt { get; set; }

        public double FrozenHeight { get; set; }

        public bool Held { get; set; }

        public bool Active { get; set; }
    }

    public KeystrokePressTrail(Canvas canvas, double width, double height, double durationMs, double minimumHeight, Brush brush)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        _durationMs = Math.Max(1, durationMs);
        _minimumHeight = Math.Clamp(minimumHeight, 1, _height);
        _speed = _height / _durationMs;
        canvas.Width = _width;
        canvas.Height = _height;
        canvas.ClipToBounds = true;
        canvas.IsHitTestVisible = false;

        for (int index = 0; index < MaxBars; index++)
        {
            Border visual = new()
            {
                Width = _width,
                Height = _minimumHeight,
                Background = brush,
                CornerRadius = new CornerRadius(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
                Opacity = 0,
                Visibility = Visibility.Collapsed,
            };
            Canvas.SetLeft(visual, 0);
            Canvas.SetTop(visual, _height - _minimumHeight);
            canvas.Children.Add(visual);
            _blocks.Add(new TrailBlock { Visual = visual });
        }
    }

    public int ActiveCount => _blocks.Count(static block => block.Active);

    public void Spawn(double now)
    {
        TrailBlock? block = _blocks.FirstOrDefault(static candidate => !candidate.Active);
        if (block == null)
            block = _blocks.MinBy(static candidate => candidate.PressedAt)!;
        block.PressedAt = now;
        block.ReleasedAt = 0;
        block.FrozenHeight = _minimumHeight;
        block.Held = true;
        block.Active = true;
        block.Visual.Height = _minimumHeight;
        block.Visual.Opacity = 1;
        block.Visual.Visibility = Visibility.Visible;
        Canvas.SetTop(block.Visual, _height - _minimumHeight);
    }

    public void Release(double now)
    {
        TrailBlock? block = _blocks.FirstOrDefault(static candidate => candidate.Active && candidate.Held);
        if (block == null)
            return;
        block.FrozenHeight = HeldHeight(block, now);
        block.ReleasedAt = now;
        block.Held = false;
        block.Visual.Height = block.FrozenHeight;
        UpdateReleased(block, now);
    }

    public bool Tick(double now)
    {
        bool any = false;
        foreach (TrailBlock block in _blocks)
        {
            if (!block.Active)
                continue;
            if (block.Held)
            {
                block.FrozenHeight = HeldHeight(block, now);
                block.Visual.Height = block.FrozenHeight;
                Canvas.SetTop(block.Visual, _height - block.FrozenHeight);
                any = true;
            }
            else if (UpdateReleased(block, now))
            {
                any = true;
            }
        }
        return any;
    }

    public void Clear()
    {
        foreach (TrailBlock block in _blocks)
        {
            block.Active = false;
            block.Held = false;
            block.Visual.Opacity = 0;
            block.Visual.Visibility = Visibility.Collapsed;
        }
    }

    private double HeldHeight(TrailBlock block, double now) =>
        Math.Min(_height, Math.Max(_minimumHeight, _speed * Math.Max(0, now - block.PressedAt)));

    private bool UpdateReleased(TrailBlock block, double now)
    {
        double travel = Math.Max(0, _speed * (now - block.ReleasedAt));
        double maxTravel = Math.Max(_minimumHeight, _height - block.FrozenHeight);
        if (travel >= maxTravel)
        {
            block.Active = false;
            block.Visual.Opacity = 0;
            block.Visual.Visibility = Visibility.Collapsed;
            return false;
        }
        Canvas.SetTop(block.Visual, _height - block.FrozenHeight - travel);
        block.Visual.Opacity = 1 - travel / maxTravel;
        return true;
    }
}
