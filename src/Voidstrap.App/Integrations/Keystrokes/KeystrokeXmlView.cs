using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Xml.Linq;
using Voidstrap.UI.Elements.Bootstrapper;

namespace Voidstrap.Integrations.Keystrokes;

internal sealed class KeystrokeXmlView : ContentControl, IKeystrokeThemeHost, IDisposable
{
    private const int CpsIntervalMs = 500;

    private const int ClickWindowMs = 1000;

    private const int MouseIntervalMs = 33;

    private const int ReleaseFadeMs = 130;

    private const double MouseDecayMs = 120.0;

    private static readonly DoubleAnimation ReleaseFade = CreateReleaseFade();
    private readonly DispatcherTimer _cpsTimer = new() { Interval = TimeSpan.FromMilliseconds(CpsIntervalMs) };
    private readonly DispatcherTimer _mouseTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(MouseIntervalMs) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly bool _liveInput;
    private readonly List<KeystrokeKeyVisual> _keys = [];
    private readonly List<(string Input, TextBlock Text, string Format)> _cpsTexts = [];
    private readonly Dictionary<string, Queue<double>> _clicks = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(FrameworkElement Dot, double Travel, TranslateTransform Move, ScaleTransform Scale)> _circles = [];
    private readonly HashSet<string> _held = new(StringComparer.OrdinalIgnoreCase);
    private string _themeDirectory = string.Empty;
    private string? _configured;
    private KeystrokeRgbEffect? _rgb;
    private double _mouseX;
    private double _mouseY;
    private double _pendingDx;
    private double _pendingDy;
    private double _lastMouseFrame;
    private bool _disposed;

    public event Action<string?>? ThemeStateChanged;

    public KeystrokeXmlView(bool liveInput = false)
    {
        _liveInput = liveInput;
        Voidstrap.UI.CornerStyle.SetKeep(this, true);
        Focusable = false;
        _cpsTimer.Tick += OnCpsTick;
        _mouseTimer.Tick += OnMouseTick;
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
    }

    public bool IsRunning { get; private set; }

    internal IReadOnlyList<KeystrokeKeyVisual> Keys => _keys;

    string ICustomThemeHost.ThemeDir => _themeDirectory;

    List<string> ICustomThemeHost.UsedNames { get; } = [];

    bool ICustomThemeHost.AllowsElement(string name) => !CustomDialog.IsDialogOnlyElement(name);

    XElement? IKeystrokeThemeHost.KeyStyle { get; set; }

    void IKeystrokeThemeHost.AddKey(KeystrokeKeyVisual key)
    {
        _keys.Add(key);
        if (key.Cps != null)
            ((IKeystrokeThemeHost)this).AddCpsText(key.Input, key.Cps, key.CpsFormat);
    }

    void IKeystrokeThemeHost.AddCpsText(string input, TextBlock text, string format)
    {
        _cpsTexts.Add((input, text, format));
        _clicks.TryAdd(input, new());
    }

    void IKeystrokeThemeHost.AddMouseCircle(FrameworkElement dot, double travel)
    {
        TranslateTransform move = new();
        ScaleTransform scale = new();
        dot.RenderTransform = new TransformGroup { Children = { scale, move } };
        _circles.Add((dot, travel, move, scale));
    }

    public static string? Validate(string source, string themeDirectory)
    {
        Application? application = Application.Current;
        if (application == null)
            return null;
        return application.Dispatcher.Invoke(() =>
        {
            using KeystrokeXmlView view = new();
            return view.Load(source, themeDirectory);
        });
    }

