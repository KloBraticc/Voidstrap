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

    private const int RestartsPerMinute = 3;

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

    private CoreWebView2? _core;

    private readonly RestartLimit _restarts = new(RestartsPerMinute);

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

    private static readonly TimeSpan ReleaseDelay = TimeSpan.FromSeconds(30);

    private DispatcherTimer? _releaseTimer;

    private bool _inBackground;

    private string? _playingPath;

    private string? _playingUrl;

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
        StartReleaseTimer();
    }

    private void StartReleaseTimer()
    {
        _releaseTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = ReleaseDelay };
        _releaseTimer.Stop();
        _releaseTimer.Tick -= ReleaseTimer_Tick;
        _releaseTimer.Tick += ReleaseTimer_Tick;
        _releaseTimer.Start();
    }

    private void ReleaseTimer_Tick(object? sender, EventArgs e)
    {
        StopReleaseTimer();
        Teardown();
    }

    private void LeaveBackground()
    {
        _inBackground = false;
        StopReleaseTimer();
    }

    private void StopReleaseTimer()
    {
        if (_releaseTimer == null)
            return;
        _releaseTimer.Stop();
        _releaseTimer.Tick -= ReleaseTimer_Tick;
    }

    private void SetPlaying(bool playing)
    {
        if (_core is { } core)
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
            App.Logger.WriteWarning(LOG_IDENT, "The game video could not be " + (playing ? "resumed: " : "paused: ") + ex.Message);
        }
    }

    private void Control_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Restart();

    private void Restart()
    {
        if (_view == null)
            _requestedTicks = Environment.TickCount64;
        Refresh();
    }

    private bool IsMinimized => _hostWindow?.WindowState == System.Windows.WindowState.Minimized;

    private void Refresh()
    {
        if (!IsLoaded)
            return;
        if (IsMinimized)
            Teardown();
        else if (!IsVisible || string.IsNullOrEmpty(VideoPath))
            Park();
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
        {
            if (_environmentTask == null || _environmentTask.IsFaulted)
                _environmentTask = CreateEnvironmentAsync();
            return _environmentTask;
        }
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
        const string LOG_IDENT = "GameVideoView::ObserveEnvironmentAsync";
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
            App.Logger.WriteWarning(LOG_IDENT, "The game video engine is not available: " + ex.Message);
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
        _media = new HomepageBackgroundMedia(path, 960, 540);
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
                App.Logger.WriteWarning(LOG_IDENT, "The game video produced no frames, showing the screenshot instead");
                Teardown();
                return;
            }
            if (_media.Failure != null)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The game video could not be decoded: " + _media.Failure);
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
        bool retry = false;
        try
        {
            retry = !await TryStartAsync(path);
        }
        finally
        {
            _starting = false;
        }
        if (!IsLoaded)
            Teardown();
        else if (retry || VideoPath != path || (_view != null && (!IsVisible || IsMinimized)))
            Refresh();
    }

    private async Task<bool> TryStartAsync(string path)
    {
        bool reused = _view != null;
        StopReleaseTimer();
        if (!reused)
            Teardown();
        SetVideoLoading(true);
        _videoStartTicks = Environment.TickCount64;
        WebView2CompositionControl? view = _view;
        try
        {
            if (view == null)
            {
                CoreWebView2Environment environment = await GetEnvironmentAsync();
                await GraphicsDriver.Value;
                if (!IsLoaded)
                    return true;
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
                    DisposeView(view);
                    return true;
                }
                CoreWebView2 created = view.CoreWebView2!;
                created.Settings.AreDefaultContextMenusEnabled = false;
                created.Settings.AreDevToolsEnabled = false;
                created.Settings.IsStatusBarEnabled = false;
                created.Settings.IsReputationCheckingRequired = false;
                created.WebMessageReceived += VideoWebMessageReceived;
                created.ProcessFailed += Core_ProcessFailed;
                _view = view;
                _core = created;
            }
            await NavigateAsync(view, path);
        }
        catch (Exception ex) when (reused)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The game video player is started again: " + ex.Message);
            if (ReferenceEquals(_view, view))
                Teardown();
            return false;
        }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == AbortedResult)
        {
            DisposeFailed(view);
        }
        catch (ObjectDisposedException)
        {
            DisposeFailed(view);
        }
        catch (Exception) when (view != null && !ReferenceEquals(Content, view))
        {
            DisposeFailed(view);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            App.Logger.WriteWarning(LOG_IDENT, "WebView2 video playback failed, using the decoded frame player instead");
            _webViewUnavailable = true;
            DisposeFailed(view);
            if (IsLoaded && IsVisible && VideoPath == path && !IsMinimized)
                StartPortable(path);
        }
        return true;
    }

    private async Task NavigateAsync(WebView2CompositionControl view, string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        string page = Path.GetFileNameWithoutExtension(path) + ".html";
        string source = Uri.EscapeDataString(Path.GetFileName(path));
        await File.WriteAllTextAsync(
            Path.Combine(folder, page),
            "<!doctype html><html><body style=\"margin:0;background:transparent;overflow:hidden\">"
                + $"<video src=\"{source}\" autoplay muted loop playsinline preload=\"auto\" style=\"width:100vw;height:100vh;object-fit:cover;pointer-events:none;visibility:hidden\" onloadeddata=\"this.style.visibility='visible';chrome.webview.postMessage('video-ready')\" onerror=\"chrome.webview.postMessage('video-error')\"></video>"
                + "</body></html>"
        );
        if (!ReferenceEquals(_view, view) || _core is not { } core || !IsVisible || VideoPath != path)
            return;
        core.SetVirtualHostNameToFolderMapping(VirtualHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
        Opacity = 0;
        _playingUrl = $"https://{VirtualHost}/{Uri.EscapeDataString(page)}";
        core.Navigate(_playingUrl);
        _playingPath = path;
    }

    private void Core_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        const string LOG_IDENT = "GameVideoView::Core_ProcessFailed";
        App.Logger.WriteWarning(LOG_IDENT, $"A game video process failed: {e.ProcessFailedKind}, {e.Reason}, exit code {e.ExitCode}");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            Dispatcher.BeginInvoke(new Action(StartAgain));
    }

    private void StartAgain()
    {
        if (_view == null)
            return;
        if (!_restarts.TryUse())
            _webViewUnavailable = true;
        Teardown();
        Restart();
    }

    private void ReleaseView()
    {
        CoreWebView2? core = _core;
        _core = null;
        _view = null;
        if (core == null)
            return;
        try
        {
            core.WebMessageReceived -= VideoWebMessageReceived;
            core.ProcessFailed -= Core_ProcessFailed;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The game video player was already gone: " + ex.Message);
        }
    }

    private static void DisposeView(WebView2CompositionControl? view)
    {
        try
        {
            view?.Dispose();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The game video player did not close cleanly: " + ex.Message);
        }
    }

    private void DisposeFailed(WebView2CompositionControl? view)
    {
        if (ReferenceEquals(_view, view))
            ReleaseView();
        if (view != null && ReferenceEquals(Content, view))
            Content = null;
        DisposeView(view);
        SetVideoLoading(false);
    }

    private void Park()
    {
        if (_view == null)
        {
            if (_pendingView == null)
                Teardown();
            else
                SetVideoLoading(false);
            return;
        }
        SetVideoLoading(false);
        if (_playingPath != null)
        {
            _playingPath = null;
            _playingUrl = null;
            Opacity = 0;
            try
            {
                _core?.Navigate("about:blank");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The game video player could not be kept ready: " + ex.Message);
                Teardown();
                return;
            }
        }
        StartReleaseTimer();
    }

    private void VideoWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!ReferenceEquals(_core, sender) || VideoPath is not { } path || !IsLoaded || !IsVisible)
            return;
        if (_playingPath != path || !string.Equals(e.Source, _playingUrl, StringComparison.OrdinalIgnoreCase))
            return;

        string? message = e.TryGetWebMessageAsString();
        if (message == "video-ready")
        {
            Opacity = 1;
            long started = _videoStartTicks;
            long requested = _requestedTicks;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (ReferenceEquals(_core, sender) && VideoPath == path)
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
            if (ReferenceEquals(_core, sender) && VideoPath == path && IsLoaded && IsVisible)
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
        _playingUrl = null;
        Opacity = 1;
        _bitmap = null;
        _image = null;
        if (_pendingView != null && ReferenceEquals(Content, _pendingView))
            return;
        WebView2CompositionControl? view = _view;
        ReleaseView();
        Content = null;
        DisposeView(view);
    }
}
