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
    private const int StatsIntervalMs = 500;

    private const int TrailIntervalMs = 16;

    private const int MouseIntervalMs = 33;

    private const int ReleaseFadeMs = 130;

    private const double MouseDecayMs = 120.0;

    private static readonly int ReleaseFadeFrameRate = LowEndPc.Processor ? 30 : 60;

    private static readonly DoubleAnimation ReleaseFade = CreateReleaseFade();
    private readonly DispatcherTimer _statsTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(StatsIntervalMs) };
    private readonly DispatcherTimer _trailTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(TrailIntervalMs) };
    private readonly DispatcherTimer _mouseTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(MouseIntervalMs) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly KeystrokeTelemetry _telemetry = new();
    private readonly bool _liveInput;
    private readonly List<KeystrokeKeyVisual> _keys = [];
    private readonly List<(string Input, TextBlock Text, string Format)> _cpsTexts = [];
    private readonly List<KeystrokeStatVisual> _statTexts = [];
    private readonly HashSet<string> _trackedInputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(FrameworkElement Dot, double Travel, TranslateTransform Move, ScaleTransform Scale)> _circles = [];
    private readonly HashSet<string> _held = new(StringComparer.OrdinalIgnoreCase);
    private string[] _defaultStatInputs = [];
    private string _themeDirectory = string.Empty;
    private string? _configured;
    private int _statisticsReset;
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
        _statsTimer.Tick += OnStatsTick;
        _trailTimer.Tick += OnTrailTick;
        _mouseTimer.Tick += OnMouseTick;
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
        IsVisibleChanged += OnViewVisibleChanged;
    }

    public bool IsRunning { get; private set; }

    private bool IsShown => IsRunning && IsLoaded && IsVisible;

    internal IReadOnlyList<KeystrokeKeyVisual> Keys => _keys;

    internal IReadOnlyList<KeystrokeStatVisual> StatTexts => _statTexts;

    internal IReadOnlyList<(string Input, TextBlock Text, string Format)> CpsTexts => _cpsTexts;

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
    }

    void IKeystrokeThemeHost.AddStatText(KeystrokeStatVisual stat)
    {
        _statTexts.Add(stat);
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
        if (_statisticsReset != settings.KeystrokesStatisticsReset)
        {
            _statisticsReset = settings.KeystrokesStatisticsReset;
            ResetStatistics();
        }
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
        IEnumerable<TextBlock> texts = _cpsTexts.Select(static item => item.Text).Concat(_statTexts.Select(static item => item.Text));
        _rgb = KeystrokeRgbEffect.Create(this, _keys, texts, _circles.Select(static circle => circle.Dot));
        if (_rgb == null)
            return;
        foreach (KeystrokeKeyVisual key in _keys)
            ApplyText(key, _held.Contains(key.Input));
        if (IsShown)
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
        ConfigureTelemetry();
        double now = _clock.Elapsed.TotalMilliseconds;
        RefreshStatistics(now);
        foreach (string input in _liveInput ? _keys.Select(static key => key.Input).Where(KeystrokeInputService.IsDown).ToArray() : held)
            RestoreHeld(input);
        StartTimers();
        ThemeStateChanged?.Invoke(null);
        return null;
    }

    private void ConfigureTelemetry()
    {
        _defaultStatInputs = _keys
            .Where(static key => key.Key.Visibility == Visibility.Visible)
            .Select(static key => key.Input)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        IReadOnlyCollection<string>[] explicitScopes = _statTexts
            .Where(static stat => stat.Inputs != null)
            .Select(static stat => stat.Inputs!)
            .ToArray();
        string[] trackedInputs = _defaultStatInputs
            .Concat(_cpsTexts.Select(static item => item.Input))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _telemetry.Configure(trackedInputs, explicitScopes);

        _trackedInputs.Clear();
        foreach (string input in trackedInputs)
            _trackedInputs.Add(input);
        foreach (IReadOnlyCollection<string> scope in explicitScopes)
        {
            foreach (string input in scope)
                _trackedInputs.Add(input);
        }
    }

    private void RestoreHeld(string name)
    {
        if (!_held.Add(name))
            return;
        foreach (KeystrokeKeyVisual key in _keys)
        {
            if (key.Input.Equals(name, StringComparison.OrdinalIgnoreCase))
                ApplyState(key, true);
        }
        UpdateCircleScale(name);
    }

    public bool Uses(string name) =>
        _trackedInputs.Contains(name) || _keys.Any(key => key.Input.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void SetKey(string name, bool down)
    {
        if (!IsRunning || (down ? !_held.Add(name) : !_held.Remove(name)))
            return;
        double now = _clock.Elapsed.TotalMilliseconds;
        foreach (KeystrokeKeyVisual key in _keys)
        {
            if (!key.Input.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;
            ApplyState(key, down);
            if (down)
                key.PressTrail?.Spawn(now);
            else
                key.PressTrail?.Release(now);
        }
        if (down && _trackedInputs.Contains(name))
        {
            _telemetry.RecordPress(name, now);
            RefreshStatistics(now);
            StartStatsTimer();
        }
        StartTrailTimer();
        UpdateCircleScale(name);
    }

    private void UpdateCircleScale(string name)
    {
        if (!KeystrokeKeyNames.IsClickButton(name))
            return;
        double scale = _held.Any(KeystrokeKeyNames.IsClickButton) ? 1.2 : 1.0;
        foreach (var circle in _circles)
            circle.Scale.ScaleX = circle.Scale.ScaleY = scale;
    }

    public void ReleaseKeys()
    {
        foreach (string name in _held.ToArray())
            SetKey(name, false);
    }

    internal void ResetStatistics()
    {
        _telemetry.Reset();
        RefreshStatistics(_clock.Elapsed.TotalMilliseconds);
        _statsTimer.Stop();
    }

    internal int CurrentInputCps(string input) => _telemetry.GetInputCount(input, _clock.Elapsed.TotalMilliseconds);

    public void AddMouse(double dx, double dy)
    {
        _pendingDx += dx;
        _pendingDy += dy;
    }

    private void OnViewLoaded(object sender, RoutedEventArgs e) => StartTimers();

    private void OnViewUnloaded(object sender, RoutedEventArgs e) => StopTimers();

    private void OnViewVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            StartTimers();
        else
            StopTimers();
    }

    private void StopTimers()
    {
        _statsTimer.Stop();
        _trailTimer.Stop();
        _mouseTimer.Stop();
        _rgb?.Stop();
    }

    private void StartTimers()
    {
        if (!IsShown)
            return;
        _rgb?.Start();
        StartStatsTimer();
        StartTrailTimer();
        if (_circles.Count > 0)
        {
            _lastMouseFrame = _clock.Elapsed.TotalMilliseconds;
            _mouseTimer.Start();
        }
    }

    private void StartStatsTimer()
    {
        if (!IsShown || (_cpsTexts.Count == 0 && _statTexts.Count == 0))
            return;
        if (!_statsTimer.IsEnabled)
            _statsTimer.Start();
    }

    private void StartTrailTimer()
    {
        if (!IsShown || _trailTimer.IsEnabled)
            return;
        if (_keys.Any(static key => key.PressTrail is { ActiveCount: > 0 }))
            _trailTimer.Start();
    }

    private void Reset()
    {
        StopTimers();
        _rgb?.Dispose();
        _rgb = null;
        IsRunning = false;
        _configured = null;
        foreach (KeystrokeKeyVisual key in _keys)
            key.PressTrail?.Clear();
        _keys.Clear();
        _cpsTexts.Clear();
        _statTexts.Clear();
        _circles.Clear();
        _held.Clear();
        _trackedInputs.Clear();
        _defaultStatInputs = [];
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
        Timeline.SetDesiredFrameRate(animation, ReleaseFadeFrameRate);
        animation.Freeze();
        return animation;
    }

    private void OnStatsTick(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        _telemetry.Advance(now);
        RefreshStatistics(now);
        if (!_telemetry.HasRecentActivity(now))
            _statsTimer.Stop();
    }

    private void OnTrailTick(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        bool any = false;
        foreach (KeystrokeKeyVisual key in _keys)
        {
            if (key.PressTrail?.Tick(now) == true)
                any = true;
        }
        if (!any)
            _trailTimer.Stop();
    }

    private void RefreshStatistics(double now)
    {
        foreach (KeystrokeStatVisual stat in _statTexts)
        {
            KeystrokeSnapshot snapshot = _telemetry.GetSnapshot(stat.Inputs ?? _defaultStatInputs, now);
            int value = stat.Metric switch
            {
                KeystrokeMetric.Kps => snapshot.Kps,
                KeystrokeMetric.MaxKps => snapshot.MaxKps,
                KeystrokeMetric.Total => snapshot.Total,
                KeystrokeMetric.Bpm => snapshot.Bpm,
                _ => 0,
            };
            string next = FormatValue(stat.Format, value);
            if (stat.Text.Text != next)
                stat.Text.Text = next;
        }
        foreach (var (input, text, format) in _cpsTexts)
        {
            string next = FormatValue(format, _telemetry.GetInputCount(input, now));
            if (text.Text != next)
                text.Text = next;
        }
    }

    private static string FormatValue(string format, int value)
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
        _statsTimer.Tick -= OnStatsTick;
        _trailTimer.Tick -= OnTrailTick;
        _mouseTimer.Tick -= OnMouseTick;
        Loaded -= OnViewLoaded;
        Unloaded -= OnViewUnloaded;
        IsVisibleChanged -= OnViewVisibleChanged;
        Reset();
        _telemetry.Reset();
        Content = null;
        GC.SuppressFinalize(this);
    }
}
