using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Voidstrap.Integrations.Keystrokes;

internal sealed class KeystrokePressTrail
{
    public const int MaxBars = 48;

    private readonly Canvas _canvas;
    private readonly Brush _brush;
    private readonly double _width;
    private readonly double _height;
    private readonly double _durationMs;
    private readonly double _minimumHeight;
    private readonly double _speed;
    private readonly List<TrailBlock> _blocks = new(MaxBars);
    private readonly List<TrailBlock> _active = new(MaxBars);
    private readonly Stack<TrailBlock> _free = new();

    private sealed class TrailBlock
    {
        public required Rectangle Visual { get; init; }

        public required ScaleTransform Scale { get; init; }

        public required TranslateTransform Move { get; init; }

        public double PressedAt { get; set; }

        public double ReleasedAt { get; set; }

        public double FrozenHeight { get; set; }

        public bool Held { get; set; }
    }

    public KeystrokePressTrail(Canvas canvas, double width, double height, double durationMs, double minimumHeight, Brush brush)
    {
        _canvas = canvas;
        _brush = brush;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        _durationMs = Math.Max(1, durationMs);
        _minimumHeight = Math.Clamp(minimumHeight, 1, _height);
        _speed = _height / _durationMs;
        canvas.Width = _width;
        canvas.Height = _height;
        canvas.ClipToBounds = true;
        canvas.IsHitTestVisible = false;
    }

    public int ActiveCount => _active.Count;

    public int AllocatedCount => _blocks.Count;

    public void Spawn(double now)
    {
        TrailBlock block;
        if (_free.Count > 0)
        {
            block = _free.Pop();
        }
        else if (_blocks.Count < MaxBars)
        {
            block = CreateBlock();
            _blocks.Add(block);
        }
        else
        {
            block = _active.Where(static candidate => !candidate.Held).MinBy(static candidate => candidate.PressedAt)
                ?? _active.MinBy(static candidate => candidate.PressedAt)!;
            _active.Remove(block);
        }

        block.PressedAt = now;
        block.ReleasedAt = 0;
        block.FrozenHeight = _minimumHeight;
        block.Held = true;
        block.Scale.ScaleY = 1;
        block.Move.Y = 0;
        block.Visual.Opacity = 1;
        block.Visual.Visibility = Visibility.Visible;
        _active.Add(block);
    }

    public void Release(double now)
    {
        TrailBlock? block = _active.FirstOrDefault(static candidate => candidate.Held);
        if (block == null)
            return;
        block.FrozenHeight = HeldHeight(block, now);
        ApplyHeight(block, block.FrozenHeight);
        block.ReleasedAt = now;
        block.Held = false;
        UpdateReleased(block, now);
    }

    public bool Tick(double now)
    {
        bool needsMoreTicks = false;
        for (int index = _active.Count - 1; index >= 0; index--)
        {
            TrailBlock block = _active[index];
            if (block.Held)
            {
                double height = HeldHeight(block, now);
                ApplyHeight(block, height);
                if (height < _height - 0.001)
                    needsMoreTicks = true;
            }
            else if (UpdateReleased(block, now))
            {
                needsMoreTicks = true;
            }
            else
            {
                Deactivate(block);
                _active.RemoveAt(index);
                _free.Push(block);
            }
        }
        return needsMoreTicks;
    }

    public void Clear()
    {
        foreach (TrailBlock block in _active)
        {
            Deactivate(block);
            _free.Push(block);
        }
        _active.Clear();
    }

    private TrailBlock CreateBlock()
    {
        ScaleTransform scale = new();
        TranslateTransform move = new();
        Rectangle visual = new()
        {
            Width = _width,
            Height = _minimumHeight,
            Fill = _brush,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = new TransformGroup { Children = { scale, move } },
        };
        Canvas.SetLeft(visual, 0);
        Canvas.SetTop(visual, _height - _minimumHeight);
        _canvas.Children.Add(visual);
        return new TrailBlock { Visual = visual, Scale = scale, Move = move };
    }

    private void Deactivate(TrailBlock block)
    {
        block.Held = false;
        block.Scale.ScaleY = 1;
        block.Move.Y = 0;
        block.Visual.Opacity = 0;
        block.Visual.Visibility = Visibility.Collapsed;
    }

    private void ApplyHeight(TrailBlock block, double height)
    {
        double scale = height / _minimumHeight;
        if (Math.Abs(block.Scale.ScaleY - scale) > 0.0001)
            block.Scale.ScaleY = scale;
    }

    private double HeldHeight(TrailBlock block, double now) =>
        Math.Min(_height, Math.Max(_minimumHeight, _speed * Math.Max(0, now - block.PressedAt)));

    private bool UpdateReleased(TrailBlock block, double now)
    {
        double travel = Math.Max(0, _speed * (now - block.ReleasedAt));
        double maxTravel = Math.Max(_minimumHeight, _height - block.FrozenHeight);
        if (travel >= maxTravel)
            return false;
        block.Move.Y = -travel;
        block.Visual.Opacity = 1 - travel / maxTravel;
        return true;
    }
}
