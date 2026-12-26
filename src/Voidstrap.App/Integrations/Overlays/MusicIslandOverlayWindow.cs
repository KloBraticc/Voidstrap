using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Models.Persistable;
using Voidstrap.UI.Elements.Overlay;

namespace Voidstrap.Integrations.Overlays;

internal sealed partial class MusicIslandOverlayWindow : Window
{
    private const string ResourceKey = "MusicIslandOverlayWindow";
    private const double EdgeMargin = 14;
    private const double DragThreshold = 3;
    private const double EnvelopeHeight = 520;
    private const double CompactShellHeight = 44;

    private static MusicIslandOverlayWindow? _active;
    private static bool _screenDragHidden;
    private static bool _hiddenForNow;

    private readonly bool _interactive;
    private readonly MusicIslandView _view;
    private readonly RobloxOverlayAnchor _anchor;
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _feedbackTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _collapseTimer = new(DispatcherPriority.Background);
    private HwndSource? _source;

    private MusicPlaybackSnapshot? _track;
    private MusicFeedback? _feedback;
    private bool _disposed;
    private bool _shown;
    private bool _expanded;
    private bool _hovered;
    private bool _pressOnPill;
    private bool _dragging;
    private bool _dragCandidate;
    private bool _suppressDrag;
    private Point _pressScreen;
    private int _pressWindowLeft;
    private int _pressWindowTop;
    private bool _polling;
    private bool _refreshingForReturn;
    private bool _initialRefreshPending = true;
    private bool _musicPanelOpen;
    private bool _pollFailureLogged;
    private double _targetHeight = double.NaN;
    private int _queueRequestVersion;

    private static MusicIslandSettings Settings => App.Settings.Prop.MusicIsland;

    private static bool WantsInteractive => App.Settings.Prop.MusicIslandInteractive && Voidstrap.Utility.Platform.IsWindows;

    public static void SetScreenDragHidden(bool hidden)
    {
        _screenDragHidden = hidden;
        if (_active is { _disposed: false } active)
        {
            active.ApplyWindowStyle();
            active.UpdateVisibility();
        }
    }

    public static void Reconcile()
    {
        _hiddenForNow = false;
        EnsureIslandWindow();
    }

    public static void ApplyVisualSettings()
    {
        EnsureIslandWindow();
    }

