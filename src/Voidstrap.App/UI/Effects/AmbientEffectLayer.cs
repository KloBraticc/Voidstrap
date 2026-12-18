using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.Models;

namespace Voidstrap.UI.Effects;

public sealed class AmbientEffectLayer : FrameworkElement, IDisposable
{
    private const int Shades = 8;

    private const int MaxBursts = 96;

    private const double PushRadius = 110.0;

    private const double PushForce = 1400.0;

    private const double Damping = 3.0;

    private const double PopRadius = 26.0;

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
        public double Angle;
        public double Spin;
        public double Age;
        public double Life;
        public int Palette;
    }

    private struct Burst
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Age;
        public double Life;
        public double Size;
        public bool Ring;
    }

    private struct Meteor
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Age;
        public double Life;
    }

    private static readonly Color[] ConfettiColors =
    [
        Color.FromRgb(0xFF, 0x5C, 0x8A),
        Color.FromRgb(0xFF, 0xC8, 0x3D),
        Color.FromRgb(0x5C, 0xD6, 0xFF),
        Color.FromRgb(0x8C, 0xFF, 0x7A),
        Color.FromRgb(0xB4, 0x8C, 0xFF),
        Color.FromRgb(0xFF, 0x8F, 0x4D),
    ];

    private static readonly Geometry PetalShape = CreatePetal();

    private readonly Random _random = new();

    private Particle[] _particles = [];

    private int _count;

    private readonly Burst[] _bursts = new Burst[MaxBursts];

    private int _burstCount;

    private Meteor _meteor;

    private double _meteorTimer = 4.0;

    private Brush[][] _solid = [];

    private Brush[][] _glow = [];

    private Pen[][] _pens = [];

    private Brush[] _bubbleBody = [];

    private Brush _highlight = Brushes.White;

    private Pen _sparklePen = new(Brushes.White, 1.0);

    private Pen _meteorPen = new(Brushes.White, 1.6);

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
        _burstCount = 0;
        _meteor.Life = 0;
        BuildBrushes();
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
        BuildBrushes();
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
        if (!Physics || Window.GetWindow(this) is not Window window || !window.IsMouseOver)
            return false;
        mouse = Mouse.GetPosition(this);
        return mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= ActualWidth && mouse.Y <= ActualHeight;
    }

    private double Next(double min, double max) => min + _random.NextDouble() * (max - min);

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

        EffectKind kind = preset.Kind;
        double speed = preset.Speed;
        double damping = Math.Exp(-Damping * dt);
        for (int i = 0; i < _count; i++)
        {
            ref Particle p = ref _particles[i];
            p.Phase += p.Flutter * dt;
            p.Angle += p.Spin * speed * dt;
            p.Age += dt;
            if (hasMouse)
            {
                double dx = p.X - mouse.X;
                double dy = p.Y - mouse.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (kind == EffectKind.Bubbles && distance < PopRadius + p.Radius * 2.0)
                {
                    Pop(ref p, width, height);
                    continue;
                }
                if (distance < PushRadius && distance > 0.01)
                {
                    double strength = 1.0 - distance / PushRadius;
                    p.Vx += (dx / distance * PushForce * strength + mouseVelocity.X * strength * 2.0) * dt;
                    p.Vy += (dy / distance * PushForce * strength + mouseVelocity.Y * strength * 2.0) * dt;
                    p.Spin += mouseVelocity.X * strength * 0.002;
                }
            }
            p.Vx *= damping;
            p.Vy *= damping;
            Move(ref p, kind, speed, dt);
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            if (kind == EffectKind.Bubbles && p.Age >= p.Life)
            {
                Pop(ref p, width, height);
                continue;
            }
            if (kind == EffectKind.Embers && p.Age >= p.Life)
            {
                Reset(ref p, width, height, false);
                continue;
            }
            Wrap(ref p, kind, width, height);
        }

        AdvanceBursts(dt);
        if (kind == EffectKind.Stars)
            AdvanceMeteor(dt, width, height, speed);
    }

    private static void Move(ref Particle p, EffectKind kind, double speed, double dt)
    {
        switch (kind)
        {
            case EffectKind.Stars:
                p.X += p.Drift * 0.12 * speed * dt;
                break;
            case EffectKind.Fireflies:
                p.X += (Math.Cos(p.Phase * 0.7) + Math.Sin(p.Phase * 0.23) * 0.6) * p.Speed * 0.45 * speed * dt;
                p.Y += (Math.Sin(p.Phase * 0.9) + Math.Cos(p.Phase * 0.31) * 0.6) * p.Speed * 0.35 * speed * dt;
                break;
            case EffectKind.Bubbles:
                p.Y -= p.Speed * 0.7 * speed * dt;
                p.X += (p.Drift * 0.5 + Math.Sin(p.Phase) * 14.0) * speed * dt;
                break;
            case EffectKind.Embers:
                p.Y -= p.Speed * 1.1 * speed * dt;
                p.X += (p.Drift + Math.Sin(p.Phase * 1.7) * 16.0) * speed * dt;
                break;
            case EffectKind.Rain:
                p.Y += p.Speed * 7.0 * speed * dt;
                p.X += p.Drift * 1.6 * speed * dt;
                break;
            case EffectKind.Petals:
                p.Y += p.Speed * 0.55 * speed * dt;
                p.X += (p.Drift * 1.4 + Math.Sin(p.Phase) * 22.0) * speed * dt;
                break;
            case EffectKind.Confetti:
                p.Y += p.Speed * 0.8 * speed * dt;
                p.X += (p.Drift + Math.Sin(p.Phase * 1.3) * 18.0) * speed * dt;
                break;
            default:
                p.Y += p.Speed * 0.75 * speed * dt;
                p.X += (p.Drift + Math.Sin(p.Phase) * 10.0) * speed * dt;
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
        {
            if (kind == EffectKind.Rain)
                Splash(p.X, height - Next(2.0, 30.0) * p.Depth);
            Reset(ref p, width, height, false);
        }
        else if (rises && p.Y > height + margin)
            p.Y = height + margin;
        else if (!rises && p.Y < -margin * 3.0)
            p.Y = -margin * 3.0;
    }

    private void Pop(ref Particle p, double width, double height)
    {
        AddBurst(p.X, p.Y, 0, 0, 0.35, p.Radius * 2.2, true);
        int drops = 5 + _random.Next(4);
        for (int i = 0; i < drops; i++)
        {
            double angle = Math.PI * 2.0 * i / drops + Next(-0.3, 0.3);
            double velocity = Next(60.0, 140.0);
            AddBurst(p.X, p.Y, Math.Cos(angle) * velocity, Math.Sin(angle) * velocity, Next(0.25, 0.45), Next(0.8, 1.6), false);
        }
        Reset(ref p, width, height, false);
    }

    private void Splash(double x, double y)
    {
        AddBurst(x, y, 0, 0, 0.4, Next(3.0, 6.0), true);
        for (int i = 0; i < 2; i++)
            AddBurst(x, y, Next(-40.0, 40.0), Next(-90.0, -50.0), 0.3, 0.8, false);
    }

    private void AddBurst(double x, double y, double vx, double vy, double life, double size, bool ring)
    {
        if (_burstCount >= MaxBursts)
            return;
        _bursts[_burstCount++] = new Burst { X = x, Y = y, Vx = vx, Vy = vy, Life = life, Size = size, Ring = ring };
    }

    private void AdvanceBursts(double dt)
    {
        for (int i = _burstCount - 1; i >= 0; i--)
        {
            ref Burst b = ref _bursts[i];
            b.Age += dt;
            if (b.Age >= b.Life)
            {
                _bursts[i] = _bursts[--_burstCount];
                continue;
            }
            b.Vy += 260.0 * dt;
            b.X += b.Vx * dt;
            b.Y += b.Vy * dt;
        }
    }

    private void AdvanceMeteor(double dt, double width, double height, double speed)
    {
        if (_meteor.Life > 0)
        {
            _meteor.Age += dt;
            _meteor.X += _meteor.Vx * dt;
            _meteor.Y += _meteor.Vy * dt;
            if (_meteor.Age >= _meteor.Life)
                _meteor.Life = 0;
            return;
        }
        _meteorTimer -= dt * speed;
        if (_meteorTimer > 0)
            return;
        _meteorTimer = Next(5.0, 11.0);
        double angle = Next(0.35, 0.6);
        double velocity = Next(650.0, 900.0);
        _meteor = new Meteor
        {
            X = Next(width * 0.1, width * 0.8),
            Y = Next(0.0, height * 0.35),
            Vx = Math.Cos(angle) * velocity,
            Vy = Math.Sin(angle) * velocity,
            Life = Next(0.6, 0.95),
        };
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
        if (preset == null || _solid.Length == 0)
            return;
        bool dark = IsThemeDark();
        if (dark != _themeDark)
            BuildBrushes();
        EffectKind kind = preset.Kind;
        for (int i = 0; i < _count; i++)
        {
            ref Particle p = ref _particles[i];
            int shade = Shade(ref p, kind);
            switch (kind)
            {
                case EffectKind.Snow:
                    DrawSnow(dc, ref p, shade);
                    break;
                case EffectKind.Rain:
                    DrawRain(dc, ref p, shade);
                    break;
                case EffectKind.Stars:
                    DrawStar(dc, ref p, shade);
                    break;
                case EffectKind.Fireflies:
                    DrawGlow(dc, ref p, shade, 4.5);
                    break;
                case EffectKind.Petals:
                    DrawShape(dc, ref p, shade, PetalShape, p.Radius * 1.4);
                    break;
                case EffectKind.Bubbles:
                    DrawBubble(dc, ref p, shade);
                    break;
                case EffectKind.Embers:
                    DrawEmber(dc, ref p, shade);
                    break;
                default:
                    DrawConfetti(dc, ref p, shade);
                    break;
            }
        }
        DrawBursts(dc);
        if (kind == EffectKind.Stars && _meteor.Life > 0)
            DrawMeteor(dc);
    }

    private void DrawSnow(DrawingContext dc, ref Particle p, int shade)
    {
        Point center = new(p.X, p.Y);
        if (p.Depth > 0.82 && p.Radius > 2.4)
        {
            dc.DrawEllipse(_glow[p.Palette][shade], null, center, p.Radius * 2.2, p.Radius * 2.2);
            Pen pen = _pens[p.Palette][shade];
            double arm = p.Radius * 1.7;
            for (int a = 0; a < 3; a++)
            {
                double angle = p.Angle + a * Math.PI / 3.0;
                Vector v = new(Math.Cos(angle) * arm, Math.Sin(angle) * arm);
                dc.DrawLine(pen, center - v, center + v);
            }
            return;
        }
        dc.DrawEllipse(_glow[p.Palette][shade], null, center, p.Radius * 1.8, p.Radius * 1.8);
        dc.DrawEllipse(_solid[p.Palette][shade], null, center, p.Radius * 0.7, p.Radius * 0.7);
    }

    private void DrawRain(DrawingContext dc, ref Particle p, int shade)
    {
        double length = 10.0 + p.Depth * 18.0;
        double slope = p.Drift * 1.6 / (p.Speed * 7.0);
        Point head = new(p.X, p.Y);
        Point tail = new(p.X - slope * length, p.Y - length);
        Pen pen = _pens[p.Palette][shade];
        dc.DrawLine(pen, tail, head);
    }

    private void DrawStar(DrawingContext dc, ref Particle p, int shade)
    {
        Point center = new(p.X, p.Y);
        dc.DrawEllipse(_glow[p.Palette][shade], null, center, p.Radius * 3.0, p.Radius * 3.0);
        dc.DrawEllipse(_solid[p.Palette][shade], null, center, p.Radius * 0.6, p.Radius * 0.6);
        if (p.Depth > 0.78 && shade >= Shades - 2)
        {
            double arm = p.Radius * 4.5;
            dc.DrawLine(_sparklePen, new Point(p.X - arm, p.Y), new Point(p.X + arm, p.Y));
            dc.DrawLine(_sparklePen, new Point(p.X, p.Y - arm), new Point(p.X, p.Y + arm));
        }
    }

    private void DrawGlow(DrawingContext dc, ref Particle p, int shade, double halo)
    {
        Point center = new(p.X, p.Y);
        dc.DrawEllipse(_glow[p.Palette][shade], null, center, p.Radius * halo, p.Radius * halo);
        dc.DrawEllipse(_solid[p.Palette][Shades - 1], null, center, p.Radius * 0.55, p.Radius * 0.55);
    }

    private void DrawEmber(DrawingContext dc, ref Particle p, int shade)
    {
        double fade = 1.0 - Math.Clamp(p.Age / p.Life, 0.0, 1.0);
        int s = Math.Clamp((int)(shade * fade + 0.5), 0, Shades - 1);
        Point center = new(p.X, p.Y);
        Point trail = new(p.X - (p.Drift + Math.Sin(p.Phase * 1.7) * 16.0) * 0.05, p.Y + p.Speed * 0.06);
        dc.DrawLine(_pens[p.Palette][Math.Max(0, s - 2)], trail, center);
        dc.DrawEllipse(_glow[p.Palette][s], null, center, p.Radius * 2.6 * fade + 1.0, p.Radius * 2.6 * fade + 1.0);
        dc.DrawEllipse(_solid[p.Palette][s], null, center, p.Radius * 0.6, p.Radius * 0.6);
    }

    private void DrawBubble(DrawingContext dc, ref Particle p, int shade)
    {
        double wobble = Math.Sin(p.Phase * 2.3) * 0.06;
        double rx = p.Radius * 2.4 * (1.0 + wobble);
        double ry = p.Radius * 2.4 * (1.0 - wobble);
        Point center = new(p.X, p.Y);
        dc.DrawEllipse(_bubbleBody[shade], _pens[p.Palette][shade], center, rx, ry);
        dc.DrawEllipse(_highlight, null, new Point(p.X - rx * 0.38, p.Y - ry * 0.42), rx * 0.22, ry * 0.14);
    }

    private void DrawShape(DrawingContext dc, ref Particle p, int shade, Geometry shape, double scale)
    {
        double flip = Math.Cos(p.Phase * 0.9);
        dc.PushTransform(new MatrixTransform(Rotation(p.X, p.Y, p.Angle, scale * Math.Max(0.15, Math.Abs(flip)), scale)));
        dc.DrawGeometry(flip >= 0 ? _solid[p.Palette][shade] : _glow[p.Palette][shade], null, shape);
        dc.Pop();
    }

    private void DrawConfetti(DrawingContext dc, ref Particle p, int shade)
    {
        double flip = Math.Cos(p.Phase * 1.9);
        double w = p.Radius * 2.6 * Math.Max(0.12, Math.Abs(flip));
        double h = p.Radius * (p.Palette % 2 == 0 ? 1.4 : 3.2);
        dc.PushTransform(new MatrixTransform(Rotation(p.X, p.Y, p.Angle, 1.0, 1.0)));
        dc.DrawRectangle(_solid[p.Palette][flip >= 0 ? shade : Math.Max(0, shade - 3)], null, new Rect(-w / 2.0, -h / 2.0, w, h));
        dc.Pop();
    }

    private void DrawBursts(DrawingContext dc)
    {
        if (_burstCount == 0 || _solid.Length == 0)
            return;
        for (int i = 0; i < _burstCount; i++)
        {
            ref Burst b = ref _bursts[i];
            double t = b.Age / b.Life;
            int shade = Math.Clamp((int)((1.0 - t) * (Shades - 1)), 0, Shades - 1);
            Point center = new(b.X, b.Y);
            if (b.Ring)
            {
                double r = b.Size * (1.0 + t * 1.2);
                dc.DrawEllipse(null, _pens[0][shade], center, r, r * (_preset?.Kind == EffectKind.Rain ? 0.35 : 1.0));
            }
            else
            {
                dc.DrawEllipse(_solid[0][shade], null, center, b.Size, b.Size);
            }
        }
    }

    private void DrawMeteor(DrawingContext dc)
    {
        double t = _meteor.Age / _meteor.Life;
        double fade = Math.Sin(Math.PI * t);
        Vector direction = new(_meteor.Vx, _meteor.Vy);
        direction.Normalize();
        Point head = new(_meteor.X, _meteor.Y);
        Point tail = head - direction * (90.0 + 60.0 * fade);
        dc.PushOpacity(fade);
        dc.DrawLine(_meteorPen, tail, head);
        dc.DrawEllipse(_solid[0][Shades - 1], null, head, 1.6, 1.6);
        dc.Pop();
    }

    private static Matrix Rotation(double x, double y, double angle, double scaleX, double scaleY)
    {
        Matrix matrix = Matrix.Identity;
        matrix.Scale(scaleX, scaleY);
        matrix.Rotate(angle * 180.0 / Math.PI);
        matrix.Translate(x, y);
        return matrix;
    }

    private static Geometry CreatePetal()
    {
        Geometry petal = Geometry.Parse("M 0,-3 C 2.2,-2.4 2.4,1.4 0,3 C -2.4,1.4 -2.2,-2.4 0,-3 Z");
        petal.Freeze();
        return petal;
    }

    private static int Shade(ref Particle p, EffectKind kind)
    {
        double level = kind switch
        {
            EffectKind.Stars => 0.25 + 0.75 * (0.5 + 0.5 * Math.Sin(p.Phase * 2.2)) * p.Depth,
            EffectKind.Fireflies => 0.15 + 0.85 * Math.Pow(0.5 + 0.5 * Math.Sin(p.Phase * 1.4), 2.0),
            EffectKind.Embers => 0.5 + 0.5 * p.Depth * (0.7 + 0.3 * Math.Sin(p.Phase * 6.0)),
            EffectKind.Bubbles => 0.45 + 0.55 * p.Depth,
            _ => 0.3 + 0.7 * p.Depth,
        };
        return Math.Clamp((int)(level * (Shades - 1) + 0.5), 0, Shades - 1);
    }

    private bool IsThemeDark() =>
        TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush text && text.Color.R + text.Color.G + text.Color.B < 384;

    private static T Frozen<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private void BuildBrushes()
    {
        EffectPreset? preset = _preset;
        if (preset == null)
        {
            _solid = [];
            _glow = [];
            _pens = [];
            return;
        }
        _themeDark = IsThemeDark();
        Color[] colors = preset.Kind == EffectKind.Confetti && preset.Color.Length == 0 ? ConfettiColors : [BaseColor(preset)];
        double opacity = Math.Clamp(preset.Opacity, 0.05, 1.0);
        double penWidth = preset.Kind switch
        {
            EffectKind.Rain => 1.3,
            EffectKind.Snow => 0.9,
            EffectKind.Bubbles => 1.1,
            _ => 1.0,
        };
        _solid = new Brush[colors.Length][];
        _glow = new Brush[colors.Length][];
        _pens = new Pen[colors.Length][];
        for (int c = 0; c < colors.Length; c++)
        {
            _solid[c] = new Brush[Shades];
            _glow[c] = new Brush[Shades];
            _pens[c] = new Pen[Shades];
            for (int s = 0; s < Shades; s++)
            {
                byte alpha = (byte)Math.Clamp((40 + s * 30) * opacity, 0, 255);
                Color color = Color.FromArgb(alpha, colors[c].R, colors[c].G, colors[c].B);
                _solid[c][s] = Frozen(new SolidColorBrush(color));
                RadialGradientBrush glow = new();
                glow.GradientStops.Add(new GradientStop(color, 0.0));
                glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha / 3), color.R, color.G, color.B), 0.45));
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0));
                _glow[c][s] = Frozen(glow);
                Brush stroke = preset.Kind == EffectKind.Rain
                    ? Frozen(new LinearGradientBrush(Color.FromArgb(0, color.R, color.G, color.B), color, new Point(0, 0), new Point(0, 1)) { MappingMode = BrushMappingMode.RelativeToBoundingBox })
                    : _solid[c][s];
                _pens[c][s] = Frozen(new Pen(stroke, penWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            }
        }
        Color baseColor = colors[0];
        _bubbleBody = new Brush[Shades];
        for (int s = 0; s < Shades; s++)
        {
            double a = (0.35 + s * 0.09) * opacity;
            RadialGradientBrush body = new() { GradientOrigin = new Point(0.35, 0.3) };
            body.GradientStops.Add(new GradientStop(Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B), 0.0));
            body.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(20 * a), 0x9A, 0xE6, 0xFF), 0.55));
            body.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(90 * a), 0xE8, 0xA6, 0xFF), 0.85));
            body.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(160 * a), baseColor.R, baseColor.G, baseColor.B), 1.0));
            _bubbleBody[s] = Frozen(body);
        }
        _highlight = Frozen(new SolidColorBrush(Color.FromArgb((byte)(200 * opacity), 255, 255, 255)));
        _sparklePen = Frozen(new Pen(_solid[0][Shades - 3], 0.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        LinearGradientBrush meteor = new(Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B), Color.FromArgb((byte)(255 * opacity), baseColor.R, baseColor.G, baseColor.B), new Point(0, 0), new Point(1, 1));
        _meteorPen = Frozen(new Pen(Frozen(meteor), 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        for (int i = 0; i < _count; i++)
            _particles[i].Palette = _random.Next(colors.Length);
    }

    private Color BaseColor(EffectPreset preset)
    {
        if (preset.Color.Length > 0)
        {
            try
            {
                if (ColorConverter.ConvertFromString(preset.Color) is Color custom)
                    return custom;
            }
            catch (FormatException) { }
        }
        return preset.Kind switch
        {
            EffectKind.Fireflies => Color.FromRgb(0xFF, 0xE0, 0x7A),
            EffectKind.Embers => Color.FromRgb(0xFF, 0x86, 0x2E),
            EffectKind.Petals => Color.FromRgb(0xFF, 0xB3, 0xCF),
            EffectKind.Bubbles => _themeDark ? Color.FromRgb(0x3A, 0x6E, 0xA8) : Color.FromRgb(0xD8, 0xF1, 0xFF),
            EffectKind.Rain => _themeDark ? Color.FromRgb(0x2E, 0x4A, 0x6A) : Color.FromRgb(0xB8, 0xD4, 0xF0),
            EffectKind.Stars => _themeDark ? Color.FromRgb(0x30, 0x30, 0x48) : Color.FromRgb(0xF4, 0xF1, 0xFF),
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
            _particles[i].Palette = _solid.Length > 1 ? _random.Next(_solid.Length) : 0;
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
        p.Radius = kind switch
        {
            EffectKind.Stars => 0.6 + depth * 1.3,
            EffectKind.Bubbles => 2.0 + depth * 4.5,
            EffectKind.Petals => 2.5 + depth * 2.5,
            EffectKind.Confetti => 2.0 + depth * 2.0,
            EffectKind.Embers => 0.8 + depth * 1.4,
            _ => 1.0 + depth * 2.4,
        } * size;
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
        p.Angle = _random.NextDouble() * Math.PI * 2.0;
        p.Spin = Next(-2.5, 2.5);
        p.Age = 0;
        p.Life = kind switch
        {
            EffectKind.Bubbles => Next(4.0, 14.0),
            EffectKind.Embers => Next(2.5, 6.0),
            _ => double.MaxValue,
        };
        if (initial && kind is EffectKind.Bubbles or EffectKind.Embers)
            p.Age = Next(0.0, p.Life * 0.8);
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
        _burstCount = 0;
        GC.SuppressFinalize(this);
    }
}