    public void LoadConfigured(bool force = false)
    {
        AppSettings settings = App.Settings.Prop;
        KeystrokeTheme theme = KeystrokeThemeManager.ActiveTheme;
        string source = KeystrokeThemeLook.Apply(theme.GetXml(), KeystrokeThemeLook.For(theme.Name));
        string signature = string.Join(
            '|',
            theme.Name,
            SystemAccent.Get(),
            settings.KeystrokesShowKeys,
            settings.KeystrokesShowMouseButtons,
            settings.KeystrokesShowSpaceAndShift,
            settings.KeystrokesShowCps,
            settings.KeystrokesRgbMode,
            settings.KeystrokesRgbSpeed,
            settings.KeystrokesRgbKeys,
            settings.KeystrokesRgbText,
            settings.KeystrokesRgbBorder,
            settings.KeystrokesRgbPressed,
            source
        );
        if (!force && signature == _configured && IsRunning)
            return;
        string folder = KeystrokeThemeManager.GetThemeFolder(theme.Name);
        if (Load(source, folder) != null)
            Load(KeystrokeXmlTemplates.Classic, folder);
        StartRgb();
        _configured = signature;
    }

    private void StartRgb()
    {
        _rgb = KeystrokeRgbEffect.Create(this, _keys, _cpsTexts.Select(static item => item.Text), _circles.Select(static circle => circle.Dot));
        if (_rgb == null)
            return;
        foreach (KeystrokeKeyVisual key in _keys)
            ApplyText(key, _held.Contains(key.Input));
        if (IsLoaded)
            _rgb.Start();
    }

    public string? Load(string source, string themeDirectory)
    {
        string[] held = [.. _held];
        Reset();
        _themeDirectory = themeDirectory;
        try
        {
            Content = CustomDialog.BuildKeystrokeOverlay(this, source);
        }
        catch (Exception ex)
        {
            Reset();
            ThemeStateChanged?.Invoke(ex.Message);
            return ex.Message;
        }
        IsRunning = true;
        foreach (string input in _liveInput ? _keys.Select(static key => key.Input).Where(KeystrokeInputService.IsDown).ToArray() : held)
            SetKey(input, true);
        UpdateCps();
        StartTimers();
        ThemeStateChanged?.Invoke(null);
        return null;
    }

    public bool Uses(string name) =>
        _keys.Any(key => key.Input.Equals(name, StringComparison.OrdinalIgnoreCase)) || _clicks.ContainsKey(name);

    public void SetKey(string name, bool down)
    {
        if (!IsRunning || (down ? !_held.Add(name) : !_held.Remove(name)))
            return;
        foreach (KeystrokeKeyVisual key in _keys)
        {
            if (key.Input.Equals(name, StringComparison.OrdinalIgnoreCase))
                ApplyState(key, down);
        }
        if (down && _clicks.TryGetValue(name, out Queue<double>? clicks))
        {
            clicks.Enqueue(_clock.Elapsed.TotalMilliseconds);
            UpdateCps();
        }
        if (KeystrokeKeyNames.IsClickButton(name))
        {
            double scale = _held.Any(KeystrokeKeyNames.IsClickButton) ? 1.2 : 1.0;
            foreach (var circle in _circles)
                circle.Scale.ScaleX = circle.Scale.ScaleY = scale;
        }
    }

    public void ReleaseKeys()
    {
        foreach (string name in _held.ToArray())
            SetKey(name, false);
    }

    public void AddMouse(double dx, double dy)
    {
        _pendingDx += dx;
        _pendingDy += dy;
    }

