using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Voidstrap.Enums;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Persistable;
using Voidstrap.Platform.Linux;

namespace Voidstrap.UI.Elements.Overlay;

public sealed partial class SessionDock
{
    private const double MusicGap = 8;
    private const double MusicStageHeight = 520;
    private const double MusicExpandedRoom = 200;
    private const int MusicHoverDelay = 90;
    private const int MusicTicksPerRead = 2;

    private readonly DispatcherTimer _musicTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _musicHover = new(DispatcherPriority.Input);
    private readonly DispatcherTimer _musicFeedbackTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _musicShapeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    private MusicIslandView? _musicView;
    private Border? _musicStage;
    private Popup? _musicPopup;
    private Thickness _musicBalance;
    private Window? _musicWindow;
    private MusicPlaybackSnapshot? _musicTrack;
    private bool _musicReady;
    private bool _musicReading;
    private bool _musicShown;
    private bool _musicExpanded;
    private bool _musicHidden;
    private bool _musicHasFeedback;
    private int _musicTicks;
    private int _musicQueueVersion;

    public bool ShowsMusicPlayer => IsOpen && _musicShown;

    private static bool MusicPlayerWanted => App.Settings.Prop.SessionDockSpotify && !Voidstrap.Utility.Platform.IsMacOS;

    private bool MusicPlayerCovered =>
        _screenDragDimOverride
        || _launchingDeckGame
        || _deckJoinDialog != null
        || PopoutOpen
        || _panels.Values.Any(static panel => panel.IsRequested);

    public void RefreshMusicPlayer()
    {
        if (_closed)
            return;
        bool wanted = _opened && MusicPlayerWanted;
        if (wanted && !_musicTimer.IsEnabled)
            StartMusicPlayer();
        else if (!wanted && _musicTimer.IsEnabled)
            StopMusicPlayer();
        UpdateMusicVisibility();
        MusicIslandOverlayWindow.SyncWithDock();
    }

    public void ApplyMusicSettings()
    {
        if (_closed || _musicView == null)
            return;
        ConfigureMusicView();
        UpdateMusicVisibility();
        if (!_musicShown)
            return;
        PlaceMusicPlayer();
        ResizeMusicShell(animate: false);
    }

    public bool ToggleMusicPlayer()
    {
        if (!_opened || !MusicPlayerWanted)
            return false;
        _musicHidden = false;
        UpdateMusicVisibility();
        if (!_musicShown)
            return false;
        _musicHover.Stop();
        SetMusicExpanded(!_musicExpanded);
        return true;
    }

    public bool HideMusicPlayer()
    {
        if (!_musicShown)
            return false;
        _musicHidden = true;
        UpdateMusicVisibility();
        return true;
    }

    private void StartMusicPlayer()
    {
        _musicHidden = false;
        _musicReady = false;
        _musicTicks = 0;
        SpotifyNowPlaying.CurrentChanged += OnMusicTrackChanged;
        SpotifyNowPlaying.Feedback += OnMusicFeedback;
        _musicTimer.Tick += OnMusicTick;
        _musicTimer.Start();
        _ = PortableOverlay.RunAsync(this, ReadMusicAsync);
    }

    private void StopMusicPlayer()
    {
        _musicTimer.Stop();
        _musicTimer.Tick -= OnMusicTick;
        SpotifyNowPlaying.CurrentChanged -= OnMusicTrackChanged;
        SpotifyNowPlaying.Feedback -= OnMusicFeedback;
        _musicReady = false;
        _musicTrack = null;
    }

    private void OnMusicTick(object? sender, EventArgs e)
    {
        UpdateMusicVisibility();
        if (_musicShown)
            _musicView?.RefreshFromState();
        if (++_musicTicks % MusicTicksPerRead == 0)
            _ = PortableOverlay.RunAsync(this, ReadMusicAsync);
    }

    private async Task ReadMusicAsync()
    {
        const string LOG_IDENT = "SessionDock::ReadMusicAsync";
        if (_musicReading)
            return;
        _musicReading = true;
        try
        {
            MusicPlaybackSnapshot? track = await SpotifyNowPlaying.RefreshAsync(_musicTrack?.Title);
            if (_closed || !_musicTimer.IsEnabled)
                return;
            _musicReady = true;
            ShowMusicTrack(track);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The current song could not be read: " + ex.GetType().Name);
        }
        finally
        {
            _musicReading = false;
        }
    }

