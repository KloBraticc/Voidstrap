using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Integrations.VoidRender;

namespace Voidstrap.UI.Elements.GameClient;

public partial class GameClientWindow
{
    private const double MinRenderScale = 0.4;
    private const double MaxRenderScale = 1.0;

    private VoidRenderScene? _scene;
    private WriteableBitmap? _sceneBitmap;
    private bool _renderingHooked;
    private double _renderScale = MaxRenderScale;
    private double _renderMsAverage;
    private int _framesSinceScaleChange;
    private TimeSpan _lastRenderingTime;
    private int _presentedFrames;
    private long _statsWindowStart = Stopwatch.GetTimestamp();
    private double _shownFps;
    private double _shownFrameMs;
    private bool _pointerCaptured;
    private DispatcherTimer? _statsTimer;
    private Storyboard? _fallbackStoryboard;
    private long _avatarUserId;
    private long _avatarLoadedUserId;
    private DispatcherTimer? _nowPlayingTimer;
    private bool _nowPlayingPolling;
    private string? _nowPlayingTitle;

    private async Task InitializeSceneAsync()
    {
        const string LOG_IDENT = "GameClientWindow::InitializeSceneAsync";
        _statsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _statsTimer.Tick += StatsTimer_Tick;
        StartFallbackAnimation();
        UpdateRenderingHook();
        if (OperatingSystem.IsMacOS())
        {
            App.Logger.WriteLine(LOG_IDENT, "The 3D scene is not available on macOS, using the animated background");
            return;
        }
        try
        {
            string? place = await GameClientMaps.ExtractAsync(GameClientMaps.Default, LifetimeToken);
            if (place == null || _closed)
                return;
            VoidRenderScene? scene = await Task.Run(() => VoidRenderScene.TryOpen(place), LifetimeToken);
            if (_closed)
            {
                scene?.Dispose();
                return;
            }
            if (scene == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "Using the animated background because the 3D scene is unavailable");
                return;
            }
            _scene = scene;
            scene.Start();
            StopFallbackAnimation();
            FallbackBackground.Visibility = Visibility.Collapsed;
            SceneImage.Visibility = Visibility.Visible;
            _framesSinceScaleChange = 0;
            UpdateRenderingHook();
            if (_avatarUserId > 0)
                _ = LoadAvatarIntoSceneAsync(_avatarUserId);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private void QueueAvatarLoad(long userId)
    {
        _avatarUserId = userId;
        if (_scene != null && userId > 0 && userId != _avatarLoadedUserId)
            _ = LoadAvatarIntoSceneAsync(userId);
    }

    private async Task LoadAvatarIntoSceneAsync(long userId)
    {
        const string LOG_IDENT = "GameClientWindow::LoadAvatarIntoSceneAsync";
        _avatarLoadedUserId = userId;
        try
        {
            VoidRenderAvatarFiles? files = await VoidRenderAvatar.FetchAsync(userId, LifetimeToken);
            VoidRenderScene? scene = _scene;
            if (files == null || scene == null || _closed || _avatarUserId != userId)
                return;
            bool loaded = await Task.Run(() => scene.LoadAvatar(files.ObjPath, files.TexturePath), LifetimeToken);
            if (!loaded)
                _avatarLoadedUserId = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _avatarLoadedUserId = 0;
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private bool ShouldRender =>
        !_closed
        && IsVisible
        && IsActive
        && WindowState != System.Windows.WindowState.Minimized
        && (_scene != null || !ReducedMotion);

    private void UpdateRenderingHook()
    {
        bool render = ShouldRender;
        if (render && !_renderingHooked)
        {
            _renderingHooked = true;
            _lastRenderingTime = TimeSpan.Zero;
            CompositionTarget.Rendering += OnCompositionRendering;
        }
        else if (!render && _renderingHooked)
        {
            _renderingHooked = false;
            CompositionTarget.Rendering -= OnCompositionRendering;
        }
        bool active = !_closed && IsVisible && IsActive && WindowState != System.Windows.WindowState.Minimized;
        if (_fallbackStoryboard != null)
        {
            if (render && _scene == null)
                _fallbackStoryboard.Resume(FallbackBackground);
            else
                _fallbackStoryboard.Pause(FallbackBackground);
        }
        if (_statsTimer != null)
        {
            if (active)
                _statsTimer.Start();
            else
                _statsTimer.Stop();
        }
        if (_nowPlayingTimer != null)
        {
            if (active)
                _nowPlayingTimer.Start();
            else
                _nowPlayingTimer.Stop();
        }
        UpdatePlayCardTimer(active);
        if (!render)
            UpdateStatsText();
    }

    private void StartFallbackAnimation()
    {
        if (_fallbackStoryboard != null)
            return;
        DoubleAnimation rotation = new(0.0, 360.0, TimeSpan.FromSeconds(48)) { RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(rotation, FallbackBackground);
        Storyboard.SetTargetProperty(rotation, new PropertyPath("(Shape.Fill).(Brush.RelativeTransform).(RotateTransform.Angle)"));
        _fallbackStoryboard = new Storyboard();
        _fallbackStoryboard.Children.Add(rotation);
        _fallbackStoryboard.Begin(FallbackBackground, true);
        if (!ShouldRender)
            _fallbackStoryboard.Pause(FallbackBackground);
    }

    private void StopFallbackAnimation()
    {
        if (_fallbackStoryboard == null)
            return;
        _fallbackStoryboard.Stop(FallbackBackground);
        _fallbackStoryboard = null;
    }

    private void ShowFallback()
    {
        const string LOG_IDENT = "GameClientWindow::ShowFallback";
        App.Logger.WriteLine(LOG_IDENT, "The 3D scene stopped, switching to the animated background");
        VoidRenderScene? scene = _scene;
        _scene = null;
        scene?.Dispose();
        SceneImage.Source = null;
        _sceneBitmap = null;
        SceneImage.Visibility = Visibility.Collapsed;
        FallbackBackground.Visibility = Visibility.Visible;
        StartFallbackAnimation();
        UpdateRenderingHook();
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        TimeSpan renderingTime = e is RenderingEventArgs args ? args.RenderingTime : TimeSpan.Zero;
        if (renderingTime == _lastRenderingTime)
            return;
        double delta = _lastRenderingTime == TimeSpan.Zero ? 0 : (renderingTime - _lastRenderingTime).TotalMilliseconds;
        _lastRenderingTime = renderingTime;
        VoidRenderScene? scene = _scene;
        if (scene == null)
        {
            _presentedFrames++;
            if (delta > 0)
                _renderMsAverage = _renderMsAverage <= 0 ? delta : _renderMsAverage * 0.9 + delta * 0.1;
            return;
        }
        if (scene.Failed)
        {
            ShowFallback();
            return;
        }
        if (scene.TryTakeFrame(out nint buffer, out int width, out int height) && width > 0 && height > 0)
        {
            if (_sceneBitmap == null || _sceneBitmap.PixelWidth != width || _sceneBitmap.PixelHeight != height)
            {
                _sceneBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                SceneImage.Source = _sceneBitmap;
            }
            _sceneBitmap.WritePixels(new Int32Rect(0, 0, width, height), buffer, width * height * 4, width * 4);
            _presentedFrames++;
            AdaptRenderScale(scene.LastRenderMilliseconds);
        }
        if (!scene.IsBusy)
        {
            (int width, int height) target = RenderTargetSize();
            scene.RequestFrame(target.width, target.height);
        }
    }

    private (int Width, int Height) RenderTargetSize()
    {
        double dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        int width = Math.Max(16, (int)Math.Round(SceneHost.ActualWidth * dpi * _renderScale));
        int height = Math.Max(16, (int)Math.Round(SceneHost.ActualHeight * dpi * _renderScale));
        return (width, height);
    }

    private void AdaptRenderScale(double renderMs)
    {
        _renderMsAverage = _renderMsAverage <= 0 ? renderMs : _renderMsAverage * 0.85 + renderMs * 0.15;
        if (++_framesSinceScaleChange < 30)
            return;
        double previous = _renderScale;
        if (_renderMsAverage > 18.0 && _renderScale > MinRenderScale)
            _renderScale = Math.Max(MinRenderScale, _renderScale - 0.1);
        else if (_renderMsAverage < 9.0 && _renderScale < MaxRenderScale)
            _renderScale = Math.Min(MaxRenderScale, _renderScale + 0.05);
        if (previous != _renderScale)
            _framesSinceScaleChange = 0;
        else
            _framesSinceScaleChange = 30;
    }

    private void StatsTimer_Tick(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = (now - _statsWindowStart) / (double)Stopwatch.Frequency;
        if (seconds <= 0)
            return;
        _shownFps = _presentedFrames / seconds;
        _shownFrameMs = _scene != null ? _scene.LastRenderMilliseconds : _renderMsAverage;
        _presentedFrames = 0;
        _statsWindowStart = now;
        UpdateStatsText();
    }

    private void UpdateStatsText()
    {
        if (!_renderingHooked)
        {
            _presentedFrames = 0;
            _statsWindowStart = Stopwatch.GetTimestamp();
        }
        FpsText.Text = _shownFps > 0 ? Math.Round(_shownFps).ToString("0", Locale.CurrentCulture) : "0";
        FrameTimeText.Text = string.Format(Locale.CurrentCulture, Strings.GameClient_FrameTime, _shownFrameMs.ToString("0.0", Locale.CurrentCulture));
    }

    private void SceneHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (TourLayer.Visibility == Visibility.Visible)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PositionTour));
    }

    private void SceneHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CloseFlyouts();
        if (_scene is not { } scene)
            return;
        Point point = e.GetPosition(SceneHost);
        if (scene.Pointer(0, (float)point.X, (float)point.Y, (int)SceneHost.ActualWidth, (int)SceneHost.ActualHeight) != 1)
            return;
        _pointerCaptured = true;
        SceneHost.CaptureMouse();
        SceneHost.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void SceneHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_scene is not { } scene)
            return;
        Point point = e.GetPosition(SceneHost);
        int grabbing = scene.Pointer(1, (float)point.X, (float)point.Y, (int)SceneHost.ActualWidth, (int)SceneHost.ActualHeight);
        if (_pointerCaptured && grabbing != 1)
            EndPointerGrab(false, point);
    }

    private void SceneHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerCaptured)
            return;
        EndPointerGrab(true, e.GetPosition(SceneHost));
        e.Handled = true;
    }

    private void SceneHost_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_pointerCaptured)
            EndPointerGrab(true, e.GetPosition(SceneHost));
    }

    private void EndPointerGrab(bool sendUp, Point point)
    {
        _pointerCaptured = false;
        SceneHost.Cursor = null;
        if (sendUp)
            _scene?.Pointer(2, (float)point.X, (float)point.Y, (int)SceneHost.ActualWidth, (int)SceneHost.ActualHeight);
        if (SceneHost.IsMouseCaptured)
            SceneHost.ReleaseMouseCapture();
    }

    private void DisposeScene()
    {
        if (_renderingHooked)
        {
            _renderingHooked = false;
            CompositionTarget.Rendering -= OnCompositionRendering;
        }
        if (_statsTimer != null)
        {
            _statsTimer.Stop();
            _statsTimer.Tick -= StatsTimer_Tick;
            _statsTimer = null;
        }
        StopFallbackAnimation();
        VoidRenderScene? scene = _scene;
        _scene = null;
        scene?.Dispose();
        SceneImage.Source = null;
        _sceneBitmap = null;
    }

    private bool NowPlayingSupported =>
        !OperatingSystem.IsMacOS() && (Voidstrap.Utility.Platform.IsWindows || App.Settings.Prop.SpotifyMiniPlayer);

    private void StartNowPlaying()
    {
        if (!NowPlayingSupported)
            return;
        _nowPlayingTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _nowPlayingTimer.Tick += NowPlayingTimer_Tick;
        if (IsActive)
            _nowPlayingTimer.Start();
    }

    private void StopNowPlaying()
    {
        if (_nowPlayingTimer == null)
            return;
        _nowPlayingTimer.Stop();
        _nowPlayingTimer.Tick -= NowPlayingTimer_Tick;
        _nowPlayingTimer = null;
    }

    private async void NowPlayingTimer_Tick(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "GameClientWindow::NowPlayingTimer_Tick";
        if (_nowPlayingPolling || _closed)
            return;
        _nowPlayingPolling = true;
        try
        {
            SpotifyDesktopTrack? track = await SpotifyDesktopSession.ReadAsync(_nowPlayingTitle);
            if (_closed)
                return;
            if (track == null || string.IsNullOrWhiteSpace(track.Title))
            {
                _nowPlayingTitle = null;
                NowPlayingCard.Visibility = Visibility.Collapsed;
                return;
            }
            if (!string.Equals(_nowPlayingTitle, track.Title, StringComparison.Ordinal) || NowPlayingImage.Source == null)
                NowPlayingImage.Source = track.Cover != null ? SpotifyCovers.Decode(track.Cover, 40) : null;
            _nowPlayingTitle = track.Title;
            NowPlayingTitle.Text = track.Title;
            NowPlayingArtist.Text = track.Artist;
            NowPlayingCard.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The now playing track could not be read: " + ex.Message);
            StopNowPlaying();
            NowPlayingCard.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _nowPlayingPolling = false;
        }
    }
}
