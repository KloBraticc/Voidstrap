using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.Integrations.Overlays;

internal sealed class MacHomepageBackgroundOverlay : IDisposable
{
    private const string LOG_IDENT = "MacHomepageBackground";
    private const int FrameMilliseconds = 16;
    private const int IdleCaptureMilliseconds = 100;
    private const int InactiveMilliseconds = 500;
    private const int SettleMilliseconds = 500;

    private readonly Window _window;
    private readonly Image _image;
    private readonly RobloxOverlayAnchor _anchor;
    private readonly DispatcherTimer _timer;
    private readonly HomepageComposer _composer = new();
    private WriteableBitmap? _bitmap;
    private byte[] _raw = [];
    private byte[] _capture = [];
    private bool _hasFrame;
    private long _nextCapture;
    private long _changedAt;
    private int _width;
    private int _height;
    private int _busy;
    private bool _visible;
    private bool _captureFailed;
    private volatile bool _disposed;

    public MacHomepageBackgroundOverlay()
    {
        _image = new Image { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
        _window = new Window
        {
            Title = "Voidstrap Homepage Background",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Width = 1,
            Height = 1,
            Content = _image,
        };
        LinuxOverlaySurface.ReleaseMainWindowClaim(_window);
        _anchor = new RobloxOverlayAnchor(_window, hideWhenUnfocused: true, placement: RobloxOverlayPlacement.Fill);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(InactiveMilliseconds) };
        _timer.Tick += OnTick;
        _window.Show();
        _timer.Start();
        App.Logger.WriteLine(LOG_IDENT, "Homepage background overlay started");
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || Interlocked.Exchange(ref _busy, 1) != 0)
            return;
        RobloxWindowRect rect = RobloxWindowTracker.Current;
        bool active = OverlayHub.HomepageBackgroundActive && rect.Valid && rect.Foreground && rect.Hwnd != IntPtr.Zero;
        int interval = active ? FrameMilliseconds : InactiveMilliseconds;
        if (_timer.Interval.TotalMilliseconds != interval)
            _timer.Interval = TimeSpan.FromMilliseconds(interval);
        if (active)
        {
            int titleBar = RobloxWindowTracker.MacTitleBarOffset;
            _ = Task.Run(() => RenderFrame(rect.Hwnd.ToInt32(), rect.Width, rect.Height, titleBar));
            return;
        }
        SetVisible(false);
        _image.Source = null;
        _bitmap = null;
        ReleaseBuffers();
        Interlocked.Exchange(ref _busy, 0);
    }

    private bool Capture(int windowNumber, int contentWidth, int contentHeight, int titleBar)
    {
        int width;
        int height;
        bool captured = MacOSScreenCapture.IsAvailable
            ? MacOSScreenCapture.TryCapture(windowNumber, contentWidth, contentHeight + titleBar, ref _capture, out width, out height)
            : MacOSWindowCapture.TryCapture(windowNumber, true, ref _capture, out width, out height);
        if (!captured)
            return false;
        int skip = titleBar <= 0 ? 0 : height - (int)Math.Round(height * (double)contentHeight / (contentHeight + titleBar));
        _width = width;
        _height = height - skip;
        if (_width <= 0 || _height <= 0)
            return false;
        if (skip > 0)
            Buffer.BlockCopy(_capture, skip * width * 4, _capture, 0, _width * _height * 4);
        return true;
    }

    private void RenderFrame(int windowNumber, int contentWidth, int contentHeight, int titleBar)
    {
        bool posted = false;
        try
        {
            long now = Environment.TickCount64;
            bool changed = false;
            if (now >= _nextCapture)
            {
                bool captured = Capture(windowNumber, contentWidth, contentHeight, titleBar);
                if (captured == _captureFailed)
                {
                    _captureFailed = !captured;
                    App.Logger.Write(
                        captured ? LogSeverity.Info : LogSeverity.Warning,
                        LOG_IDENT,
                        captured
                            ? $"Capturing the Roblox window at {_width}x{_height}"
                            : "The Roblox window could not be captured, check Screen Recording permission for Voidstrap"
                    );
                }
                int size = _width * _height * 4;
                changed = captured && !(_hasFrame && _raw.Length >= size && _capture.AsSpan(0, size).SequenceEqual(_raw.AsSpan(0, size)));
                _hasFrame = captured;
                if (changed)
                {
                    (_raw, _capture) = (_capture, _raw);
                    _changedAt = now;
                }
                _nextCapture = now + (now - _changedAt < SettleMilliseconds ? 0 : IdleCaptureMilliseconds);
            }
            bool drawn = _hasFrame && _composer.Render(_raw, _width, _height, changed);
            bool visible = _hasFrame && _composer.IsVisible;
            if (!drawn && visible == _visible)
                return;
            posted = Post(() =>
            {
                try
                {
                    if (visible && drawn)
                        Present(_composer.Frame, _width, _height);
                    else if (!visible)
                        SetVisible(false);
                }
                finally
                {
                    FinishFrame();
                }
            });
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A homepage frame failed: " + ex.Message);
        }
        finally
        {
            if (!posted)
                FinishFrame();
        }
    }

    private void Present(byte[] frame, int width, int height)
    {
        if (_disposed || !OverlayHub.HomepageBackgroundActive || !RobloxWindowTracker.Current.Foreground)
            return;
        if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _image.Source = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), frame, width * 4, 0);
        SetVisible(true);
        LinuxOverlaySurface.WakePresentation(_window);
    }

    private void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible)
            return;
        _visible = visible;
        _image.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
    }

    private bool Post(Action action)
    {
        if (_disposed || _window.Dispatcher.HasShutdownStarted)
            return false;
        return _window.Dispatcher.BeginInvoke(DispatcherPriority.Render, action).Status != DispatcherOperationStatus.Aborted;
    }

    private void FinishFrame()
    {
        Interlocked.Exchange(ref _busy, 0);
        if (_disposed && Interlocked.Exchange(ref _busy, 1) == 0)
            ReleaseBuffers();
    }

    private void ReleaseBuffers()
    {
        _composer.Release();
        MacOSScreenCapture.ReleaseWindow();
        _raw = [];
        _capture = [];
        _hasFrame = false;
        _nextCapture = 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _image.Source = null;
        _bitmap = null;
        _window.Content = null;
        if (Interlocked.Exchange(ref _busy, 1) == 0)
            ReleaseBuffers();
        _anchor.Dispose();
        try
        {
            _window.Close();
        }
        catch (InvalidOperationException)
        {
        }
        App.Logger.WriteLine(LOG_IDENT, "Homepage background overlay stopped");
        GC.SuppressFinalize(this);
    }
}
