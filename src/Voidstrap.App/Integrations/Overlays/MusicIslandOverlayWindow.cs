using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
    private const double EnvelopeHeight = 520;
    private const double CompactEnvelopeHeight = 64;
    private const double CompactShellHeight = 44;

    private static MusicIslandOverlayWindow? _active;
    private static bool _screenDragHidden;
    private static bool _hiddenForNow;

    private readonly bool _interactive;
    private readonly MusicIslandView _view;
    private readonly double _room;
    private readonly RobloxOverlayAnchor _anchor;
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _feedbackTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _collapseTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _inputRegionTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    private HwndSource? _source;

    private MusicPlaybackSnapshot? _track;
    private MusicFeedback? _feedback;
    private bool _disposed;
    private bool _shown;
    private bool _expanded;
    private bool _tall;
    private bool _hovered;
    private bool _pressClosedVolume;
    private bool _polling;
    private bool _refreshingForReturn;
    private bool _initialRefreshPending = true;
    private bool _musicPanelOpen;
    private bool _pollFailureLogged;
    private bool _nativeInputRegionCleared = true;
    private int[]? _lastNativeInputBounds;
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
        SessionDock.ActiveInstance?.ApplyMusicSettings();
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
        _active.Open();
    }

    public static void SyncWithDock()
    {
        if (_active is not { _disposed: false } active)
            return;
        active.SyncMusicPanelState();
        active.UpdateVisibility();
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
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        LinuxOverlaySurface.ReleaseMainWindowClaim(this);

        _view = new MusicIslandView();
        _view.Visibility = Visibility.Collapsed;
        _room = interactive ? MusicIslandView.PullRoom : 0;
        _view.CommandRequested += OnCommandRequested;
        _view.OpenMusicRequested += OnOpenMusicRequested;
        _view.PointerOverChanged += OnPointerOverChanged;
        _view.LayoutRequested += OnViewLayoutRequested;
        _view.QueueRequested += OnQueueRequested;
        _view.ShellAnimationCompleted += OnShellAnimationCompleted;
        _view.InputBoundsChanged += OnInputBoundsChanged;
        _view.MovingChanged += OnMovingChanged;
        _view.PillClicked += OnPillClicked;
        PreviewMouseLeftButtonDown += OnPreviewMouseDown;
        Content = new Border { Padding = new Thickness(_room), Child = _view };

        _poll.Tick += OnPollTick;
        _clock.Tick += OnClockTick;
        _feedbackTimer.Tick += OnFeedbackTick;
        _collapseTimer.Tick += OnCollapseTick;
        _inputRegionTimer.Tick += OnInputRegionTimerTick;
        SizeChanged += OnWindowSizeChanged;

        _anchor = new RobloxOverlayAnchor(this, placement: RobloxOverlayPlacement.Center, customPosition: ComputeOverlayPosition) { Suspended = true };
        SpotifyNowPlaying.CurrentChanged += OnCurrentChanged;
        SpotifyNowPlaying.Feedback += OnServiceFeedback;
        Loaded += OnLoaded;
        IsVisibleChanged += OnVisibleChanged;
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
        if (message == 0x84 && _interactive && _shown && !_screenDragHidden)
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

    private void Open()
    {
        _anchor.Open();
        ApplyWindowStyle();
        _poll.Start();
        _ = RefreshNowAsync();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyWindowStyle();
        UpdateNativeInputRegion();
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateClock();
        if (IsVisible && !_initialRefreshPending)
            _ = RefreshNowAsync();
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

    private async Task RefreshNowAsync()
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
                App.Logger.WriteWarning("MusicIslandOverlayWindow", "Spotify status could not be refreshed: " + ex.GetType().Name);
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
        if (Voidstrap.Utility.Platform.UsesLinuxHost || RobloxWindowTracker.Current.Foreground)
            await RefreshNowAsync();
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
        if (_disposed || ReferenceEquals(_track, track))
            return;
        MusicPlaybackSnapshot? previous = _track;
        bool naturalChange = previous != null && track != null && (previous.Title != track.Title || previous.Artist != track.Artist);
        _track = track;
        bool layoutChanged = _view.SetTrack(track);
        if (naturalChange)
        {
            ClearFeedback();
            if (Settings.ReturnOnTrackChange)
                SetExpanded(false);
            _view.ReloadQueue();
        }
        if (layoutChanged && _shown)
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
            && SessionDock.ActiveInstance?.ShowsMusicPlayer != true
            && !_refreshingForReturn
            && !_initialRefreshPending
            && _track != null
            && !string.IsNullOrWhiteSpace(_track.Title)
            && live
            && (_track.Playing || settings.ShowWhenPaused);
        Visibility expectedVisibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_shown == show && (_view.Visibility == expectedVisibility || _view.IsLeaving))
            return;
        _shown = show;
        if (!show)
        {
            _collapseTimer.Stop();
            _queueRequestVersion++;
            _feedbackTimer.Stop();
            _feedback = null;
            _view.SetFeedback(null);
            double from = _view.DisplayedShellHeight;
            _view.SetExpanded(false);
            _hovered = false;
            _view.SetHovered(false);
            _view.AnimateShellHeight(from, _view.TargetCompactShellHeight, true);
            _view.Leave(animate: !_screenDragHidden);
            _expanded = false;
            if (!_view.IsLeaving)
                _anchor.Suspended = true;
        }
        else
        {
            _tall = _expanded;
            _view.SetTrack(_track);
            _view.SetFeedback(_feedback);
            _view.SetExpanded(_expanded);
            _view.Appear();
            _view.SetMusicAvailable(SessionDock.ActiveInstance != null && _interactive);
            ResizeToContent();
            _anchor.Suspended = false;
        }
        UpdateClock();
        ApplyWindowStyle();
        UpdateNativeInputRegion();
    }

    private void UpdateClock()
    {
        _clock.IsEnabled = IsVisible && _shown && (_expanded || _hovered);
        MemoryManager.SetOverlayActive(ResourceKey, _clock.IsEnabled);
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
            UpdateVisibility();
            ClearFeedback();
            SetExpanded(false);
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
            App.Logger.WriteWarning("MusicIslandOverlayWindow", "Spotify status could not be refreshed after the music page closed: " + ex.GetType().Name);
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

    private void OnPointerOverChanged()
    {
        if (_view.IsPointerOver)
            OnPointerEntered();
        else
            OnPointerLeft();
    }

    private void OnPointerEntered()
    {
        if (!_interactive || !_shown)
            return;
        _collapseTimer.Stop();
        if (!Settings.HoverExpand)
            return;
        _hovered = true;
        _view.SetHovered(true);
        UpdateClock();
    }

    private void OnPointerLeft()
    {
        if (_view.IsVolumeOpen)
            _view.CloseVolume();
        if (!_expanded && !_hovered)
            return;
        _collapseTimer.Stop();
        _collapseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(Settings.CollapseDelay, 0, 1000));
        _collapseTimer.Start();
    }

    private void OnCollapseTick(object? sender, EventArgs e)
    {
        _collapseTimer.Stop();
        if (_disposed || (!_expanded && !_hovered))
            return;
        if (_view.IsPointerOver)
            return;
        _hovered = false;
        _view.SetHovered(false);
        if (_expanded)
            SetExpanded(false);
        UpdateClock();
    }

    private void SetExpanded(bool expanded)
    {
        if (_disposed)
            return;
        if (expanded && !_shown)
            return;
        if (expanded)
            _collapseTimer.Stop();
        bool endsFeedback = expanded && _feedback != null;
        if (endsFeedback)
        {
            _feedbackTimer.Stop();
            _feedback = null;
        }
        if (!expanded)
            _queueRequestVersion++;
        double from = _view.DisplayedShellHeight;
        double previousTop = Top;
        if (expanded)
        {
            _view.SetMusicAvailable(SessionDock.ActiveInstance != null && _interactive);
            if (!_tall)
            {
                _tall = true;
                ResizeToContent();
            }
        }
        _expanded = expanded;
        _view.SetExpanded(expanded);
        UpdateClock();
        if (endsFeedback)
            _view.SetFeedback(null);
        if (expanded)
        {
            double target = ResizeToContent();
            _view.AnimateShellHeight(from, target, true);
            App.Logger.WriteLine("MusicIslandOverlayWindow", $"Expanded downward from y {previousTop:0.#} to {Top:0.#}; shell height {from:0.#} to {target:0.#}; vertical {Settings.Vertical}");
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
        _tall &= _view.IsMoving;
        ResizeToContent();
    }

    private void OnMovingChanged()
    {
        ApplyNativeInputRegion();
        if (_disposed || _view.IsMoving)
            return;
        if (!_shown)
            _anchor.Suspended = true;
        else if (_tall && !_expanded)
            OnShellAnimationCompleted();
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
            App.Logger.WriteWarning("MusicIslandOverlayWindow", "The music queue could not be read: " + ex.GetType().Name);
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
        await MusicIslandCommands.RunAsync(command, value).ConfigureAwait(true);
    }

    private void OnServiceFeedback(MusicFeedback feedback)
    {
        if (_disposed || App.Settings.Prop.MusicIslandOverlay != true)
            return;
        if (_hiddenForNow || _screenDragHidden || IsMusicPanelOpen() || !MusicIslandCommands.ShowsFeedback(feedback))
            return;
        if (!_shown || _expanded || _track == null || !SpotifyNowPlaying.IsLive(_track))
            return;
        _feedback = feedback;
        _view.SetFeedback(feedback);
        _feedbackTimer.Stop();
        _feedbackTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.FeedbackSeconds, 1, 10));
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
        if (!_interactive || !_shown)
            return;
        _pressClosedVolume = _view.IsVolumeOpen && !_view.IsVolumeTarget(e.OriginalSource as DependencyObject);
        if (_pressClosedVolume)
            _view.CloseVolume();
        if (_expanded || _feedback == null)
            return;
        ClearFeedback();
        UpdateVisibility();
        e.Handled = true;
    }

    private void OnPillClicked()
    {
        if (_interactive && _shown && !_pressClosedVolume)
            SetExpanded(!_expanded);
    }

    private (int Left, int Top) ComputeOverlayPosition(RobloxWindowRect rect, double scaleX, double scaleY, int width, int height)
    {
        int roomX = (int)Math.Round(_room * scaleX);
        int roomY = (int)Math.Round(_room * scaleY);
        (int left, int top) = ComputePosition(rect, scaleX, scaleY, Math.Max(1, width - roomX * 2), Math.Max(1, height - roomY * 2), _expanded);
        return (left - roomX, top - roomY);
    }

    public static (int Left, int Top) ComputePosition(RobloxWindowRect rect, double scaleX, double scaleY, int width, int height) =>
        ComputePosition(rect, scaleX, scaleY, width, height, false);

    private static (int Left, int Top) ComputePosition(RobloxWindowRect rect, double scaleX, double scaleY, int width, int height, bool expanded)
    {
        MusicIslandSettings settings = Settings;
        double horizontal = Math.Clamp(settings.Horizontal, 0, 100) / 100.0;
        double effectiveScale = Math.Clamp(settings.Scale, 80, 150) / 100.0 * 0.95;
        int buttonSpace = Math.Clamp((int)Math.Round(MusicIslandView.ButtonSpace * effectiveScale * scaleX), 0, width);
        int islandOffset = settings.ButtonSide == MusicIslandButtonSide.Left ? buttonSpace : 0;
        int islandWidth = width - buttonSpace;
        bool keepButtonInside = WantsInteractive && settings.ShowMusicButton;
        if (settings.Style == MusicIslandStyle.Notch)
            return (PlaceHorizontally(rect, width, islandWidth, islandOffset, 0, horizontal, keepButtonInside), rect.Top);
        int edgeX = (int)Math.Round(Math.Clamp(settings.EdgeSpacing, 0, 64) * scaleX);
        int edgeY = (int)Math.Round(Math.Clamp(settings.EdgeSpacing, 0, 64) * scaleY);
        int compactHeight = Math.Max(1, (int)Math.Ceiling(CompactShellHeight * effectiveScale * scaleY));
        int availableHeight = Math.Max(0, rect.Height - compactHeight - edgeY * 2);
        double vertical = Math.Clamp(settings.Vertical, 0, 100) / 100.0;
        int left = PlaceHorizontally(rect, width, islandWidth, islandOffset, edgeX, horizontal, keepButtonInside);
        int compactTop = rect.Top + edgeY + (int)Math.Round(availableHeight * vertical);
        int envelopeTop;
        if (expanded)
        {
            int minimumTop = rect.Top + edgeY;
            int maximumTop = Math.Max(minimumTop, rect.Top + rect.Height - edgeY - height);
            envelopeTop = Math.Min(compactTop, maximumTop);
        }
        else
        {
            envelopeTop = settings.Vertical <= 50
                ? compactTop
                : compactTop - Math.Max(0, height - compactHeight);
        }
        return (left, envelopeTop);
    }

    private static int PlaceHorizontally(RobloxWindowRect rect, int width, int islandWidth, int islandOffset, int edge, double horizontal, bool keepButtonInside)
    {
        int travel = Math.Max(0, rect.Width - islandWidth - edge * 2);
        int left = rect.Left + edge + (int)Math.Round(travel * horizontal) - islandOffset;
        return keepButtonInside ? Math.Clamp(left, rect.Left, rect.Left + Math.Max(0, rect.Width - width)) : left;
    }

    private double ResizeToContent()
    {
        if (_disposed)
            return _targetHeight;
        RobloxWindowRect rect = RobloxWindowTracker.Current;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : Math.Max(0.1, dpi.DpiScaleX);
        double scaleY = Voidstrap.Utility.Platform.UsesLinuxHost ? 1 : Math.Max(0.1, dpi.DpiScaleY);
        double availableWidth = rect.Valid
            ? Math.Max(_view.MinimumLayoutWidth, rect.Width / scaleX - EdgeMargin * 2)
            : 640;
        double availableHeight = rect.Valid ? Math.Max(1, rect.Height / scaleY - EdgeMargin * 2) : 640;
        if (_expanded)
            _view.PrepareExpandedLayoutMeasure();
        _view.SetConstrained(false);
        _view.Measure(new Size(availableWidth, availableHeight));
        Size desired = _view.DesiredSize;
        if (desired.Width > availableWidth + 0.5 || desired.Height > availableHeight + 0.5)
        {
            _view.SetConstrained(true);
            _view.Measure(new Size(availableWidth, availableHeight));
            desired = _view.DesiredSize;
        }
        double width = Math.Max(_view.MinimumLayoutWidth, Math.Ceiling(desired.Width));
        double effectiveScale = Math.Clamp(Settings.Scale, 80, 150) / 100.0 * 0.95;
        bool growsDown = Settings.Style == MusicIslandStyle.Notch || Settings.Vertical <= 50;
        double envelopeHeight = Math.Min(Math.Ceiling((_tall || !growsDown ? EnvelopeHeight : CompactEnvelopeHeight) * effectiveScale), availableHeight);
        _view.SetEnvelopeTopAligned(_expanded || growsDown);
        // Not a number until it is set the first time, which no comparison is ever true for
        double windowWidth = width + _room * 2;
        double windowHeight = envelopeHeight + _room * 2;
        if (!(Math.Abs(Width - windowWidth) <= 0.25))
            Width = windowWidth;
        if (!(Math.Abs(Height - windowHeight) <= 0.25))
            Height = windowHeight;
        _targetHeight = Height;
        _view.Measure(new Size(width, envelopeHeight));
        _view.UpdateLayout();
        _anchor.Refresh();
        double targetShellHeight = _expanded
            ? Math.Max(_view.TargetCompactShellHeight, _view.DesiredShellHeight)
            : _view.TargetCompactShellHeight;
        return Math.Min(targetShellHeight, envelopeHeight / effectiveScale);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => _anchor.Refresh();

    private void OnInputBoundsChanged() => UpdateNativeInputRegion();

    private void UpdateNativeInputRegion()
    {
        if (!Voidstrap.Utility.Platform.IsWindows || _disposed)
            return;
        if (!_inputRegionTimer.IsEnabled)
            _inputRegionTimer.Start();
    }

    private void OnInputRegionTimerTick(object? sender, EventArgs e)
    {
        _inputRegionTimer.Stop();
        ApplyNativeInputRegion();
    }

    private void ApplyNativeInputRegion()
    {
        if (!Voidstrap.Utility.Platform.IsWindows || _disposed)
            return;
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;
        if (!_interactive || !_shown || _screenDragHidden || !IsVisible || _view.IsMoving)
        {
            ClearNativeInputRegion(hwnd);
            return;
        }
        Rect[] bounds = _view.GetVisibleInputBounds();
        if (bounds.Length == 0)
        {
            ClearNativeInputRegion(hwnd);
            return;
        }
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int[] pixelBounds = new int[bounds.Length * 4];
        int pixelCount = 0;
        for (int index = 0; index < bounds.Length; index++)
        {
            Rect rect = bounds[index];
            int left = (int)Math.Floor((rect.Left + _room) * dpi.DpiScaleX);
            int top = (int)Math.Floor((rect.Top + _room) * dpi.DpiScaleY);
            int right = (int)Math.Ceiling((rect.Right + _room) * dpi.DpiScaleX);
            int bottom = (int)Math.Ceiling((rect.Bottom + _room) * dpi.DpiScaleY);
            if (right <= left || bottom <= top)
                continue;
            pixelBounds[pixelCount++] = left;
            pixelBounds[pixelCount++] = top;
            pixelBounds[pixelCount++] = right;
            pixelBounds[pixelCount++] = bottom;
        }
        if (pixelCount == 0)
        {
            ClearNativeInputRegion(hwnd);
            return;
        }
        if (pixelCount != pixelBounds.Length)
            Array.Resize(ref pixelBounds, pixelCount);
        if (!_nativeInputRegionCleared && NativeInputBoundsMatch(pixelBounds))
            return;

        nint union = CreateRectRgn(0, 0, 0, 0);
        if (union == 0)
            return;
        bool any = false;
        for (int index = 0; index < pixelBounds.Length; index += 4)
        {
            int left = pixelBounds[index];
            int top = pixelBounds[index + 1];
            int right = pixelBounds[index + 2];
            int bottom = pixelBounds[index + 3];
            int width = right - left;
            int height = bottom - top;
            nint part;
            if (index == 0)
            {
                int radiusX = (int)Math.Ceiling(_view.PillCornerRadius * dpi.DpiScaleX);
                int radiusY = (int)Math.Ceiling(_view.PillCornerRadius * dpi.DpiScaleY);
                part = CreateRoundRectRgn(left, top, right, bottom, Math.Max(1, radiusX * 2), Math.Max(1, radiusY * 2));
                if (_view.IsNotchStyle && radiusY > 0)
                {
                    nint topCorners = CreateRectRgn(left, top, right, Math.Min(bottom, top + radiusY));
                    if (topCorners != 0)
                    {
                        _ = CombineRgn(part, part, topCorners, 2);
                        _ = DeleteObject(topCorners);
                    }
                }
            }
            else
            {
                part = CreateRoundRectRgn(left, top, right, bottom, width, height);
            }
            if (part == 0)
                continue;
            bool combined = CombineRgn(union, union, part, 2) != 0;
            _ = DeleteObject(part);
            any |= combined;
        }
        if (any && SetWindowRgn(hwnd, union, 1) != 0)
        {
            _nativeInputRegionCleared = false;
            _lastNativeInputBounds = pixelBounds;
            return;
        }
        if (!any)
            ClearNativeInputRegion(hwnd);
        _ = DeleteObject(union);
    }

    private bool NativeInputBoundsMatch(int[] bounds)
    {
        if (_lastNativeInputBounds is not { } last || last.Length != bounds.Length)
            return false;
        for (int index = 0; index < bounds.Length; index++)
            if (last[index] != bounds[index])
                return false;
        return true;
    }

    private void ClearNativeInputRegion(nint hwnd)
    {
        if (_nativeInputRegionCleared)
            return;
        if (SetWindowRgn(hwnd, nint.Zero, 1) != 0)
        {
            _nativeInputRegionCleared = true;
            _lastNativeInputBounds = null;
        }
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
        _view.Release();
        _shown = false;
        UpdateClock();
        _poll.Stop();
        _feedbackTimer.Stop();
        _collapseTimer.Stop();
        _inputRegionTimer.Stop();
        _poll.Tick -= OnPollTick;
        _clock.Tick -= OnClockTick;
        _feedbackTimer.Tick -= OnFeedbackTick;
        _collapseTimer.Tick -= OnCollapseTick;
        _inputRegionTimer.Tick -= OnInputRegionTimerTick;
        SizeChanged -= OnWindowSizeChanged;
        _view.CommandRequested -= OnCommandRequested;
        _view.OpenMusicRequested -= OnOpenMusicRequested;
        _view.LayoutRequested -= OnViewLayoutRequested;
        _view.QueueRequested -= OnQueueRequested;
        _view.ShellAnimationCompleted -= OnShellAnimationCompleted;
        _view.InputBoundsChanged -= OnInputBoundsChanged;
        _view.MovingChanged -= OnMovingChanged;
        _view.PillClicked -= OnPillClicked;
        _view.PointerOverChanged -= OnPointerOverChanged;
        PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
        SpotifyNowPlaying.CurrentChanged -= OnCurrentChanged;
        SpotifyNowPlaying.Feedback -= OnServiceFeedback;
        Loaded -= OnLoaded;
        IsVisibleChanged -= OnVisibleChanged;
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

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

    [LibraryImport("gdi32.dll")]
    private static partial int CombineRgn(nint destination, nint sourceA, nint sourceB, int mode);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(nint hwnd, nint region, int redraw);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint obj);
}
