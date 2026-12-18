using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.Models;

namespace Voidstrap.UI.Effects;

public sealed class AmbientEffectLayer : FrameworkElement, IDisposable
{
    private const int Shades = 8;

    private const double PushRadius = 110.0;

    private const double PushForce = 1400.0;

    private const double Damping = 3.0;

    private struct Particle
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Radius;
        public double Speed;
        public double Drift;
        public double Phase;
        public double Flutter;
        public double Depth;
        public int Palette;
    }

    private static readonly Color[] ConfettiColors =
    [
        Color.FromRgb(0xFF, 0x5C, 0x8A),
        Color.FromRgb(0xFF, 0xC8, 0x3D),
        Color.FromRgb(0x5C, 0xD6, 0xFF),
        Color.FromRgb(0x8C, 0xFF, 0x7A),
        Color.FromRgb(0xB4, 0x8C, 0xFF),
    ];

    private readonly Random _random = new();

    private Particle[] _particles = [];

    private int _count;

    private Brush[][] _palettes = [];

    private Pen[][] _pens = [];

    private EffectPreset? _preset;

    private bool _themeDark;

    private TimeSpan _lastRenderTime;

    private Point _lastMouse = new(double.NaN, double.NaN);

    private bool _requestedActive;

    private bool _rendering;

    private bool _disposed;

    public bool Physics { get; set; }

    public AmbientEffectLayer()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    public void Apply(EffectPreset? preset)
    {
        if (_disposed)
            return;
        _preset = preset?.Clone();
        _count = 0;
        BuildPalettes();
        EnsureParticleCount();
        UpdateRenderingState();
        InvalidateVisual();
    }

    public void SetActive(bool active)
    {
        if (_disposed)
            return;
        _requestedActive = active;
        Visibility = active && _preset != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateRenderingState();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BuildPalettes();
        EnsureParticleCount();
        UpdateRenderingState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopRendering();

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateRenderingState();

    private void UpdateRenderingState()
    {
        if (_requestedActive && _preset != null && IsLoaded && IsVisible)
            StartRendering();
        else
            StopRendering();
    }

    private void StartRendering()
    {
        if (_rendering)
            return;
        _rendering = true;
        _lastRenderTime = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering)
            return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
        _lastRenderTime = TimeSpan.Zero;
        _lastMouse = new Point(double.NaN, double.NaN);
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_rendering || e is not RenderingEventArgs rendering)
            return;
        if (_lastRenderTime == TimeSpan.Zero)
        {
            _lastRenderTime = rendering.RenderingTime;
            return;
        }
        double elapsed = (rendering.RenderingTime - _lastRenderTime).TotalSeconds;
        if (elapsed <= 0.0)
            return;
        _lastRenderTime = rendering.RenderingTime;
        Advance(Math.Min(elapsed, 1.0 / 30.0));
        InvalidateVisual();
    }

    private bool TryGetMouse(out Point mouse)
    {
        mouse = default;
        if (!Physics || VisualTreeHelper.GetParent(this) is not UIElement host || !host.IsMouseOver)
            return false;
        mouse = Mouse.GetPosition(this);
        return mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= ActualWidth && mouse.Y <= ActualHeight;
    }

    private void Advance(double dt)
    {
        EffectPreset? preset = _preset;
        double width = ActualWidth;
        double height = ActualHeight;
        if (preset == null || width <= 0.0 || height <= 0.0)
            return;

        bool hasMouse = TryGetMouse(out Point mouse);
        Vector mouseVelocity = default;
        if (hasMouse && !double.IsNaN(_lastMouse.X))
            mouseVelocity = (mouse - _lastMouse) / dt;
        _lastMouse = hasMouse ? mouse : new Point(double.NaN, double.NaN);

        double speed = preset.Speed;
        double damping = Math.Exp(-Damping * dt);
        for (int i = 0; i < _count; i++)
        {
            ref Particle p = ref _particles[i];
            p.Phase += p.Flutter * dt;
            if (hasMouse)
            {
                double dx = p.X - mouse.X;
                double dy = p.Y - mouse.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance < PushRadius && distance > 0.01)
                {
                    double strength = 1.0 - distance / PushRadius;
                    p.Vx += (dx / distance * PushForce * strength + mouseVelocity.X * strength * 2.0) * dt;
                    p.Vy += (dy / distance * PushForce * strength + mouseVelocity.Y * strength * 2.0) * dt;
                }
            }
            p.Vx *= damping;
            p.Vy *= damping;
            Move(ref p, preset.Kind, speed, dt);
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            Wrap(ref p, preset.Kind, width, height);
        }
    }

    private static void Move(ref Particle p, EffectKind kind, double speed, double dt)
    {
        switch (kind)
        {
            case EffectKind.Stars:
                p.X += p.Drift * 0.15 * speed * dt;
                break;
            case EffectKind.Fireflies:
                p.X += Math.Cos(p.Phase * 0.7) * p.Speed * 0.5 * speed * dt;
                p.Y += Math.Sin(p.Phase * 0.9) * p.Speed * 0.4 * speed * dt;
                break;
            case EffectKind.Bubbles:
            case EffectKind.Embers:
                p.Y -= p.Speed * speed * dt;
                p.X += (p.Drift + Math.Sin(p.Phase) * 10.0) * speed * dt;
                break;
            case EffectKind.Rain:
                p.Y += p.Speed * 6.0 * speed * dt;
                p.X += p.Drift * speed * dt;
                break;
            default:
                p.Y += p.Speed * speed * dt;
                p.X += (p.Drift + Math.Sin(p.Phase) * 8.0) * speed * dt;
                break;
        }
    }

    private void Wrap(ref Particle p, EffectKind kind, double width, double height)
    {
        double margin = p.Radius * 4.0;
        if (p.X < -margin)
            p.X = width + margin;
        else if (p.X > width + margin)
            p.X = -margin;
        if (kind is EffectKind.Stars or EffectKind.Fireflies)
        {
            if (p.Y < -margin)
                p.Y = height + margin;
            else if (p.Y > height + margin)
                p.Y = -margin;
            return;
        }
        bool rises = kind is EffectKind.Bubbles or EffectKind.Embers;
        if (rises ? p.Y < -margin : p.Y > height + margin)
            Reset(ref p, width, height, false);
        else if (rises && p.Y > height + margin)
            p.Y = height + margin;
        else if (!rises && p.Y < -margin * 3.0)
            p.Y = -margin * 3.0;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        EnsureParticleCount();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        EffectPreset? preset = _preset;
        if (preset == null || _palettes.Length == 0)
            return;
        bool dark = IsThemeDark();
        if (dark != _themeDark)
        {
            _themeDark = dark;
            BuildPalettes();
        }
        for (int i = 0; i < _count; i++)
        {
            ref Particle p = ref _particles[i];
            int shade = Shade(ref p, preset.Kind);
            Brush brush = _palettes[p.Palette][shade];
            Point center = new(p.X, p.Y);
            switch (preset.Kind)
            {
                case EffectKind.Rain:
                    dc.DrawLine(_pens[p.Palette][shade], center, new Point(p.X + p.Drift * 0.06, p.Y + p.Radius * 7.0));
                    break;
                case EffectKind.Bubbles:
                    dc.DrawEllipse(null, _pens[p.Palette][shade], center, p.Radius * 2.2, p.Radius * 2.2);
                    break;
                case EffectKind.Petals:
                    dc.DrawEllipse(brush, null, center, p.Radius * 1.8 * Math.Abs(Math.Cos(p.Phase)) + 0.6, p.Radius * 1.1);
                    break;
                case EffectKind.Confetti:
                    double w = p.Radius * 2.4 * Math.Abs(Math.Cos(p.Phase * 1.7)) + 0.6;
                    dc.DrawRectangle(brush, null, new Rect(p.X - w / 2.0, p.Y - p.Radius * 0.8, w, p.Radius * 1.6));
                    break;
                case EffectKind.Fireflies:
                    dc.DrawEllipse(_palettes[p.Palette][Math.Max(0, shade - 5)], null, center, p.Radius * 3.2, p.Radius * 3.2);
                    dc.DrawEllipse(brush, null, center, p.Radius, p.Radius);
                    break;
                default:
                    dc.DrawEllipse(brush, null, center, p.Radius, p.Radius);
                    break;
            }
        }
    }

    private static int Shade(ref Particle p, EffectKind kind)
    {
        double level = kind switch
        {
            EffectKind.Stars => 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(p.Phase * 2.0)) * p.Depth,
            EffectKind.Fireflies => 0.3 + 0.7 * (0.5 + 0.5 * Math.Sin(p.Phase * 1.6)),
            EffectKind.Embers => 0.4 + 0.6 * p.Depth * (0.75 + 0.25 * Math.Sin(p.Phase * 5.0)),
            _ => 0.3 + 0.7 * p.Depth,
        };
        return Math.Clamp((int)(level * (Shades - 1) + 0.5), 0, Shades - 1);
    }

    private bool IsThemeDark() =>
        TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush text && text.Color.R + text.Color.G + text.Color.B < 384;

    private void BuildPalettes()
    {
        EffectPreset? preset = _preset;
        if (preset == null)
        {
            _palettes = [];
            _pens = [];
            return;
        }
        _themeDark = IsThemeDark();
        Color[] colors = preset.Kind == EffectKind.Confetti && preset.Color.Length == 0 ? ConfettiColors : [BaseColor(preset)];
        double opacity = Math.Clamp(preset.Opacity, 0.05, 1.0);
        _palettes = new Brush[colors.Length][];
        _pens = new Pen[colors.Length][];
        for (int c = 0; c < colors.Length; c++)
        {
            _palettes[c] = new Brush[Shades];
            _pens[c] = new Pen[Shades];
            for (int s = 0; s < Shades; s++)
            {
                byte alpha = (byte)Math.Clamp((40 + s * 30) * opacity, 0, 255);
                SolidColorBrush brush = new(Color.FromArgb(alpha, colors[c].R, colors[c].G, colors[c].B));
                brush.Freeze();
                Pen pen = new(brush, preset.Kind == EffectKind.Rain ? 1.2 : 1.0);
                pen.Freeze();
                _palettes[c][s] = brush;
                _pens[c][s] = pen;
            }
        }
        for (int i = 0; i < _count; i++)
            _particles[i].Palette = _random.Next(colors.Length);
    }

    private Color BaseColor(EffectPreset preset)
    {
        if (preset.Color.Length > 0 && ColorConverter.ConvertFromString(preset.Color) is Color custom)
            return custom;
        return preset.Kind switch
        {
            EffectKind.Fireflies => Color.FromRgb(0xFF, 0xE5, 0x8A),
            EffectKind.Embers => Color.FromRgb(0xFF, 0x8A, 0x3D),
            EffectKind.Petals => Color.FromRgb(0xFF, 0xB7, 0xD0),
            _ => _themeDark ? Colors.Black : Colors.White,
        };
    }

    private void EnsureParticleCount()
    {
        EffectPreset? preset = _preset;
        if (preset == null)
        {
            _count = 0;
            return;
        }
        double width = Math.Max(1.0, ActualWidth);
        double height = Math.Max(1.0, ActualHeight);
        int desired = Math.Clamp((int)Math.Round(width * height / 13500.0 * Math.Clamp(preset.Density, 0.1, 3.0)), 8, 260);
        if (_particles.Length < desired)
            Array.Resize(ref _particles, desired);
        for (int i = _count; i < desired; i++)
        {
            Reset(ref _particles[i], width, height, true);
            _particles[i].Palette = _palettes.Length > 1 ? _random.Next(_palettes.Length) : 0;
        }
        _count = desired;
    }

    private void Reset(ref Particle p, double width, double height, bool initial)
    {
        EffectPreset? preset = _preset;
        double size = Math.Clamp(preset?.Size ?? 1.0, 0.3, 3.0);
        EffectKind kind = preset?.Kind ?? EffectKind.Snow;
        double depth = _random.NextDouble();
        bool rises = kind is EffectKind.Bubbles or EffectKind.Embers;
        p.Depth = 0.25 + depth * 0.75;
        p.Radius = (kind == EffectKind.Stars ? 0.6 + depth * 1.4 : 1.0 + depth * 2.4) * size;
        p.X = _random.NextDouble() * width;
        p.Y = initial || kind is EffectKind.Stars or EffectKind.Fireflies
            ? _random.NextDouble() * height
            : rises ? height + p.Radius * 3.0 : -p.Radius * 3.0 - _random.NextDouble() * 24.0;
        p.Vx = 0;
        p.Vy = 0;
        p.Speed = 28.0 + depth * 62.0;
        p.Drift = -9.0 + _random.NextDouble() * 18.0;
        p.Phase = _random.NextDouble() * Math.PI * 2.0;
        p.Flutter = 0.8 + _random.NextDouble() * 1.8;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopRendering();
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        IsVisibleChanged -= OnIsVisibleChanged;
        _particles = [];
        _count = 0;
        GC.SuppressFinalize(this);
    }
}
