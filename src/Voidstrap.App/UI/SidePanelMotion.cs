using System.Windows;
using System.Windows.Media;

namespace Voidstrap.UI;

internal sealed class SidePanelMotion
{
    private const double OpenSpeed = 23;

    private const double CloseSpeed = 25;

    private const double CloseTarget = 1.12;

    private const double SettledDistance = 0.5;

    private const double UsualFrameMs = 10;

    private const double LateFrameShare = 1.5;

    private const double MaxSlowdownMs = 900;

    private const double SlowRendererDimSteps = 4;

    private readonly FrameworkElement _overlay;

    private readonly UIElement _scrim;

    private readonly FrameworkElement _panel;

    private readonly TranslateTransform _slide;

    private readonly Action? _opened;

    private readonly Action? _closed;

    private TaskCompletionSource<bool>? _settled;

    private TimeSpan? _lastFrame;

    private double _scale = 1;

    private double _width;

    private double _offset;

    private double _velocity;

    private double _elapsed;

    private double _usualFrame;

    private bool _running;

    private bool _slowRenderer;

    public SidePanelMotion(FrameworkElement overlay, UIElement scrim, FrameworkElement panel, TranslateTransform slide, Action? opened, Action? closed)
    {
        _overlay = overlay;
        _scrim = scrim;
        _panel = panel;
        _slide = slide;
        _opened = opened;
        _closed = closed;
    }

    public bool IsOpen { get; private set; }

    public Task<bool> Open()
    {
        if (IsOpen)
            return _settled?.Task ?? Task.FromResult(true);
        IsOpen = true;
        bool resumed = _running;
        _overlay.BeginAnimation(UIElement.OpacityProperty, null);
        _overlay.Opacity = 1;
        _overlay.Visibility = Visibility.Visible;
        _overlay.IsHitTestVisible = true;
        if (!resumed)
        {
            _width = Math.Max(_panel.ActualWidth, _panel.Width);
            _scale = VisualTreeHelper.GetDpi(_panel).DpiScaleX;
            _velocity = 0;
            Place(_width - 1);
        }
        return Start();
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _overlay.IsHitTestVisible = false;
        _ = Start();
    }

    public void Rest()
    {
        Stop();
        IsOpen = false;
        _velocity = 0;
        Place(0);
    }

    public void Stop()
    {
        Detach();
        _panel.CacheMode = null;
        Settle(false);
    }

    private Task<bool> Start()
    {
        Settle(false);
        _settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> settled = _settled.Task;
        _elapsed = 0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            Finish();
            return settled;
        }
        if (!_running)
        {
            _slowRenderer = LinuxUiPerformance.ReducedMotion || RenderCapability.Tier >> 16 == 0;
            if (Voidstrap.Utility.Platform.IsWindows && !_slowRenderer)
                _panel.CacheMode = new BitmapCache { SnapsToDevicePixels = true, EnableClearType = true };
            _lastFrame = null;
            _usualFrame = UsualFrameMs;
            _running = true;
            CompositionTarget.Rendering += OnFrame;
        }
        return settled;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        TimeSpan frame = e is RenderingEventArgs rendering ? rendering.RenderingTime : Stopwatch.GetElapsedTime(0);
        if (frame == _lastFrame)
            return;
        double passed = _lastFrame is { } last ? Math.Max(0, (frame - last).TotalMilliseconds) : 0;
        _lastFrame = frame;
        if (passed == 0)
            return;
        _elapsed += passed;
        double step = (_elapsed < MaxSlowdownMs ? Math.Min(passed, _usualFrame * LateFrameShare) : passed) / 1000;
        _usualFrame += (passed - _usualFrame) / 4;
        double speed = IsOpen ? OpenSpeed : CloseSpeed;
        double target = IsOpen ? 0 : _width * CloseTarget;
        double distance = _offset - target;
        double pull = _velocity + speed * distance;
        double decay = Math.Exp(-speed * step);
        _velocity = (_velocity - speed * pull * step) * decay;
        double next = target + (distance + pull * step) * decay;
        if (IsOpen ? next <= SettledDistance : next >= _width)
            Finish();
        else
            Place(Math.Clamp(next, 0, _width));
    }

    private void Place(double offset)
    {
        _offset = offset;
        _slide.X = Math.Round(offset * _scale) / _scale;
        double dim = _width > 0 ? 1 - offset / _width : 1;
        _scrim.Opacity = _slowRenderer ? Math.Round(dim * SlowRendererDimSteps) / SlowRendererDimSteps : dim;
    }

    private void Finish()
    {
        Detach();
        _velocity = 0;
        Place(IsOpen ? 0 : _width);
        if (!IsOpen)
            _overlay.Visibility = Visibility.Hidden;
        _panel.CacheMode = null;
        Settle(IsOpen);
        (IsOpen ? _opened : _closed)?.Invoke();
    }

    private void Detach()
    {
        if (!_running)
            return;
        CompositionTarget.Rendering -= OnFrame;
        _running = false;
    }

    private void Settle(bool opened)
    {
        TaskCompletionSource<bool>? settled = _settled;
        _settled = null;
        settled?.TrySetResult(opened);
    }
}
