using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Voidstrap.UI.Elements.Controls;

public sealed class GameVideoView : ContentControl
{
    private const string LOG_IDENT = "GameVideoView";

    private const int AbortedResult = unchecked((int)0x80004004);

    private const string VirtualHost = "game-video.voidstrap.invalid";

    public static readonly DependencyProperty VideoPathProperty = DependencyProperty.Register(
        nameof(VideoPath),
        typeof(string),
        typeof(GameVideoView),
        new PropertyMetadata(null, OnVideoPathChanged)
    );

    private static readonly DependencyPropertyKey IsVideoLoadingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsVideoLoading),
        typeof(bool),
        typeof(GameVideoView),
        new PropertyMetadata(false, OnIsVideoLoadingChanged)
    );

    public static readonly DependencyProperty IsVideoLoadingProperty = IsVideoLoadingPropertyKey.DependencyProperty;

    public event EventHandler? VideoLoadingChanged;

    private static void OnIsVideoLoadingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        GameVideoView view = (GameVideoView)d;
        view.VideoLoadingChanged?.Invoke(view, EventArgs.Empty);
    }

    private WebView2CompositionControl? _view;

    private WebView2CompositionControl? _pendingView;

    private bool _starting;

    private DispatcherTimer? _frameTimer;

    private DispatcherTimer? _loadingWatchdog;

    private HomepageBackgroundMedia? _media;

    private WriteableBitmap? _bitmap;

    private Image? _image;

    private long _frameVersion;

    private DateTime _portableStarted;

    private static readonly TimeSpan FirstFrameLimit = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan BackgroundReleaseDelay = TimeSpan.FromSeconds(30);

    private DispatcherTimer? _backgroundTimer;

    private bool _inBackground;

    private string? _playingPath;

    private long _videoStartTicks;

    private long _requestedTicks;

    public GameVideoView()
    {
        Loaded += Control_Loaded;
        Unloaded += Control_Unloaded;
        IsVisibleChanged += Control_IsVisibleChanged;
    }

    public string? VideoPath
    {
        get => (string?)GetValue(VideoPathProperty);
        set => SetValue(VideoPathProperty, value);
    }

    public bool IsVideoLoading => (bool)GetValue(IsVideoLoadingProperty);

    private void SetVideoLoading(bool value)
    {
        SetValue(IsVideoLoadingPropertyKey, value);
        if (value)
            StartLoadingWatchdog();
        else
            StopLoadingWatchdog();
    }

    private void StartLoadingWatchdog()
    {
        _loadingWatchdog ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstFrameLimit };
        _loadingWatchdog.Stop();
        _loadingWatchdog.Tick -= LoadingWatchdog_Tick;
        _loadingWatchdog.Tick += LoadingWatchdog_Tick;
        _loadingWatchdog.Start();
    }

    private void LoadingWatchdog_Tick(object? sender, EventArgs e)
    {
        SetVideoLoading(false);
    }

    private void StopLoadingWatchdog()
    {
        if (_loadingWatchdog == null)
            return;
        _loadingWatchdog.Stop();
        _loadingWatchdog.Tick -= LoadingWatchdog_Tick;
    }

    private static void OnVideoPathChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        GameVideoView view = (GameVideoView)sender;
        view._requestedTicks = Environment.TickCount64;
        view.Refresh();
    }

    private Window? _hostWindow;

    private void Control_Loaded(object sender, RoutedEventArgs e)
    {
        _requestedTicks = Environment.TickCount64;
        AttachHostWindow(Window.GetWindow(this));
        Refresh();
    }

    private void Control_Unloaded(object sender, RoutedEventArgs e)
    {
        AttachHostWindow(null);
        Teardown();
    }

    private void AttachHostWindow(Window? window)
    {
        if (ReferenceEquals(_hostWindow, window))
            return;
        if (_hostWindow != null)
        {
            _hostWindow.StateChanged -= HostWindow_StateChanged;
            _hostWindow.Activated -= HostWindow_Activated;
            _hostWindow.Deactivated -= HostWindow_Deactivated;
        }
        LeaveBackground();
        _hostWindow = window;
        if (_hostWindow != null)
        {
            _hostWindow.StateChanged += HostWindow_StateChanged;
            _hostWindow.Activated += HostWindow_Activated;
            _hostWindow.Deactivated += HostWindow_Deactivated;
        }
    }

    private void HostWindow_StateChanged(object? sender, EventArgs e) => Restart();

    private void HostWindow_Activated(object? sender, EventArgs e)
    {
        if (!_inBackground)
            return;
        LeaveBackground();
        SetPlaying(true);
        Restart();
    }

    private void HostWindow_Deactivated(object? sender, EventArgs e)
    {
        _inBackground = true;
        SetPlaying(false);
        _backgroundTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = BackgroundReleaseDelay };
        _backgroundTimer.Stop();
        _backgroundTimer.Tick -= BackgroundTimer_Tick;
        _backgroundTimer.Tick += BackgroundTimer_Tick;
        _backgroundTimer.Start();
    }

    private void BackgroundTimer_Tick(object? sender, EventArgs e)
    {
        StopBackgroundTimer();
        Teardown();
    }

    private void LeaveBackground()
    {
        _inBackground = false;
        StopBackgroundTimer();
    }

    private void StopBackgroundTimer()
    {
        if (_backgroundTimer == null)
            return;
        _backgroundTimer.Stop();
        _backgroundTimer.Tick -= BackgroundTimer_Tick;
    }

    private void SetPlaying(bool playing)
    {
        if (_view?.CoreWebView2 is { } core)
        {
            _ = SetPlayingAsync(core, playing);
        }
        else if (!playing && _media != null)
        {
            StopDecoder();
            SetVideoLoading(false);
        }
    }

    private static async Task SetPlayingAsync(CoreWebView2 core, bool playing)
    {
        try
        {
            await core.ExecuteScriptAsync(playing ? "document.querySelector('video')?.play()" : "document.querySelector('video')?.pause()");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The game video could not be " + (playing ? "resumed: " : "paused: ") + ex.Message);
        }
    }

    private void Control_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Restart();

    private void Restart()
    {
        if (_view == null)
            _requestedTicks = Environment.TickCount64;
        Refresh();
    }

    private void Refresh()
    {
        if (!IsLoaded)
            return;
        if (!IsVisible || string.IsNullOrEmpty(VideoPath) || _hostWindow?.WindowState == System.Windows.WindowState.Minimized)
            Teardown();
        else if (_inBackground)
        {
            if (_playingPath != VideoPath)
                Teardown();
        }
        else if (Voidstrap.Utility.Platform.UsesPortableUi || _webViewUnavailable || GpuInventory.IsVirtualMachine)
            StartPortable(VideoPath);
        else
            _ = StartAsync(VideoPath);
    }

    private static readonly object EnvironmentLock = new();

    private static Task<CoreWebView2Environment>? _environmentTask;

    internal static void Prewarm()
    {
        if (_webViewUnavailable || Voidstrap.Utility.Platform.UsesPortableUi)
            return;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;
        _ = Task.Run(() =>
        {
            if (!GpuInventory.IsVirtualMachine)
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = ObserveEnvironmentAsync()));
        });
    }

    private static readonly Lazy<Task> GraphicsDriver = new(() => Task.Run(LoadGraphicsDriver));

    private static void LoadGraphicsDriver()
    {
        if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, [], out ID3D11Device? device).Success)
            device?.Dispose();
    }

    private static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        lock (EnvironmentLock)
            return _environmentTask ??= CreateEnvironmentAsync();
    }

    private static async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        string folder = Path.Combine(Paths.Cache, "GameVideoWebView");
        Directory.CreateDirectory(folder);
        return await CoreWebView2Environment
            .CreateAsync(null, folder, new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"))
            .ConfigureAwait(false);
    }

    private static async Task ObserveEnvironmentAsync()
    {
        const string LOG_IDENT = "GameVideoView::Prewarm";
        try
        {
            long started = Environment.TickCount64;
            await GetEnvironmentAsync();
            App.Logger.WriteLine(
                LOG_IDENT,
                "The game video engine is ready after " + (Environment.TickCount64 - started) + " ms"
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The game video engine is not available: " + ex.Message);
        }
    }

    private static bool _webViewUnavailable;

    private void StartPortable(string path)
    {
        if (_media != null && _playingPath == path)
            return;
        if (_bitmap == null || _playingPath != path)
        {
            Teardown();
            SetVideoLoading(true);
            _playingPath = path;
            _image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            Content = _image;
        }
        _frameVersion = 0;
        _portableStarted = DateTime.UtcNow;
        _media = new HomepageBackgroundMedia(path, 30d, 960, 540);
        _frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000d / 30d) };
        _frameTimer.Tick += FrameTimer_Tick;
        _frameTimer.Start();
    }

    private void FrameTimer_Tick(object? sender, EventArgs e)
    {
        if (_media == null || _image == null)
            return;
        try
        {
            _media.TryReadFrame(_frameVersion, DrawFrame);
            if (_frameVersion == 0 && DateTime.UtcNow - _portableStarted > FirstFrameLimit)
            {
                App.Logger.WriteLine(LOG_IDENT, "The game video produced no frames, showing the screenshot instead");
                Teardown();
                return;
            }
            if (_media.Failure != null)
            {
                App.Logger.WriteLine(LOG_IDENT, "The game video could not be decoded: " + _media.Failure);
                Teardown();
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Teardown();
        }
    }

    private void DrawFrame(byte[] pixels, int width, int height, long version)
    {
        if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96d, 96d, PixelFormats.Bgra32, null);
            _image!.Source = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, checked(width * 4), 0);
        _frameVersion = version;
        if (IsVideoLoading)
            SetVideoLoading(false);
    }

    private async Task StartAsync(string path)
    {
        if (_starting || (_view != null && _playingPath == path))
            return;
        _starting = true;
        Teardown();
        SetVideoLoading(true);
        _videoStartTicks = Environment.TickCount64;
        WebView2CompositionControl? view = null;
        try
        {
            CoreWebView2Environment environment = await GetEnvironmentAsync();
            await GraphicsDriver.Value;
            view = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent };
            Content = view;
            _pendingView = view;
            try
            {
                await view.EnsureCoreWebView2Async(environment);
            }
            finally
            {
                _pendingView = null;
            }
            if (!ReferenceEquals(Content, view))
            {
                view.Dispose();
                return;
            }
            if (!IsVisible || VideoPath != path)
            {
                Teardown();
                return;
            }
            CoreWebView2 core = view.CoreWebView2!;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += VideoWebMessageReceived;
            core.SetVirtualHostNameToFolderMapping(VirtualHost, Path.GetDirectoryName(path)!, CoreWebView2HostResourceAccessKind.DenyCors);
            string page = Path.GetFileNameWithoutExtension(path) + ".html";
            string source = Uri.EscapeDataString(Path.GetFileName(path));
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetDirectoryName(path)!, page),
                "<!doctype html><html><body style=\"margin:0;background:transparent;overflow:hidden\">"
                    + $"<video src=\"{source}\" autoplay muted loop playsinline preload=\"auto\" style=\"width:100vw;height:100vh;object-fit:cover;pointer-events:none;visibility:hidden\" onloadeddata=\"this.style.visibility='visible';chrome.webview.postMessage('video-ready')\" onerror=\"chrome.webview.postMessage('video-error')\"></video>"
                    + "</body></html>"
            );
            if (!ReferenceEquals(Content, view) || !IsVisible || VideoPath != path)
            {
                if (!ReferenceEquals(Content, view))
                    view.Dispose();
                else
                    Teardown();
                return;
            }
            core.Navigate($"https://{VirtualHost}/{page}");
            _view = view;
            _playingPath = path;
        }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == AbortedResult)
        {
            view?.Dispose();
            SetVideoLoading(false);
        }
        catch (ObjectDisposedException)
        {
            view?.Dispose();
            SetVideoLoading(false);
        }
        catch (Exception) when (view != null && !ReferenceEquals(Content, view))
        {
            view.Dispose();
            SetVideoLoading(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            App.Logger.WriteLine(LOG_IDENT, "WebView2 video playback failed, using the decoded frame player instead");
            _webViewUnavailable = true;
            Content = null;
            view?.Dispose();
            SetVideoLoading(false);
            if (IsLoaded && IsVisible && VideoPath == path && _hostWindow?.WindowState != System.Windows.WindowState.Minimized)
                StartPortable(path);
        }
        finally
        {
            _starting = false;
        }
        if (VideoPath != path || (_view != null && !IsVisible))
            Refresh();
    }

    private void VideoWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!ReferenceEquals(_view?.CoreWebView2, sender) || VideoPath is not { } path || !IsLoaded || !IsVisible)
            return;

        string? message = e.TryGetWebMessageAsString();
        if (message == "video-ready")
        {
            long started = _videoStartTicks;
            long requested = _requestedTicks;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (ReferenceEquals(_view?.CoreWebView2, sender) && VideoPath == path)
                {
                    SetVideoLoading(false);
                    if (_inBackground)
                        SetPlaying(false);
                    long now = Environment.TickCount64;
                    App.Logger.WriteLine(
                        LOG_IDENT,
                        "The game video appeared " + (now - requested) + " ms after it was asked for, playback setup took " + (now - started) + " ms"
                    );
                }
            }));
            return;
        }
        if (message != "video-error")
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ReferenceEquals(_view?.CoreWebView2, sender) && VideoPath == path && IsLoaded && IsVisible)
                StartPortable(path);
        }));
    }

    private void StopDecoder()
    {
        if (_frameTimer != null)
        {
            _frameTimer.Stop();
            _frameTimer.Tick -= FrameTimer_Tick;
            _frameTimer = null;
        }
        _media?.Dispose();
        _media = null;
    }

    private void Teardown()
    {
        SetVideoLoading(false);
        StopDecoder();
        _playingPath = null;
        _bitmap = null;
        _image = null;
        WebView2CompositionControl? view = _view ?? Content as WebView2CompositionControl;
        _view = null;
        Content = null;
        if (!ReferenceEquals(view, _pendingView))
        {
            if (view?.CoreWebView2 is { } core)
                core.WebMessageReceived -= VideoWebMessageReceived;
            view?.Dispose();
        }
    }
}