    private void OnViewLoaded(object sender, RoutedEventArgs e) => StartTimers();

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        _cpsTimer.Stop();
        _mouseTimer.Stop();
        _rgb?.Stop();
    }

    private void StartTimers()
    {
        if (!IsRunning || !IsLoaded)
            return;
        _rgb?.Start();
        if (_cpsTexts.Count > 0)
            _cpsTimer.Start();
        if (_circles.Count > 0)
        {
            _lastMouseFrame = _clock.Elapsed.TotalMilliseconds;
            _mouseTimer.Start();
        }
    }

    private void Reset()
    {
        _cpsTimer.Stop();
        _mouseTimer.Stop();
        _rgb?.Dispose();
        _rgb = null;
        IsRunning = false;
        _configured = null;
        _keys.Clear();
        _cpsTexts.Clear();
        _clicks.Clear();
        _circles.Clear();
        _held.Clear();
        _mouseX = _mouseY = _pendingDx = _pendingDy = 0;
        ((ICustomThemeHost)this).UsedNames.Clear();
        ((IKeystrokeThemeHost)this).KeyStyle = null;
    }

    private static void ApplyState(KeystrokeKeyVisual key, bool down)
    {
        key.Highlight.BeginAnimation(OpacityProperty, null);
        key.Highlight.Opacity = down ? 1.0 : 0.0;
        if (!down)
            key.Highlight.BeginAnimation(OpacityProperty, ReleaseFade);
        ApplyText(key, down);
        key.Key.RenderTransform = down && Math.Abs(key.PressedScale - 1.0) > 0.001 ? new ScaleTransform(key.PressedScale, key.PressedScale) : Transform.Identity;
    }

    private static void ApplyText(KeystrokeKeyVisual key, bool down)
    {
        key.Label.Foreground = down ? key.PressedForeground : key.Foreground;
        if (key.Cps != null)
            key.Cps.Foreground = down ? key.PressedCpsForeground : key.CpsForeground;
    }

    private static DoubleAnimation CreateReleaseFade()
    {
        DoubleAnimation animation = new(1.0, 0.0, TimeSpan.FromMilliseconds(ReleaseFadeMs), FillBehavior.Stop);
        animation.Freeze();
        return animation;
    }

    private void OnCpsTick(object? sender, EventArgs e) => UpdateCps();

    private void UpdateCps()
    {
        double oldest = _clock.Elapsed.TotalMilliseconds - ClickWindowMs;
        foreach (Queue<double> clicks in _clicks.Values)
        {
            while (clicks.TryPeek(out double click) && click < oldest)
                clicks.Dequeue();
        }
        foreach (var (input, text, format) in _cpsTexts)
        {
            string next = FormatCps(format, _clicks[input].Count);
            if (text.Text != next)
                text.Text = next;
        }
    }

    private static string FormatCps(string format, int value)
    {
        try
        {
            return string.Format(CultureInfo.InvariantCulture, format, value);
        }
        catch (FormatException)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void OnMouseTick(object? sender, EventArgs e)
    {
        if (_liveInput)
        {
            (double dx, double dy) = KeystrokeInputService.TakeMouseMotion();
            AddMouse(dx, dy);
        }
        double now = _clock.Elapsed.TotalMilliseconds;
        double decay = Math.Exp(-Math.Max(0, now - _lastMouseFrame) / MouseDecayMs);
        _lastMouseFrame = now;
        if (_pendingDx == 0 && _pendingDy == 0 && _mouseX == 0 && _mouseY == 0)
            return;
        _mouseX = Glide(_mouseX, _pendingDx, decay);
        _mouseY = Glide(_mouseY, _pendingDy, decay);
        _pendingDx = _pendingDy = 0;
        double length = Math.Max(1, Math.Sqrt(_mouseX * _mouseX + _mouseY * _mouseY));
        foreach (var circle in _circles)
        {
            circle.Move.X = Math.Round(_mouseX / length * circle.Travel, 1);
            circle.Move.Y = Math.Round(_mouseY / length * circle.Travel, 1);
        }
    }

    private static double Glide(double position, double moved, double decay)
    {
        double next = Math.Clamp((position + moved / MouseDecayMs) * decay, -1, 1);
        return Math.Abs(next) < 0.0001 ? 0 : next;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cpsTimer.Tick -= OnCpsTick;
        _mouseTimer.Tick -= OnMouseTick;
        Loaded -= OnViewLoaded;
        Unloaded -= OnViewUnloaded;
        Reset();
        Content = null;
        GC.SuppressFinalize(this);
    }
}