    private static void EnsureIslandWindow()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            CloseAll();
            return;
        }
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.HasShutdownStarted)
            return;
        if (!application.Dispatcher.CheckAccess())
        {
            try
            {
                application.Dispatcher.BeginInvoke(new Action(EnsureIslandWindow));
            }
            catch (InvalidOperationException) { }
            return;
        }
        if (!App.Settings.Prop.MusicIslandOverlay)
        {
            CloseAll();
            return;
        }
        if (_active is { _disposed: false } active)
        {
            if (active._interactive == WantsInteractive)
            {
                active.ApplySettings();
                return;
            }
            CloseAll();
        }
        _active = new MusicIslandOverlayWindow(WantsInteractive);
        application.Resources[ResourceKey] = _active;
        _active.Show();
    }

    public static void Refresh()
    {
        if (_active is { _disposed: false } active)
            _ = active.RefreshNowAsync(force: true);
    }

    public static void ToggleExpanded()
    {
        if (_active is not { _disposed: false } active)
            return;
        _hiddenForNow = false;
        active.UpdateVisibility();
        if (!active._shown)
            return;
        active.SetExpanded(!active._expanded);
        active.UpdateVisibility();
    }

    public static void HideForNow()
    {
        _hiddenForNow = true;
        if (_active is not { _disposed: false } active)
            return;
        active.ClearFeedback();
        active.SetExpanded(false);
        active.UpdateVisibility();
    }

    public static void CloseAll()
    {
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.HasShutdownStarted)
            return;
        if (!application.Dispatcher.CheckAccess())
        {
            try
            {
                application.Dispatcher.BeginInvoke(new Action(CloseAll));
            }
            catch (InvalidOperationException) { }
            return;
        }
        MusicIslandOverlayWindow? active = _active;
        _active = null;
        application.Resources.Remove(ResourceKey);
        if (active == null)
            return;
        try
        {
            active.Close();
        }
        catch (InvalidOperationException) { }
    }

    private MusicIslandOverlayWindow(bool interactive)
    {
        Voidstrap.UI.CornerStyle.SetKeep(this, true);
        _interactive = interactive;
        Title = "Voidstrap Music";
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Manual;
        Opacity = _screenDragHidden ? 0 : 1;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        LinuxOverlaySurface.ReleaseMainWindowClaim(this);

        _view = new MusicIslandView();
        _view.CommandRequested += OnCommandRequested;
        _view.OpenMusicRequested += OnOpenMusicRequested;
        _view.MouseEnter += OnIslandMouseEnter;
        _view.MouseLeave += OnIslandMouseLeave;
        _view.LayoutRequested += OnViewLayoutRequested;
        _view.QueueRequested += OnQueueRequested;
        _view.ShellAnimationCompleted += OnShellAnimationCompleted;
        _view.InputBoundsChanged += OnInputBoundsChanged;
        PreviewMouseLeftButtonDown += OnPreviewMouseDown;
        PreviewMouseMove += OnPreviewMouseMove;
        PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
        LostMouseCapture += OnLostMouseCapture;
        Content = _view;

        _poll.Tick += OnPollTick;
        _clock.Tick += OnClockTick;
        _feedbackTimer.Tick += OnFeedbackTick;
        _collapseTimer.Tick += OnCollapseTick;
        SizeChanged += OnWindowSizeChanged;

        _anchor = new RobloxOverlayAnchor(this, placement: RobloxOverlayPlacement.Center, customPosition: ComputePosition);
        SpotifyNowPlaying.CurrentChanged += OnCurrentChanged;
        SpotifyNowPlaying.Feedback += OnServiceFeedback;
        Loaded += OnLoaded;
        Closed += OnClosed;

        _track = SpotifyNowPlaying.Current;
        if (_track != null)
            _view.SetTrack(_track);
        _musicPanelOpen = IsMusicPanelOpen();
        ApplySettings();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_disposed)
                return;
            ResizeToContent();
            _anchor.Refresh();
            UpdateNativeInputRegion();
        }));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _source?.AddHook(WndProc);
    }

    private nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x84 && _interactive && _shown && !_screenDragHidden && !_dragging)
        {
            int x = (short)((long)lParam & 0xffff);
            int y = (short)(((long)lParam >> 16) & 0xffff);
            if (VisualTreeHelper.HitTest(_view, _view.PointFromScreen(new Point(x, y))) == null)
            {
                handled = true;
                return new nint(-1);
            }
        }
        return nint.Zero;
    }

    private static bool IsMusicPanelOpen()
    {
        SessionDock? dock = SessionDock.ActiveInstance;
        return dock?.IsOpen == true && dock.IsMusicPanelOpen;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyWindowStyle();
        UpdateNativeInputRegion();
        _clock.Start();
        _poll.Start();
        _ = RefreshNowAsync(force: true);
    }

    private void ApplySettings()
    {
        MusicIslandSettings settings = Settings;
        settings.Normalize();
        _view.ApplySettings(settings, _interactive, SessionDock.ActiveInstance != null);
        ResizeToContent();
        _anchor.Refresh();
        UpdateVisibility();
        ApplyWindowStyle();
    }

    private async Task RefreshNowAsync(bool force)
    {
        if (_disposed || _polling)
            return;
        _polling = true;
        try
        {
            MusicPlaybackSnapshot? track = await SpotifyNowPlaying.RefreshAsync(_track?.Title).ConfigureAwait(true);
            if (_disposed)
                return;
            ApplyTrack(track);
        }
        catch (Exception ex)
        {
            if (!_pollFailureLogged)
            {
                _pollFailureLogged = true;
                App.Logger.WriteLine("MusicIslandOverlayWindow", "Spotify status could not be refreshed: " + ex.GetType().Name);
            }
        }
        finally
        {
            _polling = false;
            if (!_disposed)
            {
                _initialRefreshPending = false;
                UpdateVisibility();
            }
        }
    }

    private async void OnPollTick(object? sender, EventArgs e)
    {
        SyncMusicPanelState();
        if (_polling)
            return;
        await RefreshNowAsync(force: false);
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        SyncMusicPanelState();
        _view.SetMusicAvailable(SessionDock.ActiveInstance != null && _interactive);
        UpdateVisibility();
        if (_shown)
            _view.RefreshFromState();
    }

    private void OnCurrentChanged(MusicPlaybackSnapshot? snapshot)
    {
        if (_disposed)
            return;
        ApplyTrack(snapshot);
    }

    private void ApplyTrack(MusicPlaybackSnapshot? track)
    {
        if (_disposed)
            return;
        MusicPlaybackSnapshot? previous = _track;
        bool naturalChange = previous != null && track != null && (previous.Title != track.Title || previous.Artist != track.Artist);
        _track = track;
        _view.SetTrack(track);
        if (naturalChange)
        {
            ClearFeedback();
            if (Settings.ReturnOnTrackChange && !_dragging)
                SetExpanded(false);
            _view.ReloadQueue();
        }
        ResizeToContent();
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        if (_disposed)
            return;
        MusicIslandSettings settings = Settings;
        bool pageOpen = IsMusicPanelOpen();
        bool enabled = App.Settings.Prop.MusicIslandOverlay && !Voidstrap.Utility.Platform.IsMacOS;
        bool live = SpotifyNowPlaying.IsLive(_track);
        if (!live && _track != null)
        {
            _track = null;
            _view.SetTrack(null);
        }
        bool show = enabled
            && !_screenDragHidden
            && !_hiddenForNow
            && !pageOpen
            && !_refreshingForReturn
            && !_initialRefreshPending
            && _track != null
            && !string.IsNullOrWhiteSpace(_track.Title)
            && live
            && (_track.Playing || settings.ShowWhenPaused);
        if (_shown == show)
        {
            ApplyWindowStyle();
            UpdateNativeInputRegion();
            return;
        }
        _shown = show;
        if (!show)
        {
            _collapseTimer.Stop();
            _queueRequestVersion++;
            _feedbackTimer.Stop();
            _feedback = null;
            _view.SetFeedback(null);
            _view.SetExpanded(false);
            _hovered = false;
            _view.SetHovered(false);
            _view.Visibility = Visibility.Collapsed;
            _expanded = false;
        }
        else
        {
            _view.SetTrack(_track);
            _view.SetFeedback(_feedback);
            _view.SetExpanded(_expanded);
            _view.Visibility = Visibility.Visible;
            _view.SetMusicAvailable(SessionDock.ActiveInstance != null && _interactive);
            ResizeToContent();
            _anchor.Refresh();
        }
        ApplyWindowStyle();
        UpdateNativeInputRegion();
    }

    private void SyncMusicPanelState()
    {
        if (_disposed)
            return;
        bool open = IsMusicPanelOpen();
        if (_musicPanelOpen == open)
            return;
        _musicPanelOpen = open;
        if (open)
        {
            ClearFeedback();
            SetExpanded(false);
            UpdateVisibility();
            return;
        }
        if (!App.Settings.Prop.MusicIslandOverlay)
            return;
        ClearFeedback();
        SetExpanded(false);
        _refreshingForReturn = true;
        UpdateVisibility();
        ReturnFromMusicPanelAsync();
    }

    private async void ReturnFromMusicPanelAsync()
    {
        try
        {
            MusicPlaybackSnapshot? track = await SpotifyNowPlaying.RefreshAsync(_track?.Title).ConfigureAwait(true);
            if (!_disposed)
                ApplyTrack(track);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("MusicIslandOverlayWindow", "Spotify status could not be refreshed after the music page closed: " + ex.GetType().Name);
        }
        finally
        {
            _refreshingForReturn = false;
            if (!_disposed)
            {
                ResizeToContent();
                UpdateVisibility();
            }
        }
    }

    private void OnIslandMouseEnter(object sender, MouseEventArgs e)
    {
        if (!_interactive || !_shown || _dragging)
            return;
        _collapseTimer.Stop();
        if (!Settings.HoverExpand)
            return;
        _hovered = true;
        _view.SetHovered(true);
    }

    private void OnIslandMouseLeave(object sender, MouseEventArgs e)
    {
        if (_view.IsVolumeOpen && !_dragging)
            _view.CloseVolume();
        if ((!_expanded && !_hovered) || _dragging)
            return;
        _collapseTimer.Stop();
        _collapseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(Settings.CollapseDelay, 0, 1000));
        _collapseTimer.Start();
    }

    private void OnCollapseTick(object? sender, EventArgs e)
    {
        _collapseTimer.Stop();
        if (_disposed || _dragging || (!_expanded && !_hovered))
            return;
        if (_view.IsMouseOver)
            return;
        _hovered = false;
        _view.SetHovered(false);
        if (_expanded)
            SetExpanded(false);
    }

    private void SetExpanded(bool expanded)
    {
        if (_disposed)
            return;
        if (expanded && !_shown)
            return;
        if (expanded)
            _collapseTimer.Stop();
        if (expanded && _feedback != null)
            ClearFeedback();
        if (!expanded)
            _queueRequestVersion++;
        double from = _view.DisplayedShellHeight;
        _expanded = expanded;
        _view.SetExpanded(expanded);
        if (expanded)
        {
            double target = ResizeToContent();
            _view.AnimateShellHeight(from, target, true);
        }
        else
        {
            _view.AnimateShellHeight(from, _view.TargetCompactShellHeight, true);
        }
    }

    private void OnViewLayoutRequested()
    {
        if (_disposed || !_expanded)
            return;
        double from = _view.DisplayedShellHeight;
        double target = ResizeToContent();
        _view.AnimateShellHeight(from, target, true);
    }

    private void OnShellAnimationCompleted()
    {
        if (_disposed || _expanded)
            return;
        ResizeToContent();
    }

    private async void OnQueueRequested()
    {
        int version = ++_queueRequestVersion;
        try
        {
            IReadOnlyList<MusicQueueEntry>? entries = await SpotifyNowPlaying.GetUpNextAsync(5).ConfigureAwait(true);
            if (_disposed || version != _queueRequestVersion || !_view.IsQueueOpen)
                return;
            _view.SetQueue(entries);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("MusicIslandOverlayWindow", "The music queue could not be read: " + ex.GetType().Name);
            if (!_disposed && version == _queueRequestVersion && _view.IsQueueOpen)
                _view.SetQueue(null);
        }
    }

    private void OnOpenMusicRequested()
    {
        if (!_interactive || SessionDock.ActiveInstance is not { } dock)
            return;
        ClearFeedback();
        dock.OpenAction("music");
        SyncMusicPanelState();
    }

    private async void OnCommandRequested(MusicCommand command, double? value)
    {
        if (!_interactive || _disposed)
            return;
        double? argument = value;
        TimeSpan? target = null;
        switch (command)
        {
            case MusicCommand.VolumeUp:
            case MusicCommand.VolumeDown:
                argument = Math.Clamp(Settings.VolumeStep, 1, 100) / 100.0;
                break;
            case MusicCommand.SeekBackward:
            case MusicCommand.SeekForward:
                argument = Settings.SeekStep;
                break;
            case MusicCommand.SeekTo:
                if (value is double seconds && double.IsFinite(seconds))
                    target = TimeSpan.FromSeconds(Math.Max(0, seconds));
                else
                    return;
                argument = null;
                break;
            case MusicCommand.SetVolume:
                if (value is double volume && double.IsFinite(volume))
                    argument = Math.Clamp(volume, 0, 1);
                else
                    return;
                break;
        }
        try
        {
            await SpotifyNowPlaying.ExecuteAsync(command, argument, target).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("MusicIslandOverlayWindow", "The music command could not be completed: " + ex.GetType().Name);
        }
    }

    private void OnServiceFeedback(MusicFeedback feedback)
    {
        if (_disposed || App.Settings.Prop.MusicIslandOverlay != true)
            return;
        if (feedback.Command is MusicCommand.Previous or MusicCommand.Next
            && feedback.Status == MusicCommandStatus.Accepted)
            return;
        MusicIslandSettings settings = Settings;
        if (!settings.ShowFeedback || _hiddenForNow || _screenDragHidden || IsMusicPanelOpen())
            return;
        if (!_shown || _expanded || _track == null || !SpotifyNowPlaying.IsLive(_track))
            return;
        bool category = feedback.Command is MusicCommand.VolumeUp or MusicCommand.VolumeDown or MusicCommand.SetVolume or MusicCommand.Mute
            ? settings.FeedbackVolume
            : feedback.Command is MusicCommand.SeekBackward or MusicCommand.SeekForward or MusicCommand.SeekTo
                ? settings.FeedbackSeek
                : settings.FeedbackTransport;
        if (!category)
            return;
        _feedback = feedback;
        _view.SetFeedback(feedback);
        _feedbackTimer.Stop();
        _feedbackTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(settings.FeedbackSeconds, 1, 10));
        _feedbackTimer.Start();
        ResizeToContent();
    }

    private void OnFeedbackTick(object? sender, EventArgs e)
    {
        ClearFeedback();
        UpdateVisibility();
    }

    private void ClearFeedback()
    {
        _feedbackTimer.Stop();
        if (_feedback == null)
            return;
        _feedback = null;
        _view.SetFeedback(null);
        ResizeToContent();
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _suppressDrag = false;
        _pressOnPill = false;
        if (!_interactive || !_shown)
            return;
        bool closedVolume = false;
        if (_view.IsVolumeOpen && !_view.IsVolumeTarget(e.OriginalSource as DependencyObject))
        {
            _view.CloseVolume();
            closedVolume = true;
        }
        if (!_expanded && _feedback != null)
        {
            ClearFeedback();
            UpdateVisibility();
            _suppressDrag = true;
            e.Handled = true;
            return;
        }
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source != null && !ReferenceEquals(source, _view))
        {
            if (source is ButtonBase or Slider or Thumb)
            {
                _suppressDrag = true;
                return;
            }
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        _dragCandidate = true;
        _dragging = false;
        _pressOnPill = !closedVolume && _view.IsPillSurfaceTarget(e.OriginalSource as DependencyObject);
        _pressScreen = PointToScreen(e.GetPosition(this));
        RobloxWindowRect rect = RobloxWindowTracker.Current;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : dpi.DpiScaleX;
        double scaleY = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : dpi.DpiScaleY;
        int width = Math.Max(1, (int)Math.Ceiling(ActualWidth * scaleX - 0.01));
        int height = Math.Max(1, (int)Math.Ceiling(ActualHeight * scaleY - 0.01));
        (_pressWindowLeft, _pressWindowTop) = ComputePosition(rect, scaleX, scaleY, width, height);
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_interactive || !_shown || _suppressDrag || !_dragCandidate || e.LeftButton != MouseButtonState.Pressed)
            return;
        Point screen = PointToScreen(e.GetPosition(this));
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double deltaX = (screen.X - _pressScreen.X) / Math.Max(0.1, dpi.DpiScaleX);
        double deltaY = (screen.Y - _pressScreen.Y) / Math.Max(0.1, dpi.DpiScaleY);
        if (!_dragging)
        {
            if (Math.Abs(deltaX) < DragThreshold && Math.Abs(deltaY) < DragThreshold)
                return;
            _dragging = true;
            _collapseTimer.Stop();
            CaptureMouse();
        }
        RobloxWindowRect rect = RobloxWindowTracker.Current;
        double scaleX = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : dpi.DpiScaleX;
        double scaleY = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : dpi.DpiScaleY;
        int width = Math.Max(1, (int)Math.Ceiling(ActualWidth * scaleX - 0.01));
        int height = Math.Max(1, (int)Math.Ceiling(ActualHeight * scaleY - 0.01));
        int left = _pressWindowLeft + (int)Math.Round((screen.X - _pressScreen.X));
        int top = _pressWindowTop + (int)Math.Round((screen.Y - _pressScreen.Y));
        MusicIslandSettings settings = Settings;
        if (settings.Style == MusicIslandStyle.Notch)
        {
            int travelX = Math.Max(0, rect.Width - width);
            left = rect.Left + Math.Clamp(left - rect.Left, 0, travelX);
            settings.Horizontal = travelX > 0 ? Math.Clamp((int)Math.Round((left - rect.Left) * 100.0 / travelX), 0, 100) : 50;
        }
        else
        {
            int edgeX = (int)Math.Round(Math.Clamp(settings.EdgeSpacing, 0, 64) * scaleX);
            int edgeY = (int)Math.Round(Math.Clamp(settings.EdgeSpacing, 0, 64) * scaleY);
            double effectiveScale = Math.Clamp(settings.Scale, 80, 150) / 100.0 * 0.95;
            int compactHeight = Math.Max(1, (int)Math.Ceiling(CompactShellHeight * effectiveScale * scaleY));
            int compactTop = top + (settings.Vertical <= 50 ? 0 : Math.Max(0, height - compactHeight));
            int travelX = Math.Max(0, rect.Width - width - edgeX * 2);
            int travelY = Math.Max(0, rect.Height - compactHeight - edgeY * 2);
            int minX = rect.Left + edgeX;
            int minY = rect.Top + edgeY;
            left = minX + Math.Clamp(left - minX, 0, travelX);
            top = minY + Math.Clamp(compactTop - minY, 0, travelY);
            settings.Horizontal = travelX > 0 ? Math.Clamp((int)Math.Round((left - minX) * 100.0 / travelX), 0, 100) : 50;
            settings.Vertical = travelY > 0 ? Math.Clamp((int)Math.Round((top - minY) * 100.0 / travelY), 0, 100) : 0;
        }
        _anchor.Refresh();
        e.Handled = true;
    }

    private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool dragged = _dragging;
        ReleaseDrag();
        if (dragged)
        {
            App.Settings.SaveDeferred();
            e.Handled = true;
            if (!_view.IsMouseOver)
                OnIslandMouseLeave(this, e);
            return;
        }
        if (!_suppressDrag && _pressOnPill && _interactive && _shown)
            SetExpanded(!_expanded);
        _pressOnPill = false;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging)
            ReleaseDrag();
    }

    private void ReleaseDrag()
    {
        _dragCandidate = false;
        _dragging = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
    }

    public static (int Left, int Top) ComputePosition(RobloxWindowRect rect, double scaleX, double scaleY, int width, int height)
    {
        MusicIslandSettings settings = Settings;
        double horizontal = Math.Clamp(settings.Horizontal, 0, 100) / 100.0;
        int travelX = Math.Max(0, rect.Width - width);
        if (settings.Style == MusicIslandStyle.Notch)
            return (rect.Left + (int)Math.Round(travelX * horizontal), rect.Top);
        int edgeX = (int)Math.Round(Math.Clamp(settings.EdgeSpacing, 0, 64) * scaleX);
        int edgeY = (int)Math.Round(Math.Clamp(settings.EdgeSpacing, 0, 64) * scaleY);
        double effectiveScale = Math.Clamp(settings.Scale, 80, 150) / 100.0 * 0.95;
        int compactHeight = Math.Max(1, (int)Math.Ceiling(CompactShellHeight * effectiveScale * scaleY));
        int availableWidth = Math.Max(0, rect.Width - width - edgeX * 2);
        int availableHeight = Math.Max(0, rect.Height - compactHeight - edgeY * 2);
        double vertical = Math.Clamp(settings.Vertical, 0, 100) / 100.0;
        int left = rect.Left + edgeX + (int)Math.Round(availableWidth * horizontal);
        int compactTop = rect.Top + edgeY + (int)Math.Round(availableHeight * vertical);
        int envelopeTop = settings.Vertical <= 50
            ? compactTop
            : compactTop - Math.Max(0, height - compactHeight);
        return (left, envelopeTop);
    }

    private double ResizeToContent(bool animate = false)
    {
        if (_disposed)
            return _targetHeight;
        RobloxWindowRect rect = RobloxWindowTracker.Current;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : Math.Max(0.1, dpi.DpiScaleX);
        double scaleY = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : Math.Max(0.1, dpi.DpiScaleY);
        double availableWidth = rect.Valid ? Math.Max(96, rect.Width / scaleX - EdgeMargin * 2) : 640;
        double availableHeight = rect.Valid ? Math.Max(96, rect.Height / scaleY - EdgeMargin * 2) : 640;
        _view.SetConstrained(false);
        _view.Measure(new Size(availableWidth, availableHeight));
        Size desired = _view.DesiredSize;
        if (desired.Width > availableWidth + 0.5 || desired.Height > availableHeight + 0.5)
        {
            _view.SetConstrained(true);
            _view.Measure(new Size(availableWidth, availableHeight));
            desired = _view.DesiredSize;
        }
        double width = Math.Max(1, Math.Ceiling(desired.Width));
        double height = Math.Max(1, Math.Ceiling(desired.Height));
        double effectiveScale = Math.Clamp(Settings.Scale, 80, 150) / 100.0 * 0.95;
        double envelopeHeight = Math.Ceiling(EnvelopeHeight * effectiveScale);
        _view.SetEnvelopeTopAligned(Settings.Style == MusicIslandStyle.Notch || Settings.Vertical <= 50);
        if (Math.Abs(Width - width) > 0.25)
            Width = width;
        if (Math.Abs(Height - envelopeHeight) > 0.25)
            Height = envelopeHeight;
        _targetHeight = Height;
        _anchor.Refresh();
        return height;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => _anchor.Refresh();

    private void OnInputBoundsChanged() => UpdateNativeInputRegion();

    private void UpdateNativeInputRegion()
    {
        if (!Voidstrap.Utility.Platform.IsWindows || _disposed)
            return;
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;
        if (!_interactive || !_shown || _screenDragHidden || !IsVisible)
        {
            _ = SetWindowRgn(hwnd, nint.Zero, 1);
            return;
        }
        Rect[] bounds = _view.GetVisibleInputBounds();
        if (bounds.Length == 0)
        {
            _ = SetWindowRgn(hwnd, nint.Zero, 1);
            return;
        }
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        nint union = CreateRectRgn(0, 0, 0, 0);
        if (union == 0)
            return;
        bool any = false;
        foreach (Rect rect in bounds)
        {
            int left = (int)Math.Floor(rect.Left * dpi.DpiScaleX);
            int top = (int)Math.Floor(rect.Top * dpi.DpiScaleY);
            int right = (int)Math.Ceiling(rect.Right * dpi.DpiScaleX);
            int bottom = (int)Math.Ceiling(rect.Bottom * dpi.DpiScaleY);
            if (right <= left || bottom <= top)
                continue;
            nint part = CreateRectRgn(left, top, right, bottom);
            if (part == 0)
                continue;
            _ = CombineRgn(union, union, part, 2);
            _ = DeleteObject(part);
            any = true;
        }
        if (!any || SetWindowRgn(hwnd, union, 1) == 0)
            _ = DeleteObject(union);
    }

    private void ApplyWindowStyle()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            LinuxOverlaySurface.MakeClickThrough(this);
            return;
        }
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;
        int style = GetWindowLongW(hwnd, -20) | 0x80 | 0x08000000;
        bool hitTest = _interactive && _shown && !_screenDragHidden;
        style = !hitTest ? style | 0x20 : style & ~0x20;
        _ = SetWindowLongW(hwnd, -20, style);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _disposed = true;
        _poll.Stop();
        _clock.Stop();
        _feedbackTimer.Stop();
        _collapseTimer.Stop();
        _poll.Tick -= OnPollTick;
        _clock.Tick -= OnClockTick;
        _feedbackTimer.Tick -= OnFeedbackTick;
        _collapseTimer.Tick -= OnCollapseTick;
        SizeChanged -= OnWindowSizeChanged;
        _view.CommandRequested -= OnCommandRequested;
        _view.OpenMusicRequested -= OnOpenMusicRequested;
        _view.LayoutRequested -= OnViewLayoutRequested;
        _view.QueueRequested -= OnQueueRequested;
        _view.ShellAnimationCompleted -= OnShellAnimationCompleted;
        _view.InputBoundsChanged -= OnInputBoundsChanged;
        _view.MouseEnter -= OnIslandMouseEnter;
        _view.MouseLeave -= OnIslandMouseLeave;
        PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
        PreviewMouseMove -= OnPreviewMouseMove;
        PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
        LostMouseCapture -= OnLostMouseCapture;
        SpotifyNowPlaying.CurrentChanged -= OnCurrentChanged;
        SpotifyNowPlaying.Feedback -= OnServiceFeedback;
        Loaded -= OnLoaded;
        Closed -= OnClosed;
        _anchor.Dispose();
        _source?.RemoveHook(WndProc);
        _source = null;
        if (ReferenceEquals(_active, this))
            _active = null;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLongW(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static partial int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    private static partial int CombineRgn(nint destination, nint sourceA, nint sourceB, int mode);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(nint hwnd, nint region, int redraw);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint obj);
}
