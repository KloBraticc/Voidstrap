using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Voidstrap.Integrations.Keystrokes;

internal sealed class KeystrokeRgbEffect : IDisposable
{
    public const double MinSpeed = 25;

    public const double MaxSpeed = 300;

    private const double SecondsPerCycle = 6;

    private const double KeyLightness = 0.35;

    private const double LineLightness = 0.65;

    private const double PressedLightness = 0.45;

    private const double TextOnColorLightness = 0.9;

    private const double TextOnLightKeyLightness = 0.35;

    private static readonly int FrameMs = LowEndPc.Processor ? 100 : 50;

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(FrameMs) };
    private readonly FrameworkElement _view;
    private readonly bool _wave;
    private readonly bool _colorKeys;
    private readonly bool _colorText;
    private readonly bool _colorBorder;
    private readonly bool _colorPressed;
    private readonly double _cyclesPerSecond;
    private readonly List<Painted> _painted = [];
    private bool _placed;

    private sealed record Painted(FrameworkElement Element, double Lightness, SolidColorBrush Brush)
    {
        public double Distance { get; set; }
    }

    private KeystrokeRgbEffect(FrameworkElement view, AppSettings settings)
    {
        _view = view;
        _wave = settings.KeystrokesRgbMode == KeystrokesRgbMode.Wave;
        _colorKeys = settings.KeystrokesRgbKeys;
        _colorText = settings.KeystrokesRgbText;
        _colorBorder = settings.KeystrokesRgbBorder;
        _colorPressed = settings.KeystrokesRgbPressed;
        _cyclesPerSecond = SafeSpeed(settings.KeystrokesRgbSpeed) / 100 / SecondsPerCycle;
        _timer.Tick += OnTick;
        _view.SizeChanged += OnSizeChanged;
    }

    public static double SafeSpeed(double speed) => double.IsFinite(speed) ? Math.Clamp(speed, MinSpeed, MaxSpeed) : 100;

    public static KeystrokeRgbEffect? Create(
        FrameworkElement view,
        IEnumerable<KeystrokeKeyVisual> keys,
        IEnumerable<TextBlock> cpsTexts,
        IEnumerable<FrameworkElement> mouseDots
    )
    {
        AppSettings settings = App.Settings.Prop;
        if (settings.KeystrokesRgbMode == KeystrokesRgbMode.Off)
            return null;
        KeystrokeRgbEffect effect = new(view, settings);
        foreach (TextBlock text in cpsTexts)
            effect.Color(text, TextBlock.ForegroundProperty, effect._colorText, LineLightness);
        foreach (KeystrokeKeyVisual key in keys)
            effect.ColorKey(key);
        foreach (FrameworkElement dot in mouseDots)
        {
            effect.Color(dot, Shape.FillProperty, effect._colorPressed, LineLightness);
            if (dot.Parent is Border circle)
                effect.ColorFrame(circle);
        }
        effect.Paint();
        return effect;
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        _view.SizeChanged -= OnSizeChanged;
        _painted.Clear();
    }

    private void ColorKey(KeystrokeKeyVisual key)
    {
        ColorFrame(key.Key);
        if (key.Highlight.Background is not ImageBrush)
            Color(key.Highlight, Border.BackgroundProperty, _colorPressed, PressedLightness);
        if (_colorText)
            key.Foreground = key.CpsForeground = AddBrush(key.Key, TextLightness(key.Key.Background));
    }

    private double TextLightness(Brush background)
    {
        if (_colorKeys && background is not ImageBrush)
            return TextOnColorLightness;
        bool isLight = background is SolidColorBrush { Color: { A: > 127 } color } && color.R + color.G + color.B > 382;
        return isLight ? TextOnLightKeyLightness : LineLightness;
    }

    private void ColorFrame(Border frame)
    {
        if (frame.Background is not ImageBrush)
            Color(frame, Border.BackgroundProperty, _colorKeys, KeyLightness);
        Color(frame, Border.BorderBrushProperty, _colorBorder, LineLightness);
        if (_colorBorder && frame.BorderThickness == default)
            frame.BorderThickness = new Thickness(1);
    }

    private void Color(FrameworkElement element, DependencyProperty property, bool wanted, double lightness)
    {
        if (wanted)
            element.SetValue(property, AddBrush(element, lightness));
    }

    private SolidColorBrush AddBrush(FrameworkElement element, double lightness)
    {
        SolidColorBrush brush = new();
        _painted.Add(new Painted(element, lightness, brush));
        return brush;
    }

    private void OnTick(object? sender, EventArgs e) => Paint();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => _placed = false;

    private void Paint()
    {
        if (_wave && !_placed)
            Place();
        double time = Stopwatch.GetElapsedTime(0).TotalSeconds * _cyclesPerSecond;
        foreach (Painted painted in _painted)
        {
            double hue = time - painted.Distance;
            painted.Brush.Color = WindowBackdrop.FromHsl(hue - Math.Floor(hue), 1, painted.Lightness);
        }
    }

    private void Place()
    {
        double length = _view.ActualWidth + _view.ActualHeight;
        if (length <= 0)
            return;
        _placed = true;
        foreach (Painted painted in _painted)
        {
            FrameworkElement element = painted.Element;
            if (!element.IsDescendantOf(_view))
                continue;
            Point place = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), _view);
            painted.Distance = (place.X + place.Y) / length;
        }
    }
}