    private void OnMusicTrackChanged(MusicPlaybackSnapshot? track)
    {
        if (!_closed && _musicReady)
            ShowMusicTrack(track);
    }

    private void ShowMusicTrack(MusicPlaybackSnapshot? track)
    {
        MusicPlaybackSnapshot? previous = _musicTrack;
        _musicTrack = track;
        bool songChanged = previous != null && track != null && (previous.Title != track.Title || previous.Artist != track.Artist);
        bool layoutChanged = _musicShown && track != null && _musicView?.SetTrack(track) == true;
        if (songChanged)
        {
            ClearMusicFeedback();
            _musicView?.ReloadQueue();
        }
        if (layoutChanged)
            ResizeMusicShell(animate: false);
        UpdateMusicVisibility();
    }

    private void UpdateMusicVisibility()
    {
        MusicPlaybackSnapshot? track = _musicTrack;
        bool show =
            _opened
            && !_closed
            && !_deckOpening
            && _musicReady
            && !_musicHidden
            && MusicPlayerWanted
            && track != null
            && !string.IsNullOrWhiteSpace(track.Title)
            && SpotifyNowPlaying.IsLive(track)
            && (track.Playing || App.Settings.Prop.MusicIsland.ShowWhenPaused)
            && !MusicPlayerCovered;
        if (show == _musicShown)
            return;
        _musicShown = show;
        if (show)
            PresentMusicPlayer(track!);
        else
            WithdrawMusicPlayer();
        MusicIslandOverlayWindow.SyncWithDock();
    }

    private void PresentMusicPlayer(MusicPlaybackSnapshot track)
    {
        MusicIslandView view = EnsureMusicView();
        ConfigureMusicView();
        view.SetTrack(track);
        view.Appear();
        PlaceMusicPlayer();
        if (_musicPopup != null)
        {
            _musicPopup.IsOpen = true;
            RaiseMusicPlayer();
        }
        ResizeMusicShell(animate: false);
        QueueMusicShape();
    }

    private void WithdrawMusicPlayer()
    {
        _musicHover.Stop();
        _musicQueueVersion++;
        ClearMusicFeedback();
        _musicExpanded = false;
        if (_musicView != null)
        {
            _musicView.SetExpanded(false);
            _musicView.Leave(animate: false);
        }
        if (_musicPopup != null)
            _musicPopup.IsOpen = false;
        if (_musicWindow is { IsVisible: true })
            _musicWindow.Hide();
    }

    private MusicIslandView EnsureMusicView()
    {
        if (_musicView != null)
            return _musicView;
        MusicIslandView view = new();
        view.CommandRequested += OnMusicCommand;
        view.OpenMusicRequested += OnMusicOpenRequested;
        view.LayoutRequested += OnMusicLayoutRequested;
        view.QueueRequested += OnMusicQueueRequested;
        view.ShellAnimationCompleted += QueueMusicShape;
        view.InputBoundsChanged += QueueMusicShape;
        view.MovingChanged += QueueMusicShape;
        view.PillClicked += OnMusicPillClicked;
        view.PointerOverChanged += OnMusicPointerOverChanged;
        view.PreviewMouseLeftButtonDown += OnMusicMouseDown;
        _musicHover.Tick += OnMusicHoverTick;
        _musicFeedbackTimer.Tick += OnMusicFeedbackTick;
        _musicShapeTimer.Tick += OnMusicShapeTick;
        _musicView = view;
        _musicStage = new Border { Child = view };
        LocationChanged += OnMusicDockMoved;
        DeckHost.SizeChanged += OnMusicDeckResized;
        if (!PortableOverlay.Active)
        {
            _musicPopup = new Popup
            {
                PlacementTarget = DockSurface,
                Placement = PlacementMode.Relative,
                AllowsTransparency = true,
                Focusable = false,
                StaysOpen = true,
                Child = _musicStage,
            };
            return view;
        }
        _musicWindow = new Window
        {
            Title = "Voidstrap dock music",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            UseLayoutRounding = true,
            FontFamily = FontFamily,
            Content = _musicStage,
        };
        PortableOverlay.Prepare(_musicWindow);
        _musicWindow.PreviewKeyDown += OnDockKey;
        return view;
    }

