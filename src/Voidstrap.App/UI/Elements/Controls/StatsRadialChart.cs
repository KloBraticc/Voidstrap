using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Voidstrap.UI.Elements.Controls
{
    public sealed class StatsRadialChart : FrameworkElement
    {
        private const double GrowMs = 1100;
        private const double Stagger = 0.06;
        private const double RingShare = 0.58;
        private const double ThicknessShare = 0.7;
        private const double LiftPixels = 3;

        private readonly Stopwatch _growClock = new();

        private IReadOnlyList<StatsRing> _rings = Array.Empty<StatsRing>();
        private double[] _emphasis = Array.Empty<double>();
        private double[] _lift = Array.Empty<double>();
        private int _hover = -1;
        private bool _ticking;
        private bool _loaded;

        public event EventHandler? HoverChanged;

        public StatsRadialChart()
        {
            SnapsToDevicePixels = true;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        public int HoverIndex => _hover;

        public void SetRings(IReadOnlyList<StatsRing> rings)
        {
            _rings = rings;
            _emphasis = Enumerable.Repeat(1.0, rings.Count).ToArray();
            _lift = new double[rings.Count];
            _hover = -1;
            _growClock.Restart();
            StartTicking();
            InvalidateVisual();
            HoverChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Highlight(int index)
        {
            int next = index >= 0 && index < _rings.Count ? index : -1;
            if (next == _hover)
                return;
            _hover = next;
            StartTicking();
            InvalidateVisual();
            HoverChanged?.Invoke(this, EventArgs.Empty);
        }

        public static Color RingColor(Color accent, int index, int count)
        {
            if (index <= 0 || count <= 1)
                return accent;
            ToHsl(accent, out double hue, out double saturation, out double lightness);
            hue = (hue + 360.0 * index / count) % 360;
            return FromHsl(hue, Math.Max(saturation, 0.5), lightness, accent.A);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Highlight(RingAt(e.GetPosition(this)));
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            Highlight(-1);
        }

        protected override void OnRender(DrawingContext dc)
        {
            int count = _rings.Count;
            (Point center, double outer, double band) = RingGeometry();
            if (count == 0 || band <= 0)
                return;

            dc.DrawEllipse(Brushes.Transparent, null, center, outer + LiftPixels, outer + LiftPixels);

            Color text = TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush textBrush ? textBrush.Color : Colors.White;
            double baseThickness = band * ThicknessShare;
            Pen track = Frozen(new Pen(Solid(text, 0.07), baseThickness));
            double progress = GrowProgress;
            double span = Math.Max(0.1, 1 - Stagger * (count - 1));

            for (int i = 0; i < count; i++)
            {
                StatsRing ring = _rings[i];
                double radius = outer - band * i - baseThickness / 2;
                if (radius <= 0)
                    break;
                dc.DrawEllipse(null, track, center, radius, radius);

                double grow = Ease(Math.Clamp((progress - i * Stagger) / span, 0, 1));
                double sweep = Math.Clamp(ring.Percent / 100, 0, 1) * grow;
                if (sweep <= 0)
                    continue;

                Pen pen = Frozen(new Pen(Solid(ring.Color, 0.28 + 0.72 * _emphasis[i]), baseThickness + _lift[i] * LiftPixels)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                });
                if (sweep >= 0.9995)
                    dc.DrawEllipse(null, pen, center, radius, radius);
                else
                    dc.DrawGeometry(null, pen, Arc(center, radius, sweep));
            }
        }

        private double GrowProgress => _growClock.IsRunning ? Math.Min(1, _growClock.Elapsed.TotalMilliseconds / GrowMs) : 1;

        private (Point Center, double Outer, double Band) RingGeometry()
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            double outer = size / 2 - LiftPixels - 1;
            if (outer <= 0 || _rings.Count == 0)
                return (default, 0, 0);
            return (new Point(ActualWidth / 2, ActualHeight / 2), outer, outer * RingShare / _rings.Count);
        }

        private int RingAt(Point point)
        {
            (Point center, double outer, double band) = RingGeometry();
            if (band <= 0)
                return -1;
            double distance = (point - center).Length;
            if (distance > outer + LiftPixels)
                return -1;
            int index = (int)Math.Floor(Math.Max(0, outer - distance) / band);
            return index < _rings.Count ? index : -1;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _loaded = true;
            _growClock.Restart();
            StartTicking();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _loaded = false;
            StopTicking();
            _growClock.Reset();
            _hover = -1;
            Array.Fill(_emphasis, 1.0);
            Array.Fill(_lift, 0.0);
        }

        private void StartTicking()
        {
            if (_ticking || !_loaded)
                return;
            _ticking = true;
            CompositionTarget.Rendering += OnRenderingTick;
        }

        private void StopTicking()
        {
            if (!_ticking)
                return;
            _ticking = false;
            CompositionTarget.Rendering -= OnRenderingTick;
        }

        private void OnRenderingTick(object? sender, EventArgs e)
        {
            bool busy = false;
            if (_growClock.IsRunning)
            {
                if (_growClock.Elapsed.TotalMilliseconds >= GrowMs)
                    _growClock.Reset();
                else
                    busy = true;
            }
            for (int i = 0; i < _emphasis.Length; i++)
            {
                _emphasis[i] = Approach(_emphasis[i], _hover < 0 || _hover == i ? 1 : 0, ref busy);
                _lift[i] = Approach(_lift[i], _hover == i ? 1 : 0, ref busy);
            }
            InvalidateVisual();
            if (!busy)
                StopTicking();
        }

        private static double Approach(double value, double target, ref bool busy)
        {
            double next = value + (target - value) * 0.22;
            if (Math.Abs(target - next) < 0.01)
                return target;
            busy = true;
            return next;
        }

        private static double Ease(double t) => 1 - Math.Pow(1 - t, 3);

        private static StreamGeometry Arc(Point center, double radius, double sweep)
        {
            double angle = sweep * 2 * Math.PI;
            Point start = new(center.X, center.Y - radius);
            Point end = new(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
            StreamGeometry geometry = new();
            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(start, false, false);
                context.ArcTo(end, new Size(radius, radius), 0, sweep > 0.5, SweepDirection.Clockwise, true, false);
            }
            geometry.Freeze();
            return geometry;
        }

        private static Brush Solid(Color color, double alpha)
        {
            SolidColorBrush brush = new(Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * color.A), color.R, color.G, color.B));
            if (brush.CanFreeze)
                brush.Freeze();
            return brush;
        }

        private static Pen Frozen(Pen pen)
        {
            if (pen.CanFreeze)
                pen.Freeze();
            return pen;
        }

        private static void ToHsl(Color color, out double hue, out double saturation, out double lightness)
        {
            double r = color.R / 255.0;
            double g = color.G / 255.0;
            double b = color.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            lightness = (max + min) / 2;
            if (max == min)
            {
                hue = 0;
                saturation = 0;
                return;
            }
            double delta = max - min;
            saturation = lightness > 0.5 ? delta / (2 - max - min) : delta / (max + min);
            if (max == r)
                hue = (g - b) / delta + (g < b ? 6 : 0);
            else if (max == g)
                hue = (b - r) / delta + 2;
            else
                hue = (r - g) / delta + 4;
            hue *= 60;
        }

        private static Color FromHsl(double hue, double saturation, double lightness, byte alpha)
        {
            if (saturation <= 0)
            {
                byte gray = ToByte(lightness);
                return Color.FromArgb(alpha, gray, gray, gray);
            }
            double q = lightness < 0.5 ? lightness * (1 + saturation) : lightness + saturation - lightness * saturation;
            double p = 2 * lightness - q;
            double h = hue / 360;
            return Color.FromArgb(alpha, ToByte(Channel(p, q, h + 1.0 / 3)), ToByte(Channel(p, q, h)), ToByte(Channel(p, q, h - 1.0 / 3)));
        }

        private static double Channel(double p, double q, double t)
        {
            if (t < 0)
                t += 1;
            if (t > 1)
                t -= 1;
            if (t < 1.0 / 6)
                return p + (q - p) * 6 * t;
            if (t < 0.5)
                return q;
            if (t < 2.0 / 3)
                return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }

        private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }
}