    private void ConfigureMusicView()
    {
        if (_musicView == null || _musicStage == null)
            return;
        MusicIslandSettings settings = App.Settings.Prop.MusicIsland.Copy();
        settings.Normalize();
        settings.Style = MusicIslandStyle.Capsule;
        if (VisualSide != OverlayDockSide.None)
            settings.ButtonSide = VisualSide == OverlayDockSide.Left ? MusicIslandButtonSide.Right : MusicIslandButtonSide.Left;
        _musicView.ApplySettings(settings, interactive: true, musicAvailable: true);
        _musicView.SetEnvelopeTopAligned(VisualSide != OverlayDockSide.None || _appliedTopEdge);
        double balance = VisualSide == OverlayDockSide.None ? MusicIslandView.ButtonSpace * MusicScale : 0;
        _musicBalance = settings.ButtonSide == MusicIslandButtonSide.Right ? new Thickness(balance, 0, 0, 0) : new Thickness(0, 0, balance, 0);
    }

    private static double MusicScale => MusicIslandView.ResolveScale(App.Settings.Prop.MusicIsland);

    private Rect MeasureMusicBody()
    {
        MusicIslandView view = _musicView!;
        double scale = MusicScale;
        double width = Math.Ceiling(view.AssemblyLayoutWidth * scale) + _musicBalance.Left + _musicBalance.Right;
        Rect deck = DeckHost.TransformToAncestor(DockSurface).TransformBounds(new Rect(DeckHost.RenderSize));
        DpiScale dpi = PortableOverlay.Scale(this);
        RobloxWindowRect game = RobloxWindowTracker.Current;
        double gameWidth = game.Valid ? game.Width / dpi.DpiScaleX : Math.Max(ActualWidth, 800);
        double gameHeight = game.Valid ? game.Height / dpi.DpiScaleY : Math.Max(ActualHeight, 600);
        double full = Math.Ceiling(MusicStageHeight * scale);
        if (VisualSide != OverlayDockSide.None)
        {
            double top = Math.Max(0, (ActualHeight - view.TargetCompactShellHeight * scale) / 2);
            double height = Math.Max(1, Math.Min(full, ActualHeight - top - MusicGap));
            double sideRoom = gameWidth - (VisualSide == OverlayDockSide.Left ? deck.Right : ActualWidth - deck.Left) - MusicGap;
            double overlap = Math.Clamp(width - sideRoom, 0, deck.Width);
            double left = VisualSide == OverlayDockSide.Left ? deck.Right + MusicGap - overlap : deck.Left - MusicGap - width + overlap;
            return new Rect(left, top, width, height);
        }
        double room = gameHeight - (_appliedTopEdge ? deck.Bottom : ActualHeight - deck.Top) - MusicGap;
        double shift = Math.Clamp(MusicExpandedRoom * scale - room, 0, deck.Height);
        double stageHeight = Math.Max(1, Math.Min(full, room + shift));
        double stageLeft = (ActualWidth - width) / 2;
        return new Rect(stageLeft, _appliedTopEdge ? deck.Bottom + MusicGap - shift : deck.Top - MusicGap + shift - stageHeight, width, stageHeight);
    }

    private Thickness MeasurePullRoom(Rect body)
    {
        const double room = MusicIslandView.PullRoom;
        RobloxWindowRect game = RobloxWindowTracker.Current;
        double gameHeight = game.Valid ? game.Height / PortableOverlay.Scale(this).DpiScaleY : Math.Max(ActualHeight, 600);
        double gameTop = VisualSide == OverlayDockSide.None && !_appliedTopEdge ? ActualHeight - gameHeight : 0;
        return new Thickness(room, Math.Clamp(body.Top - gameTop, 0, room), room, Math.Clamp(gameTop + gameHeight - body.Bottom, 0, room));
    }

    private void PlaceMusicPlayer()
    {
        if (_musicStage == null || !IsVisible)
            return;
        Rect stage = MeasureMusicBody();
        Thickness room = MeasurePullRoom(stage);
        stage = new Rect(stage.X - room.Left, stage.Y - room.Top, stage.Width + room.Left + room.Right, stage.Height + room.Top + room.Bottom);
        _musicStage.Padding = new Thickness(room.Left + _musicBalance.Left, room.Top, room.Right + _musicBalance.Right, room.Bottom);
        _musicStage.Width = stage.Width;
        _musicStage.Height = stage.Height;
        if (_musicPopup != null)
        {
            if (_musicPopup.IsOpen && _musicPopup.HorizontalOffset == stage.X)
                _musicPopup.HorizontalOffset = stage.X + 1;
            _musicPopup.VerticalOffset = stage.Y;
            _musicPopup.HorizontalOffset = stage.X;
            return;
        }
        double left = Left;
        double top = Top;
        if (LinuxWindowInterop.TryGetWindowGeometry(PortableOverlay.Handle(this), out int nativeLeft, out int nativeTop, out _, out _))
        {
            left = nativeLeft;
            top = nativeTop;
        }
        PortableOverlay.Place(_musicWindow!, left + stage.X, top + stage.Y, stage.Width, stage.Height);
        if (!LinuxOverlayCutout.TryClip(_musicWindow!, null))
            LinuxWindowInterop.TryClearShape(PortableOverlay.Handle(_musicWindow!));
        QueueMusicShape();
    }

    private void RaiseMusicPlayer()
    {
        if (!_musicShown)
            return;
        RaiseDockWindow(_musicWindow);
        if (_musicPopup is { IsOpen: true } && PresentationSource.FromVisual(_musicStage!) is HwndSource source)
            SetWindowPos(source.Handle, HwndTopmost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    private void OnMusicDockMoved(object? sender, EventArgs e) => FollowDockWithMusic();

    private void OnMusicDeckResized(object sender, SizeChangedEventArgs e) => FollowDockWithMusic();

    private void FollowDockWithMusic()
    {
        if (!_musicShown)
            return;
        ConfigureMusicView();
        PlaceMusicPlayer();
        ResizeMusicShell(animate: false);
    }

    private void SetMusicExpanded(bool expanded)
    {
        if (!_musicShown || _musicView == null || _musicExpanded == expanded)
            return;
        _musicExpanded = expanded;
        if (expanded)
            ClearMusicFeedback();
        else
            _musicQueueVersion++;
        double from = _musicView.DisplayedShellHeight;
        _musicView.SetExpanded(expanded);
        ResizeMusicShell(animate: true, from);
    }

    private void ResizeMusicShell(bool animate, double? from = null)
    {
        if (!_musicShown || _musicView is not { } view || _musicStage == null)
            return;
        double start = from ?? view.DisplayedShellHeight;
        double target = view.TargetCompactShellHeight;
        if (_musicExpanded)
        {
            double available = (_musicStage.Height - _musicStage.Padding.Top - _musicStage.Padding.Bottom) / MusicScale;
            view.PrepareExpandedLayoutMeasure();
            view.SetConstrained(false);
            _musicStage.UpdateLayout();
            if (view.DesiredShellHeight >= available - 0.5)
            {
                view.SetConstrained(true);
                _musicStage.UpdateLayout();
            }
            target = Math.Min(Math.Max(target, view.DesiredShellHeight), available);
        }
        view.AnimateShellHeight(start, target, animate);
        QueueMusicShape();
    }

    private void OnMusicPointerOverChanged()
    {
        _musicHover.Stop();
        bool over = _musicView?.IsPointerOver == true;
        if (over == _musicExpanded || over && !App.Settings.Prop.MusicIsland.HoverExpand)
            return;
        _musicHover.Interval = TimeSpan.FromMilliseconds(over ? MusicHoverDelay : Math.Clamp(App.Settings.Prop.MusicIsland.CollapseDelay, 0, 1000));
        _musicHover.Start();
    }

    private void OnMusicHoverTick(object? sender, EventArgs e)
    {
        _musicHover.Stop();
        if (_musicView != null)
            SetMusicExpanded(_musicView.IsPointerOver);
    }

    private void OnMusicMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_musicView is not { } view || e.OriginalSource is not DependencyObject source)
            return;
        if (view.IsVolumeOpen && !view.IsVolumeTarget(source))
            view.CloseVolume();
    }

    private void OnMusicPillClicked()
    {
        if (_musicExpanded)
            return;
        _musicHover.Stop();
        SetMusicExpanded(true);
    }

    private void OnMusicLayoutRequested()
    {
        if (_musicExpanded)
            ResizeMusicShell(animate: true);
    }

    private void OnMusicCommand(MusicCommand command, double? value) =>
        _ = PortableOverlay.RunAsync(this, () => MusicIslandCommands.RunAsync(command, value));

    private void OnMusicOpenRequested() => OpenAction("music");

    private void OnMusicQueueRequested() => _ = PortableOverlay.RunAsync(this, LoadMusicQueueAsync);

    private async Task LoadMusicQueueAsync()
    {
        const string LOG_IDENT = "SessionDock::LoadMusicQueueAsync";
        int version = ++_musicQueueVersion;
        IReadOnlyList<MusicQueueEntry>? entries = null;
        try
        {
            entries = await SpotifyNowPlaying.GetUpNextAsync();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The music queue could not be read: " + ex.GetType().Name);
        }
        if (!_closed && version == _musicQueueVersion)
            _musicView?.SetQueue(entries);
    }

    private void OnMusicFeedback(MusicFeedback feedback)
    {
        if (_closed || !_musicShown || _musicExpanded || !MusicIslandCommands.ShowsFeedback(feedback))
            return;
        _musicHasFeedback = true;
        _musicView?.SetFeedback(feedback);
        _musicFeedbackTimer.Stop();
        _musicFeedbackTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(App.Settings.Prop.MusicIsland.FeedbackSeconds, 1, 10));
        _musicFeedbackTimer.Start();
    }

    private void OnMusicFeedbackTick(object? sender, EventArgs e) => ClearMusicFeedback();

    private void ClearMusicFeedback()
    {
        _musicFeedbackTimer.Stop();
        if (!_musicHasFeedback)
            return;
        _musicHasFeedback = false;
        _musicView?.SetFeedback(null);
    }

    private void QueueMusicShape()
    {
        if (_musicWindow != null && _musicShown && !_musicShapeTimer.IsEnabled)
            _musicShapeTimer.Start();
    }

    private void OnMusicShapeTick(object? sender, EventArgs e)
    {
        _musicShapeTimer.Stop();
        if (_closed || !_musicShown || _musicWindow is not { IsVisible: true } window || _musicView == null || _musicStage == null)
            return;
        GeneralTransform toStage = _musicView.TransformToAncestor(_musicStage);
        List<(int X, int Y, int Width, int Height)> areas = [];
        foreach (Rect bounds in _musicView.GetVisibleInputBounds())
        {
            Rect area = toStage.TransformBounds(bounds);
            areas.Add(((int)Math.Floor(area.X), (int)Math.Floor(area.Y), (int)Math.Ceiling(area.Width) + 1, (int)Math.Ceiling(area.Height) + 1));
        }
        if (areas.Count > 0)
            LinuxWindowInterop.TrySetInputRectangles(PortableOverlay.Handle(window), areas);
    }

    private void CloseMusicPlayer()
    {
        if (_musicTimer.IsEnabled)
            StopMusicPlayer();
        _musicShown = false;
        _musicHover.Stop();
        _musicFeedbackTimer.Stop();
        _musicShapeTimer.Stop();
        if (_musicView is not { } view)
            return;
        LocationChanged -= OnMusicDockMoved;
        DeckHost.SizeChanged -= OnMusicDeckResized;
        _musicHover.Tick -= OnMusicHoverTick;
        _musicFeedbackTimer.Tick -= OnMusicFeedbackTick;
        _musicShapeTimer.Tick -= OnMusicShapeTick;
        view.CommandRequested -= OnMusicCommand;
        view.OpenMusicRequested -= OnMusicOpenRequested;
        view.LayoutRequested -= OnMusicLayoutRequested;
        view.QueueRequested -= OnMusicQueueRequested;
        view.ShellAnimationCompleted -= QueueMusicShape;
        view.InputBoundsChanged -= QueueMusicShape;
        view.MovingChanged -= QueueMusicShape;
        view.PillClicked -= OnMusicPillClicked;
        view.PointerOverChanged -= OnMusicPointerOverChanged;
        view.PreviewMouseLeftButtonDown -= OnMusicMouseDown;
        view.Release();
        _musicView = null;
        if (_musicPopup != null)
        {
            _musicPopup.IsOpen = false;
            _musicPopup.Child = null;
            _musicPopup = null;
        }
        if (_musicWindow != null)
        {
            PortableOverlay.Release(_musicWindow);
            _musicWindow.PreviewKeyDown -= OnDockKey;
            _musicWindow.Content = null;
            try
            {
                _musicWindow.Close();
            }
            catch (InvalidOperationException) { }
            _musicWindow = null;
        }
        _musicStage = null;
    }
}
