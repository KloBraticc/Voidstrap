using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Enums;
using Voidstrap.Extensions;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Clipper;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Entities;
using Voidstrap.Models.Persistable;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock : Window
{
    private const double DockHeight = 62;
    private const double PopoutHeight = 388;
    private const double PopoutGap = 12;
    private static readonly double DimmerOpacity = Voidstrap.Utility.Platform.IsWindows ? 0.45 : 0.22;
    private const int GwlExStyle = -20;
    private const nint WsExToolWindow = 0x80;
    private const nint WsExNoActivate = 0x08000000;
    private const double DimmerFadeMs = 190;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly IntPtr HwndTopmost = new(-1);
    private readonly ActivityWatcher _activity;
    private readonly Dictionary<string, SessionPanelWindow> _panels = new();
    private readonly Action<string> _action;
    private readonly DispatcherTimer _clock;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly IDisposable _trackerLease;
    private RobloxOverlayAnchor? _anchor;
    private DispatcherTimer? _dimmerFade;
    private SessionDimmer? _dimmer;
    private double _dimmerAlpha;
    private double _dimmerFrom;
    private long _dimmerFadeStarted;
    private readonly TranslateTransform _linuxDimmerFade = new();
    private int _linuxDimmerGeneration;
    private ActivityData? _data;
    private DateTimeOffset? _serverStarted;
    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private string _location = Strings.OverlayDiagnostics_Unavailable;
    private string _players = string.Empty;
    private string _serverType = string.Empty;
    private bool _opened;
    private bool _closed;
    private bool _fitWidthQueued;
    private bool _disposed;
    private double _dimmerTarget;
    private static readonly TimeSpan FriendsInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMilliseconds(2400);
    private static readonly AnimationTimeline RingGrow = Frozen(
        new DoubleAnimation(1, 2.6, TimeSpan.FromMilliseconds(900))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        }
    );
    private static readonly AnimationTimeline RingFade = Frozen(
        new DoubleAnimation(0.45, 0, TimeSpan.FromMilliseconds(900))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        }
    );
    private static readonly AnimationTimeline DotBeat = Frozen(CreateDotBeat());
    private DispatcherTimer? _heartbeat;

    private static readonly TimeSpan EntranceLength = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ExitLength = TimeSpan.FromMilliseconds(220);

    private const double MaxDockWidth = 1180;
    private int _availableWidth;
    private int _availableDepth;
    private OverlayDockSide? _appliedSide;
    private bool _appliedTopEdge;
    private const double SidePopoutWidth = 900;
    private DoubleAnimation? _dockTransition;
    private AnimationClock? _dockTransitionClock;
    private static readonly TimeSpan FocusLossGrace = TimeSpan.FromMilliseconds(160);
    private DispatcherTimer? _focusLoss;
    private bool _pickerSuspended;
    private bool _activateOnSettle;
    private bool _popoutOnSettle;
    private bool _pinnedRestored;
    private bool _prewarming;
    private bool _prewarmLogged;
    private int _prewarmIndex;
    private DispatcherTimer? _prewarmTimer;
    private static readonly TimeSpan PrewarmStartDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PrewarmSpacing = TimeSpan.FromMilliseconds(500);

    private bool _fitAnchorPending;
    public static SessionDock? ActiveInstance { get; private set; }
    private bool _screenDragDimOverride;
    private static readonly string[] PrewarmActions =
    {
        "browser",
        "games",
        "chat",
        "layout",
        "adjustments",
        "details",
        "history",
        "music",
        "clips",
    };
    private bool _profileLoaded;
    private bool _profileLoading;

    private enum PopoutView
    {
        Server,
        Profile,
        Robux,
    }

    private sealed record RobuxPurchaseRow(string Name, string Subtitle, string AmountText, string? ImageUrl);

    private PopoutView _popoutView = PopoutView.Server;
    private long _selfUserId;
    private DispatcherTimer? _robuxTimer;
    private bool _robuxRefreshing;
    private bool _robuxPurchasesLoading;
    private (long UniverseId, long PlaceId) _robuxPurchasesCacheKey;
    private DateTime _robuxPurchasesUtc = DateTime.MinValue;
    private IReadOnlyList<RobloxPurchase>? _robuxPurchasesCache;
    private RobloxProfileInfo? _profileInfo;
    private DateTime _profileInfoUtc = DateTime.MinValue;
    private bool _profileInfoLoading;
    private bool _restoringPinned;
    private static readonly Dictionary<string, string> PanelActions = new(StringComparer.Ordinal)
    {
        ["server"] = "details",
        ["notifications"] = "adjustments",
        ["layout"] = "layout",
        ["browser"] = "browser",
        ["games"] = "games",
        ["chat"] = "chat",
        ["history"] = "history",
        ["music"] = "music",
        ["reviews"] = "reviews",
        ["web"] = "web",
        ["clips"] = "clips",
        ["keybindings"] = "keybindings",
    };
    private bool _resumeOnFocus;
    private bool _resumePopout;
    private bool _resumeQueued;
    private bool _showingDockWindow;
    private bool _tookPointer;
    private bool _resumePointer;
    private IntPtr _gameWindow;

    // Without a game window the Linux tracker reports the whole screen, which kept the dock on the desktop after Roblox closed
    private bool GameWindowClosed =>
        Voidstrap.Utility.Platform.UsesLinuxHost && _gameWindow != IntPtr.Zero && RobloxWindowTracker.Current.Hwnd == IntPtr.Zero;
    private Window? _popout;
    private IntPtr _popoutHandle;
    private Window? _islandWindow;
    private long _bannerUniverse;
    private DateTime _friendsLoadedUtc = DateTime.MinValue;
    private bool _friendsRefreshing;
    internal const string HubKey = "hub";
    private string _friendsJobId = string.Empty;
    private bool _friendsLoading;
    private CancellationTokenSource? _refreshCts;
    private Task? _refreshTask;

    public SessionDock(ActivityWatcher activity, Action<string> action, ServerMatchmaker? matchmaker)
    {
        ActiveInstance = this;
        _lifetimeToken = _lifetime.Token;
        _activity = activity;
        _action = action;
        _gameMatchmaker = matchmaker;
        Voidstrap.UI.CornerStyle.SetKeep(this, true);
        InitializeComponent();
        PortableOverlay.Prepare(this);
        PreviewKeyDown += OnDockKey;
        // The browser is built on Edge WebView2, which only exists on Windows
        if (!Voidstrap.Utility.Platform.IsWindows)
            WebButton.Visibility = Visibility.Collapsed;
        ClipsButton.Visibility = ClipperService.Enabled ? Visibility.Visible : Visibility.Collapsed;
        InitializeDockActionLayout();
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            UseImmediateDockFeedback();
        ApplyQuickToggleVisibility();
        ClipperService.StateChanged += OnClipperStateChanged;
        FitWidth();
        DetachServerPanel();
        _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += OnClock;
        SourceInitialized += OnSourceInitialized;
        Loaded += OnDockLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        LocationChanged += OnDockMoved;
        if (Voidstrap.Utility.Platform.IsWindows)
            DpiChanged += OnDockDpiChanged;
        Pill.SizeChanged += OnPillSizeChanged;
        ProfileCard.SizeChanged += OnPillSizeChanged;
        GameCard.SizeChanged += OnPillSizeChanged;
        ActionButtons.SizeChanged += OnPillSizeChanged;
        TrailingButtons.SizeChanged += OnPillSizeChanged;
        RobloxWindowTracker.Changed += OnTrackerChanged;
        _trackerLease = RobloxWindowTracker.Acquire();
    }

    private void OnClipperStateChanged()
    {
        if (_closed || Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(new Action(UpdateClipperVisibility));
    }

    public void UpdateClipperVisibility()
    {
        if (_closed)
            return;
        RefreshDockActionVisibilityLive("clips");
        if (!ClipperService.Enabled && _panels.TryGetValue("clips", out SessionPanelWindow? panel) && !panel.IsClosed)
        {
            panel.Close();
        }
    }

    private void OnDockKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        System.Windows.Input.Key key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        uint modifiers = 0;
        System.Windows.Input.ModifierKeys held = System.Windows.Input.Keyboard.Modifiers;
        if (held.HasFlag(System.Windows.Input.ModifierKeys.Control)) modifiers |= OverlayShortcut.Control;
        if (held.HasFlag(System.Windows.Input.ModifierKeys.Alt)) modifiers |= OverlayShortcut.Alt;
        if (held.HasFlag(System.Windows.Input.ModifierKeys.Shift)) modifiers |= OverlayShortcut.Shift;
        if (held.HasFlag(System.Windows.Input.ModifierKeys.Windows)) modifiers |= OverlayShortcut.Windows;

        uint virtualKey = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
        foreach (KeyValuePair<string, OverlayShortcut> binding in App.Settings.Prop.SessionKeybindings ?? [])
        {
            if (binding.Value.Key == virtualKey && binding.Value.Modifiers == modifiers)
            {
                e.Handled = true;
                RunCatalogKeybinding(binding.Key);
                return;
            }
        }

        if (key == System.Windows.Input.Key.Escape && modifiers == 0)
        {
            e.Handled = true;
            CloseDock();
        }
    }

    public static bool IsMusicCatalogKeybinding(string command) =>
        command is "Previous track"
            or "Play / pause"
            or "Next track"
            or "Seek backward"
            or "Seek forward"
            or "Volume down"
            or "Volume up"
            or "Mute";

    public static bool TryRunGlobalCatalogKeybinding(string command)
    {
        switch (command)
        {
            case "Previous track":
                _ = SpotifyNowPlaying.SkipAsync(false);
                return true;
            case "Play / pause":
                _ = SpotifyNowPlaying.ToggleAsync();
                return true;
            case "Next track":
                _ = SpotifyNowPlaying.SkipAsync(true);
                return true;
            case "Seek backward":
                _ = SpotifyNowPlaying.SeekRelativeAsync(TimeSpan.FromSeconds(-10));
                return true;
            case "Seek forward":
                _ = SpotifyNowPlaying.SeekRelativeAsync(TimeSpan.FromSeconds(10));
                return true;
            case "Volume down":
                _ = SpotifyNowPlaying.ChangeVolumeAsync(-0.05);
                return true;
            case "Volume up":
                _ = SpotifyNowPlaying.ChangeVolumeAsync(0.05);
                return true;
            case "Mute":
                _ = SpotifyNowPlaying.ToggleMuteAsync();
                return true;
            default:
                return false;
        }
    }

    public void RunCatalogKeybinding(string command)
    {
        switch (command)
        {
            case "Chat with friends": OpenAction("chat"); break;
            case "Server browser": OpenAction("browser"); break;
            case "Games": OpenAction("games"); break;
            case "Game history": OpenAction("history"); break;
            case "Music": OpenAction("music"); break;
            case "Server details": OpenAction("details"); break;
            case "Community reviews": OpenAction("reviews"); break;
            case "Browser": OpenAction("web"); break;
            case "Copy invite": OpenAction("invite"); break;
            case "Server location": RunQuickToggle("quick:location"); break;
            case "Clock": RunQuickToggle("quick:clock"); break;
            case "Crosshair": RunQuickToggle("quick:crosshair"); break;
            case "Keystrokes": RunQuickToggle("quick:keystrokes"); break;
            case "Music island": RunQuickToggle("quick:music"); break;
            case "Previous track": _ = SpotifyNowPlaying.SkipAsync(false); break;
            case "Play / pause": _ = SpotifyNowPlaying.ToggleAsync(); break;
            case "Next track": _ = SpotifyNowPlaying.SkipAsync(true); break;
            case "Seek backward": _ = SpotifyNowPlaying.SeekRelativeAsync(TimeSpan.FromSeconds(-10)); break;
            case "Seek forward": _ = SpotifyNowPlaying.SeekRelativeAsync(TimeSpan.FromSeconds(10)); break;
            case "Volume down": _ = SpotifyNowPlaying.ChangeVolumeAsync(-0.05); break;
            case "Volume up": _ = SpotifyNowPlaying.ChangeVolumeAsync(0.05); break;
            case "Mute": _ = SpotifyNowPlaying.ToggleMuteAsync(); break;
            case "Expand / collapse island":
                if (_nowPlaying != null)
                    MorphIsland(!_islandExpanded);
                break;
            case "Close / hide island":
                if (Voidstrap.Utility.Platform.UsesLinuxHost)
                    _islandWindow?.Hide();
                else
                    NowPlayingPopup.IsOpen = false;
                break;
        }
    }

    public bool IsOpen => _opened && !_closed;

    private bool IsNowPlayingOpen => Voidstrap.Utility.Platform.UsesLinuxHost ? _islandWindow is { IsVisible: true } : NowPlayingPopup.IsOpen;

    private Window IslandRenderHost => _islandWindow ?? this;

    public bool ShowsNowPlaying => IsOpen && IsNowPlayingOpen;

    // Set as soon as closing starts, showing or hiding a closing window throws
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!e.Cancel)
            _closed = true;
    }

    public void ToggleFromHotkey()
    {
        if (!_closed && App.Settings.Prop.SessionDockEnabled)
            Toggle();
    }

    public void OpenForCatalogAction()
    {
        if (_closed || _opened || _showingDockWindow || _pickerSuspended)
            return;
        if (!App.Settings.Prop.SessionDockEnabled || !_activity.InGame)
            return;
        RobloxWindowTracker.Refresh();
        if (!RobloxWindowTracker.IsRobloxForeground())
            return;
        Open();
    }

    public void SetGame(ActivityData data, string name, BitmapSource? image)
    {
        if (_closed)
            return;
        ActivityData? previous = _data;
        bool changed = !ReferenceEquals(previous, data);
        if (previous?.PlaceId != data.PlaceId)
        {
            _bannerUniverse = 0;
            SetServerBanner(null);
        }
        _data = data;
        GameTitle.Text = string.IsNullOrWhiteSpace(name) ? "Roblox" : name;
        if (!ReferenceEquals(GamePicture.Source, image))
            GamePicture.Source = image;
        GamePicture.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        if (_bannerUniverse == 0 && image != null && PopoutOpen && _popoutView == PopoutView.Server)
            SetServerBanner(image);
        SetDeckGame(data, GameTitle.Text, image);
        QueueFitWidth();
        if (!changed)
            return;
        if (
            previous != null
            && (previous.PlaceId != data.PlaceId || !string.Equals(previous.JobId, data.JobId, StringComparison.OrdinalIgnoreCase))
        )
            CloseServerPanels();
        _serverStarted = data.ServerStartedUtc;
        _location = Strings.OverlayDiagnostics_Unavailable;
        _players = string.Empty;
        _serverType = data.ServerType.ToConnectedString();
        _lastRefreshUtc = DateTime.MinValue;
        CancelRefresh();
        if (_opened)
            StartRefresh();
        UpdateReadout();
    }

    public void ShowTool(string key, string title, Func<Window> create)
    {
        if (_closed)
            return;
        if (!_panels.TryGetValue(key, out SessionPanelWindow? panel) || panel.IsClosed)
        {
            panel = new SessionPanelWindow(key, title, create());
            panel.Closed += OnPanelClosed;
            panel.DismissRequested += OnPanelDismissed;
            panel.HiddenByUser += UpdateActiveButtons;
            panel.IsVisibleChanged += OnDeckWindowVisibilityChanged;
            _panels[key] = panel;
        }
        if (_prewarming)
        {
            panel.Prepare();
            return;
        }
        // Panels brought back because they were pinned must not take the keyboard from the game
        panel.Present(true, !_restoringPinned);
        UpdateActiveButtons();
    }

    public void CloseTool(string key)
    {
        if (_panels.TryGetValue(key, out SessionPanelWindow? panel) && !panel.IsClosed)
            panel.Close();
    }

    private void CloseServerPanels()
    {
        // These panels describe one specific server, so they are stale after a teleport
        foreach (string key in new[] { "server", "browser", "reviews", HubKey })
        {
            if (_panels.TryGetValue(key, out SessionPanelWindow? panel))
                panel.Close();
        }
    }

    private void OnPanelClosed(object? sender, EventArgs e)
    {
        if (sender is not SessionPanelWindow panel)
            return;
        panel.Closed -= OnPanelClosed;
        panel.DismissRequested -= OnPanelDismissed;
        panel.HiddenByUser -= UpdateActiveButtons;
        panel.IsVisibleChanged -= OnDeckWindowVisibilityChanged;
        string? key = _panels.FirstOrDefault(pair => ReferenceEquals(pair.Value, panel)).Key;
        if (key != null)
            _panels.Remove(key);
        if (key == "web" && panel.IsPinned)
            _pinnedRestored = false;
        UpdateActiveButtons();
        RefreshDeckVisibility();
    }

    private void OnPanelDismissed(object? sender, EventArgs e) => CloseDock();

    private static string PanelKeyFor(string action) =>
        action switch
        {
            "details" => "server",
            "adjustments" => "notifications",
            _ => action,
        };

    // A dock button whose panel is open is filled with the accent colour, like a selected tab
    private readonly DispatcherTimer _nowPlayingTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };

    private SpotifyDesktopTrack? _nowPlaying;

    private string? _nowPlayingTitle;

    private bool _nowPlayingPolling;

    private readonly DispatcherTimer _islandClock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    private bool _islandExpanded;

    private bool _islandMeterStarted;

    private const double IslandExpandedWidth = 372;

    private const double IslandExpandedHeight = 172;

    private const double IslandCompactHeight = 37;

    private const double IslandExpandedRadius = 38;

    private const double IslandStageWidth = 480;
    private const double IslandStageHeight = 260;
    private const double IslandGap = 8;
    private Vector _islandDockTravel;

    private static readonly Duration IslandMorph = new(TimeSpan.FromMilliseconds(560));

    public void RefreshNowPlaying()
    {
        if (_closed)
            return;
        bool wanted = !Voidstrap.Utility.Platform.IsMacOS && _opened && App.Settings.Prop.SessionDockSpotify;
        if (wanted && !_nowPlayingTimer.IsEnabled)
        {
            _nowPlayingTimer.Tick -= OnNowPlayingTick;
            _nowPlayingTimer.Tick += OnNowPlayingTick;
            _nowPlayingTimer.Start();
            OnNowPlayingTick(null, EventArgs.Empty);
        }
        else if (!wanted && _nowPlayingTimer.IsEnabled)
        {
            _nowPlayingTimer.Stop();
            _nowPlayingTimer.Tick -= OnNowPlayingTick;
            _nowPlaying = null;
        }
        UpdateNowPlayingVisibility();
    }

    private async void OnNowPlayingTick(object? sender, EventArgs e) =>
        await PortableOverlay.RunAsync(this, RefreshNowPlayingAsync);

    private async Task RefreshNowPlayingAsync()
    {
        if (_nowPlayingPolling || _closed)
            return;
        _nowPlayingPolling = true;
        SpotifyDesktopTrack? track = await SpotifyNowPlaying.ReadAsync(_nowPlayingTitle);
        _nowPlayingPolling = false;
        if (_closed || !_nowPlayingTimer.IsEnabled)
            return;
        _nowPlaying = track;
        bool trackChanged = false;
        if (_nowPlaying != null)
        {
            trackChanged = _nowPlaying.Title != _nowPlayingTitle || _nowPlaying.Artist != NowPlayingArtist.Text;
            if (_nowPlaying.Title != _nowPlayingTitle)
            {
                NowPlayingCover.Source = null;
                NowPlayingCoverLarge.Source = null;
            }
            _nowPlayingTitle = _nowPlaying.Title;
            SetText(NowPlayingTitle, _nowPlaying.Title);
            SetText(NowPlayingArtist, _nowPlaying.Artist);
            NowPlayingArtist.Visibility = _nowPlaying.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            SetText(IslandTitle, _nowPlaying.Title);
            SetText(IslandArtist, _nowPlaying.Artist);
            if (_nowPlaying.Cover != null)
            {
                System.Windows.Media.Imaging.BitmapSource? cover = LoadNowPlayingCover(_nowPlaying.Cover);
                NowPlayingCover.Source = cover;
                NowPlayingCoverLarge.Source = cover;
            }
        }
        bool wasOpen = IsNowPlayingOpen;
        UpdateNowPlayingVisibility();
        if (_nowPlaying != null && IsNowPlayingOpen)
        {
            ApplyIslandPlayState();
            if (trackChanged && wasOpen && !_islandExpanded)
            {
                double compactWidth = CompactIslandWidth();
                AnimateIsland(NowPlayingIsland, WidthProperty, compactWidth);
                Wpf.Ui.Animations.RenderReady.Hold(IslandRenderHost, IslandMorph.TimeSpan);
                UpdateLinuxIslandInputShape(compactWidth);
            }
            UpdateIslandClock();
        }
    }

    private double CompactIslandWidth()
    {
        IslandCompact.Measure(new Size(double.PositiveInfinity, IslandCompactHeight));
        return Math.Ceiling(IslandCompact.DesiredSize.Width);
    }

    private static void AnimateIsland(IAnimatable element, DependencyProperty property, double to)
    {
        DoubleAnimation animation = new(to, IslandMorph) { EasingFunction = new Voidstrap.UI.SpringEase() };
        element.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void FadeIsland(UIElement element, double to, int milliseconds, int delay)
    {
        DoubleAnimation animation = new(to, new Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        element.BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private void MorphIsland(bool expand)
    {
        if (_closed)
            return;
        _islandExpanded = expand;
        RefreshDeckVisibility();
        if (expand)
            SizeIslandHoverArea();
        IslandHoverArea.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        MoveIslandToDeck(animate: !DockReducedMotion);
        double width = expand ? IslandExpandedWidth : CompactIslandWidth();
        double height = expand ? IslandExpandedHeight : IslandCompactHeight;
        double radius = expand ? IslandExpandedRadius : IslandCompactHeight / 2;
        AnimateIsland(NowPlayingIsland, WidthProperty, width);
        AnimateIsland(NowPlayingIsland, HeightProperty, height);
        AnimateIsland(IslandShape, System.Windows.Shapes.Rectangle.RadiusXProperty, radius);
        AnimateIsland(IslandShape, System.Windows.Shapes.Rectangle.RadiusYProperty, radius);
        Wpf.Ui.Animations.RenderReady.Hold(IslandRenderHost, IslandMorph.TimeSpan);
        UpdateLinuxIslandInputShape(expand ? null : width);
        if (expand)
        {
            IslandExpanded.Visibility = Visibility.Visible;
            IslandCompact.IsHitTestVisible = false;
            FadeIsland(IslandCompact, 0, 120, 0);
            FadeIsland(IslandExpanded, 1, 220, 120);
            UpdateIslandClock();
            _islandClock.Tick -= OnIslandClockTick;
            _islandClock.Tick += OnIslandClockTick;
            _islandClock.Start();
        }
        else
        {
            IslandCompact.IsHitTestVisible = true;
            FadeIsland(IslandExpanded, 0, 120, 0);
            FadeIsland(IslandCompact, 1, 200, 140);
            _islandClock.Stop();
            _islandClock.Tick -= OnIslandClockTick;
            if (_nowPlaying is { Playing: false })
                OnNowPlayingTick(null, EventArgs.Empty);
        }
    }

    private void ResetIsland()
    {
        _islandExpanded = false;
        RefreshDeckVisibility();
        IslandHoverArea.Visibility = Visibility.Collapsed;
        MoveIslandToDeck(animate: false);
        _islandClock.Stop();
        _islandClock.Tick -= OnIslandClockTick;
        if (_robuxTimer != null)
        {
            _robuxTimer.Stop();
            _robuxTimer.Tick -= OnRobuxTimerTick;
            _robuxTimer = null;
        }
        NowPlayingIsland.BeginAnimation(WidthProperty, null);
        NowPlayingIsland.BeginAnimation(HeightProperty, null);
        IslandShape.BeginAnimation(System.Windows.Shapes.Rectangle.RadiusXProperty, null);
        IslandShape.BeginAnimation(System.Windows.Shapes.Rectangle.RadiusYProperty, null);
        IslandCompact.BeginAnimation(OpacityProperty, null);
        IslandExpanded.BeginAnimation(OpacityProperty, null);
        NowPlayingIsland.Height = IslandCompactHeight;
        IslandShape.RadiusX = IslandCompactHeight / 2;
        IslandShape.RadiusY = IslandCompactHeight / 2;
        IslandCompact.Opacity = 1;
        IslandCompact.IsHitTestVisible = true;
        IslandExpanded.Opacity = 0;
        IslandExpanded.Visibility = Visibility.Collapsed;
        _islandPressAt = null;
        _islandDragging = false;
        IslandPull.BeginAnimation(TranslateTransform.XProperty, null);
        IslandPull.BeginAnimation(TranslateTransform.YProperty, null);
        IslandPull.X = 0;
        IslandPull.Y = 0;
        if (_islandMeterStarted && IslandStage.Resources["IslandMeter"] is Storyboard meter)
            meter.Stop(IslandStage);
        _islandMeterStarted = false;
        UpdateLinuxIslandInputShape();
    }

    private void IslandAppear()
    {
        ResetIsland();
        double compactWidth = CompactIslandWidth();
        NowPlayingIsland.Width = compactWidth;
        IslandScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.6, 1, IslandMorph) { EasingFunction = new Voidstrap.UI.SpringEase() });
        IslandScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 1, IslandMorph) { EasingFunction = new Voidstrap.UI.SpringEase() });
        NowPlayingIsland.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(180))));
        Wpf.Ui.Animations.RenderReady.Hold(IslandRenderHost, IslandMorph.TimeSpan);
        ApplyIslandPlayState();
        UpdateLinuxIslandInputShape(compactWidth);
    }

    private void ApplyIslandPlayState()
    {
        bool playing = _nowPlaying?.Playing == true;
        IslandToggleGlyph.Text = playing ? "\uE769" : "\uE768";
        if (IslandStage.Resources["IslandMeter"] is not Storyboard meter)
            return;
        if (!_islandMeterStarted)
        {
            meter.Begin(IslandStage, true);
            _islandMeterStarted = true;
        }
        if (playing)
            meter.Resume(IslandStage);
        else
            meter.Pause(IslandStage);
    }

    private void OnIslandClockTick(object? sender, EventArgs e) => UpdateIslandClock();

    private void UpdateIslandClock()
    {
        if (_nowPlaying == null)
            return;
        TimeSpan duration = _nowPlaying.Duration;
        TimeSpan position = _nowPlaying.PositionNow;
        IslandElapsed.Text = FormatIslandTime(position);
        IslandRemaining.Text = duration > TimeSpan.Zero ? FormatIslandTime(duration) : string.Empty;
        IslandProgress.ScaleX = duration > TimeSpan.Zero ? Math.Clamp(position.TotalMilliseconds / duration.TotalMilliseconds, 0, 1) : 0;
    }

    private static string FormatIslandTime(TimeSpan time) =>
        time.TotalHours >= 1
            ? ((int)time.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + time.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + time.Seconds.ToString("00", CultureInfo.InvariantCulture)
            : ((int)time.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + time.Seconds.ToString("00", CultureInfo.InvariantCulture);

    private void NowPlayingIsland_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_islandExpanded && _nowPlaying != null)
            MorphIsland(true);
    }

    private void IslandStage_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_islandExpanded && !_islandDragging)
            MorphIsland(false);
    }

    private async void IslandTransport_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_closed || sender is not FrameworkElement { Tag: string action })
            return;
        e.Handled = true;
        Task work = action switch
        {
            "previous" => SpotifyNowPlaying.SkipAsync(false),
            "next" => SpotifyNowPlaying.SkipAsync(true),
            _ => SpotifyNowPlaying.ToggleAsync(),
        };
        if (action == "toggle" && _nowPlaying != null)
        {
            _nowPlaying = _nowPlaying with { Playing = !_nowPlaying.Playing, Position = _nowPlaying.PositionNow, SampledAt = DateTime.UtcNow };
            ApplyIslandPlayState();
        }
        await work;
        await Task.Delay(350);
        if (!_closed)
            OnNowPlayingTick(null, EventArgs.Empty);
    }

    private void OnDockMoved(object? sender, EventArgs e)
    {
        if (IsNowPlayingOpen)
            UpdateNowPlayingVisibility(reposition: true);
    }

    private void OnDockDpiChanged(object? sender, DpiChangedEventArgs e) => QueueFitWidth();

    private void DeckHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsNowPlayingOpen)
            UpdateNowPlayingVisibility(reposition: true);
    }

    private void UpdateNowPlayingVisibility(bool reposition = false)
    {
        bool busy = _deckJoinDialog != null || PopoutOpen || _panels.Values.Any(static panel => panel.IsRequested);
        bool show = !Voidstrap.Utility.Platform.IsMacOS && _opened && !_closed && !_deckOpening && _nowPlaying != null && !busy && App.Settings.Prop.SessionDockSpotify;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            UpdateLinuxNowPlayingVisibility(show, reposition);
            return;
        }
        if (show)
        {
            NowPlayingPopup.CustomPopupPlacementCallback ??= PlaceNowPlaying;
            if (!NowPlayingPopup.IsOpen)
            {
                AlignIslandToDock();
                NowPlayingPopup.IsOpen = true;
                IslandAppear();
            }
            else if (reposition)
            {
                AlignIslandToDock();
                NowPlayingPopup.HorizontalOffset = NowPlayingPopup.HorizontalOffset == 0 ? 0.01 : 0;
            }
        }
        else
        {
            if (NowPlayingPopup.IsOpen)
                ResetIsland();
            NowPlayingPopup.IsOpen = false;
        }
    }

    private Window EnsureLinuxIslandWindow()
    {
        if (_islandWindow != null)
            return _islandWindow;

        NowPlayingPopup.IsOpen = false;
        if (ReferenceEquals(NowPlayingPopup.Child, IslandStage))
            NowPlayingPopup.Child = null;

        NameScope islandScope = new();
        NameScope.SetNameScope(IslandStage, islandScope);
        islandScope.RegisterName(nameof(MeterBar0), MeterBar0);
        islandScope.RegisterName(nameof(MeterBar1), MeterBar1);
        islandScope.RegisterName(nameof(MeterBar2), MeterBar2);
        islandScope.RegisterName(nameof(MeterBar3), MeterBar3);
        islandScope.RegisterName(nameof(MeterBar4), MeterBar4);
        islandScope.RegisterName(nameof(MeterBar5), MeterBar5);
        islandScope.RegisterName(nameof(LargeMeterBar0), LargeMeterBar0);
        islandScope.RegisterName(nameof(LargeMeterBar1), LargeMeterBar1);
        islandScope.RegisterName(nameof(LargeMeterBar2), LargeMeterBar2);
        islandScope.RegisterName(nameof(LargeMeterBar3), LargeMeterBar3);
        islandScope.RegisterName(nameof(LargeMeterBar4), LargeMeterBar4);
        islandScope.RegisterName(nameof(LargeMeterBar5), LargeMeterBar5);

        Window window = new()
        {
            Title = "Voidstrap Now Playing",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            UseLayoutRounding = true,
            FontFamily = FontFamily,
            Content = IslandStage,
        };
        PortableOverlay.Prepare(window);
        window.PreviewKeyDown += OnDockKey;
        window.MouseLeave += LinuxIslandWindow_MouseLeave;
        window.Loaded += OnLinuxIslandLoaded;
        _islandWindow = window;
        return window;
    }

    private void UpdateLinuxNowPlayingVisibility(bool show, bool reposition)
    {
        if (show)
        {
            Window window = EnsureLinuxIslandWindow();
            if (!window.IsVisible)
            {
                AlignIslandToDock();
                PlaceLinuxIslandWindow(window);
                IslandAppear();
                UpdateLinuxIslandInputShape();
                RaiseDockWindow(window);
            }
            else if (reposition)
            {
                AlignIslandToDock();
                PlaceLinuxIslandWindow(window);
                UpdateLinuxIslandInputShape();
            }
        }
        else if (_islandWindow is { IsVisible: true } window)
        {
            ResetIsland();
            window.Hide();
        }
    }

    private void PlaceLinuxIslandWindow(Window window)
    {
        double stageWidth = IslandStage.Width > 0 ? IslandStage.Width : IslandStageWidth;
        double stageHeight = IslandStage.Height > 0 ? IslandStage.Height : IslandStageHeight;
        double targetWidth = DeckHost.ActualWidth > 0 ? DeckHost.ActualWidth : (ActualWidth > 0 ? ActualWidth : Width);
        double targetHeight = DeckHost.ActualHeight;
        Point deckOrigin = DeckHost.IsDescendantOf(this)
            ? DeckHost.TransformToAncestor(this).Transform(new Point(0, 0))
            : new Point(0, 0);

        double dockLeft = Left;
        double dockTop = Top;
        if (Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetWindowGeometry(
                PortableOverlay.Handle(this), out int nativeLeft, out int nativeTop, out _, out _))
        {
            dockLeft = nativeLeft;
            dockTop = nativeTop;
        }

        CustomPopupPlacement[] placements = PlaceNowPlaying(new Size(stageWidth, stageHeight), new Size(targetWidth, targetHeight), default);
        Point relative = placements.Length > 0 ? placements[0].Point : default;
        double left = dockLeft + deckOrigin.X + relative.X;
        double top = dockTop + deckOrigin.Y + relative.Y;

        double screenWidth = SystemParameters.VirtualScreenWidth;
        double screenHeight = SystemParameters.VirtualScreenHeight;
        if (screenWidth > 0 && screenHeight > 0)
        {
            double minLeft = SystemParameters.VirtualScreenLeft;
            double minTop = SystemParameters.VirtualScreenTop;
            left = Math.Clamp(left, minLeft, Math.Max(minLeft, minLeft + screenWidth - stageWidth));
            top = Math.Clamp(top, minTop, Math.Max(minTop, minTop + screenHeight - stageHeight));
        }

        PortableOverlay.Place(window, left, top, stageWidth, stageHeight);
        nint handle = PortableOverlay.Handle(window);
        if (handle != 0)
            Voidstrap.Platform.Linux.LinuxWindowInterop.TryClearShape(handle);
    }

    private void OnLinuxIslandLoaded(object sender, RoutedEventArgs e)
    {
        if (_closed || !Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_closed || _islandWindow is not { IsVisible: true } window)
                return;
            nint handle = PortableOverlay.Handle(window);
            if (handle != 0)
                Voidstrap.Platform.Linux.LinuxWindowInterop.TryClearShape(handle);
            UpdateLinuxIslandInputShape();
        }));
    }

    private void LinuxIslandWindow_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_islandExpanded && !_islandDragging)
            MorphIsland(false);
    }

    private void UpdateLinuxIslandInputShape(double? compactWidthOverride = null)
    {
        if (_closed || !Voidstrap.Utility.Platform.UsesLinuxHost || _islandWindow is not { IsVisible: true } window)
            return;
        nint handle = PortableOverlay.Handle(window);
        if (handle == 0)
            return;
        if (_islandExpanded || _islandDragging)
        {
            Voidstrap.Platform.Linux.LinuxWindowInterop.TryResetInputShape(handle);
            return;
        }

        OverlayDockSide side = VisualSide;
        bool sideways = side != OverlayDockSide.None;
        double depth = sideways ? DeckHost.ActualWidth : DeckHost.ActualHeight;
        double stageWidth = IslandStage.Width > 0 ? IslandStage.Width : IslandStageWidth;
        double stageHeight = IslandStage.Height > 0 ? IslandStage.Height : IslandStageHeight;
        double pillWidth = compactWidthOverride
            ?? (!double.IsNaN(NowPlayingIsland.Width) && NowPlayingIsland.Width > 0 ? NowPlayingIsland.Width : CompactIslandWidth());
        double pillHeight = IslandCompactHeight;
        double margin = IslandDragRoom + depth;
        double x = side switch
        {
            OverlayDockSide.Left => margin,
            OverlayDockSide.Right => stageWidth - margin - pillWidth,
            _ => (stageWidth - pillWidth) / 2,
        };
        double y = sideways
            ? (stageHeight - pillHeight) / 2
            : (_appliedTopEdge ? margin : stageHeight - margin - pillHeight);

        const int pad = 2;
        int maxWidth = Math.Max(1, (int)Math.Ceiling(stageWidth));
        int maxHeight = Math.Max(1, (int)Math.Ceiling(stageHeight));
        int ix = Math.Clamp((int)Math.Floor(x) - pad, 0, maxWidth - 1);
        int iy = Math.Clamp((int)Math.Floor(y) - pad, 0, maxHeight - 1);
        int iw = Math.Clamp((int)Math.Ceiling(pillWidth) + pad * 2, 1, maxWidth - ix);
        int ih = Math.Clamp((int)Math.Ceiling(pillHeight) + pad * 2, 1, maxHeight - iy);
        Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetInputRectangles(handle, [(ix, iy, iw, ih)]);
    }

    private void AlignIslandToDock()
    {
        OverlayDockSide side = VisualSide;
        bool sideways = side != OverlayDockSide.None;
        double depth = sideways ? DeckHost.ActualWidth : DeckHost.ActualHeight;
        Vector travel = DockEdgeDirection * depth;
        HorizontalAlignment horizontal = side switch
        {
            OverlayDockSide.Left => HorizontalAlignment.Left,
            OverlayDockSide.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        VerticalAlignment vertical = sideways ? VerticalAlignment.Center : _appliedTopEdge ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        IslandStage.Width = IslandStageWidth + (sideways ? depth : 0);
        IslandStage.Height = IslandStageHeight + (sideways ? 0 : depth);
        NowPlayingIsland.HorizontalAlignment = IslandHoverArea.HorizontalAlignment = horizontal;
        NowPlayingIsland.VerticalAlignment = IslandHoverArea.VerticalAlignment = vertical;
        NowPlayingIsland.Margin = IslandEdgeMargin(IslandDragRoom + depth);
        NowPlayingIsland.RenderTransformOrigin = new Point(0.5 + DockEdgeDirection.X / 2, 0.5 + DockEdgeDirection.Y / 2);
        IslandHoverArea.Margin = IslandEdgeMargin(IslandDragRoom);
        if (_islandDockTravel == travel)
            return;
        _islandDockTravel = travel;
        MoveIslandToDeck(animate: false);
        if (_islandExpanded)
            SizeIslandHoverArea();
    }

    private Thickness IslandEdgeMargin(double margin) => VisualSide switch
    {
        OverlayDockSide.Left => new Thickness(margin, 0, 0, 0),
        OverlayDockSide.Right => new Thickness(0, 0, margin, 0),
        _ => _appliedTopEdge ? new Thickness(0, margin, 0, 0) : new Thickness(0, 0, 0, margin)
    };

    private void SizeIslandHoverArea()
    {
        IslandHoverArea.Width = Math.Max(IslandExpandedWidth, CompactIslandWidth() + Math.Abs(_islandDockTravel.X));
        IslandHoverArea.Height = Math.Max(IslandExpandedHeight, IslandCompactHeight + Math.Abs(_islandDockTravel.Y));
    }

    private void MoveIslandToDeck(bool animate)
    {
        Vector target = _islandExpanded ? _islandDockTravel : default;
        if (animate)
        {
            IslandDockOffset.BeginAnimation(TranslateTransform.XProperty, DeckAnimation(IslandDockOffset.X, target.X, IslandMorph.TimeSpan, EasingMode.EaseInOut));
            IslandDockOffset.BeginAnimation(TranslateTransform.YProperty, DeckAnimation(IslandDockOffset.Y, target.Y, IslandMorph.TimeSpan, EasingMode.EaseInOut));
            Wpf.Ui.Animations.RenderReady.Hold(IslandRenderHost, IslandMorph.TimeSpan);
            return;
        }
        IslandDockOffset.BeginAnimation(TranslateTransform.XProperty, null);
        IslandDockOffset.BeginAnimation(TranslateTransform.YProperty, null);
        IslandDockOffset.X = target.X;
        IslandDockOffset.Y = target.Y;
    }

    private CustomPopupPlacement[] PlaceNowPlaying(Size popupSize, Size targetSize, Point offset)
    {
        if (VisualSide != OverlayDockSide.None)
        {
            double x = VisualSide == OverlayDockSide.Left
                ? IslandGap - IslandDragRoom
                : targetSize.Width - popupSize.Width + IslandDragRoom - IslandGap;
            return [new CustomPopupPlacement(new Point(x, (targetSize.Height - popupSize.Height) / 2), PopupPrimaryAxis.None)];
        }
        double y = _appliedTopEdge
            ? IslandGap - IslandDragRoom
            : targetSize.Height - popupSize.Height + IslandDragRoom - IslandGap;
        return [new CustomPopupPlacement(new Point((targetSize.Width - popupSize.Width) / 2, y), PopupPrimaryAxis.None)];
    }

    private const double IslandDragRoom = 28;

    private const double IslandDragReach = 22;

    private const double IslandDragThreshold = 3;

    private Point? _islandPressAt;

    private bool _islandDragging;

    private static double RubberBand(double offset, double reach) =>
        Math.Sign(offset) * reach * (1 - 1 / (Math.Abs(offset) * 0.55 / reach + 1));

    private void NowPlayingIsland_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _islandPressAt = e.GetPosition(IslandStage);
        _islandDragging = false;
        AnimateIsland(IslandScale, ScaleTransform.ScaleXProperty, 0.97);
        AnimateIsland(IslandScale, ScaleTransform.ScaleYProperty, 0.97);
    }

    private void NowPlayingIsland_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_islandPressAt is not Point start || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            return;
        Vector delta = e.GetPosition(IslandStage) - start;
        if (!_islandDragging)
        {
            if (Math.Abs(delta.X) < IslandDragThreshold && Math.Abs(delta.Y) < IslandDragThreshold)
                return;
            _islandDragging = true;
            UpdateLinuxIslandInputShape();
            NowPlayingIsland.CaptureMouse();
        }
        IslandPull.BeginAnimation(TranslateTransform.XProperty, null);
        IslandPull.BeginAnimation(TranslateTransform.YProperty, null);
        IslandPull.X = RubberBand(delta.X, IslandDragReach);
        IslandPull.Y = RubberBand(delta.Y, IslandDragReach);
        double stretch = 1 + Math.Min(0.06, (Math.Abs(IslandPull.X) + Math.Abs(IslandPull.Y)) / 400);
        IslandScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IslandScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        IslandScale.ScaleX = stretch;
        IslandScale.ScaleY = stretch;
        e.Handled = true;
    }

    private void NowPlayingIsland_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        bool dragged = _islandDragging;
        ReleaseIsland();
        if (dragged)
            e.Handled = true;
    }

    private void NowPlayingIsland_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_islandDragging)
            ReleaseIsland();
    }

    private void ReleaseIsland()
    {
        bool dragging = _islandDragging;
        _islandPressAt = null;
        _islandDragging = false;
        if (dragging && NowPlayingIsland.IsMouseCaptured)
            NowPlayingIsland.ReleaseMouseCapture();
        AnimateIsland(IslandPull, TranslateTransform.XProperty, 0);
        AnimateIsland(IslandPull, TranslateTransform.YProperty, 0);
        AnimateIsland(IslandScale, ScaleTransform.ScaleXProperty, 1);
        AnimateIsland(IslandScale, ScaleTransform.ScaleYProperty, 1);
        Wpf.Ui.Animations.RenderReady.Hold(IslandRenderHost, IslandMorph.TimeSpan);
        if (dragging && !IslandStage.IsMouseOver && _islandExpanded)
            MorphIsland(false);
        else
            UpdateLinuxIslandInputShape();
    }

    internal static System.Windows.Media.Imaging.BitmapSource? LoadNowPlayingCover(byte[] bytes) => SpotifyCovers.Decode(bytes, 120);

    private void UseImmediateDockFeedback()
    {
        FrameworkElementFactory face = new(typeof(Border), "Face");
        face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        face.SetValue(Border.CornerRadiusProperty, new TemplateBindingExtension(Border.CornerRadiusProperty));
        FrameworkElementFactory content = new(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        face.AppendChild(content);
        ControlTemplate template = new(typeof(Wpf.Ui.Controls.Button)) { VisualTree = face };
        Trigger hover = new() { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new System.Windows.Data.Binding("MouseOverBackground")
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent
        }, "Face"));
        template.Triggers.Add(hover);
        Trigger press = new() { Property = ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(OpacityProperty, 0.7, "Face"));
        template.Triggers.Add(press);
        foreach (Wpf.Ui.Controls.Button button in ActionButtons.Children.OfType<Wpf.Ui.Controls.Button>())
        {
            button.Template = template;
            ToolTipService.SetBetweenShowDelay(button, 0);
            ToolTipService.SetInitialShowDelay(button, 350);
        }
    }

    private void UpdateActiveButtons()
    {
        if (_closed)
            return;
        UpdateNowPlayingVisibility();
        foreach (object child in ActionButtons.Children)
        {
            if (child is not Wpf.Ui.Controls.Button { Tag: string action } button)
                continue;
            bool open = IsQuickAction(action)
                ? QuickState(action[QuickPrefix.Length..])
                : _panels.TryGetValue(PanelKeyFor(action), out SessionPanelWindow? panel) && panel.IsRequested;
            Wpf.Ui.Common.ControlAppearance appearance = open
                ? Wpf.Ui.Common.ControlAppearance.Primary
                : Wpf.Ui.Common.ControlAppearance.Transparent;
            if (button.Appearance != appearance)
                button.Appearance = appearance;
            if (button.Content is TextBlock glyph)
            {
                // Black on a light accent and white on a dark one, a near white accent left white icons unreadable
                if (open)
                    glyph.Foreground = Voidstrap.UI.Converters.ContrastForegroundConverter.For(
                        TryFindResource("AccentFillColorDefaultBrush")
                    );
                else
                    glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
        }
        _dimmer?.SetCatchesPointer(_tookPointer || _panels.Values.Any(static panel => panel.IsRequested && !panel.IsPinned));
    }

    // A first person game locks the mouse, so clicks go to the game even while the dock is above it. The game only
    // lets go when it loses the keyboard, and gets both back when the dock closes or the player clicks the game.
    private void TakePointerFromGame()
    {
        const string LOG_IDENT = "SessionDock::TakePointerFromGame";
        if (_closed || !_opened || _tookPointer || !Voidstrap.Utility.Platform.UsesLinuxHost || RobloxWindowTracker.Current.Hwnd == IntPtr.Zero)
            return;
        if (!Voidstrap.Platform.Linux.LinuxWindowInterop.IsPointerLocked())
            return;
        _tookPointer = true;
        PortableOverlay.Focus(this);
        _dimmer?.SetCatchesPointer(true);
        App.Logger.WriteLine(LOG_IDENT, "The game had the mouse locked, the dock took it so it can be clicked");
    }

    internal static void ReturnFocusFromPanel()
    {
        if (ActiveInstance is { _tookPointer: true, IsOpen: true } dock)
            PortableOverlay.Focus(dock);
        else
            PortableOverlay.ReturnFocus();
    }

    private void OnDimmerClicked()
    {
        if (_tookPointer)
        {
            CloseDock();
            return;
        }
        foreach (SessionPanelWindow panel in _panels.Values.Where(static panel => panel.IsRequested && !panel.IsPinned).ToList())
            panel.HideForSession();
        UpdateActiveButtons();
        PortableOverlay.ReturnFocus();
    }

    // Your Roblox avatar, display name and username on the left of the dock
    private async Task LoadProfileAsync()
    {
        if (_profileLoaded || _profileLoading || _closed)
            return;
        _profileLoading = true;
        try
        {
            RobloxChatResult<long> self = await RobloxChat.GetSelfAsync(_lifetimeToken);
            if (_closed)
                return;
            if (self.Status != RobloxChatStatus.Ready)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    ProfileName.Text = "Not signed in";
                    ProfileHandle.Text = self.Status == RobloxChatStatus.SignInExpired ? "Sign in again" : string.Empty;
                    QueueFitWidth();
                });
                return;
            }
            _selfUserId = self.Value;
            StartRobuxTimer();
            _ = RefreshRobuxAsync();
            RobloxChatUser? user = RobloxChat.GetCachedUser(self.Value);
            await Dispatcher.InvokeAsync(() =>
            {
                ProfileName.Text = user?.Label is { Length: > 0 } label ? label : "Roblox";
                ProfileHandle.Text = user?.Name is { Length: > 0 } name ? "@" + name : string.Empty;
                QueueFitWidth();
            });
            Dictionary<long, string> urls = await RobloxChat.GetHeadshotUrlsAsync(new[] { self.Value }, _lifetimeToken);
            if (
                _closed
                || !urls.TryGetValue(self.Value, out string? url)
                || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                || uri.Scheme != Uri.UriSchemeHttps
            )
                return;
            System.Windows.Media.Imaging.BitmapSource? avatar = await Voidstrap.Utility.SafeImaging.FromHttpAsync(
                uri.AbsoluteUri,
                96,
                _lifetimeToken
            );
            if (avatar != null)
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_closed)
                        return;
                    ProfileAvatar.ImageSource = avatar;
                    _profileLoaded = true;
                    ProfileFallback.Visibility = Visibility.Collapsed;
                });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your profile could not be loaded: " + ex.Message);
        }
        finally
        {
            _profileLoading = false;
        }
    }

    public void EndSession()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(EndSession));
            return;
        }
        if (_closed)
            return;
        try
        {
            Close();
        }
        catch (InvalidOperationException) { }
    }

    // Closed by the player: slides back down into the bottom edge
    public void CloseDock()
    {
        if (PortableOverlay.Active)
            Dispatcher.BeginInvoke(new Action(() => HideDock(true, playSound: true)));
        else
            HideDock(true, playSound: true);
    }

    public void HideDock() => HideDock(false);

    // keepPanels is for a hide that only lasts until the game is focused again, every panel comes back with the dock
    private void HideDock(bool animate, bool keepPanels = false, bool playSound = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => HideDock(animate, keepPanels, playSound)));
            return;
        }
        _resumeOnFocus = false;
        _resumePopout = false;
        _resumePointer = false;
        _gameWindow = IntPtr.Zero;
        if (_closed || !_opened)
            return;
        if (Voidstrap.Utility.Platform.UsesLinuxHost && RobloxWindowTracker.Current.Hwnd == IntPtr.Zero)
        {
            System.Diagnostics.StackTrace trace = new(1, false);
            List<string> callers = new();
            for (int index = 0; index < Math.Min(4, trace.FrameCount); index++)
                if (trace.GetFrame(index)?.GetMethod() is { } method)
                    callers.Add(method.DeclaringType?.Name + "." + method.Name);
            App.Logger.WriteLine("SessionDock", "Hiding the dock, called from " + string.Join(" < ", callers));
        }
        _opened = false;
        _deckOpening = false;
        SetDeckVisibility(false, animate && IsVisible);
        _deckJoinDialog?.Close();
        RefreshNowPlaying();
        bool returnFocus = RobloxWindowTracker.IsRobloxForeground();
        if (_tookPointer)
        {
            _tookPointer = false;
            _dimmer?.SetCatchesPointer(false);
        }
        _focusLoss?.Stop();
        _popoutOnSettle = false;
        _clock.Stop();
        StopHeartbeat();
        CancelRefresh();
        HidePopout();
        // Pinned panels belong to the dock: they hide with it and come back when it opens. The rest close.
        foreach (SessionPanelWindow panel in _panels.Values.ToArray())
        {
            if (panel.PanelKey == HubKey)
                panel.Close();
            else if (panel.IsPinned || keepPanels || !panel.IsRequested || panel.KeepsRunning)
                panel.SetInteractive(false);
            else
                panel.Close();
        }
        FadeDimmer(0);
        StartDockTransition(false, animate, playSound);
        IntPtr game = RobloxWindowTracker.Current.Hwnd;
        if (returnFocus && PortableOverlay.Active)
            PortableOverlay.ReturnFocus();
        else if (returnFocus && game != IntPtr.Zero)
            SetForegroundWindow(game);
    }

    private void OnFocusLossTick(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "SessionDock::OnFocusLossTick";
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            RobloxWindowTracker.Refresh();
        _focusLoss?.Stop();
        if (_closed || !_opened)
            return;
        if (RobloxWindowTracker.Current.Valid && RobloxWindowTracker.IsRobloxForeground() && !GameWindowClosed)
            return;
        if (Voidstrap.Utility.Platform.UsesLinuxHost && RobloxWindowTracker.Current.Hwnd == IntPtr.Zero)
            App.Logger.WriteLine(
                LOG_IDENT,
                string.Format(
                    "Closing because the game lost focus, active window 0x{0:x}, keyboard window 0x{1:x}, focus window 0x{2:x}, tracker valid {3}",
                    (long)Voidstrap.Platform.Linux.LinuxWindowInterop.GetActiveTopLevelWindow(),
                    (long)Voidstrap.Platform.Linux.LinuxWindowInterop.GetFocusedTopLevelWindow(),
                    (long)Voidstrap.Platform.Linux.LinuxWindowInterop.FocusAnchor,
                    RobloxWindowTracker.Current.Valid
                )
            );
        SuspendDock();
    }

    // Hidden because the game lost focus, it comes back on its own when the game is focused again
    private void SuspendDock()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && RobloxWindowTracker.Current.Hwnd == IntPtr.Zero)
        {
            HideDock(true);
            return;
        }
        bool popout = PopoutOpen;
        bool pointer = _tookPointer;
        HideDock(false, true);
        _resumeOnFocus = true;
        _resumePopout = popout;
        _resumePointer = pointer;
    }

    public bool SuspendForPicker()
    {
        if (!Dispatcher.CheckAccess())
        {
            try
            {
                return Dispatcher.Invoke(SuspendForPicker);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
        if (_closed || !_opened || _pickerSuspended)
            return false;
        _pickerSuspended = true;
        bool popout = PopoutOpen;
        bool pointer = _tookPointer;
        HideDock(false, true);
        HideDimmerNow();
        _resumeOnFocus = true;
        _resumePopout = popout;
        _resumePointer = pointer;
        return true;
    }

    public void ResumeAfterPicker()
    {
        if (!Dispatcher.CheckAccess())
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(ResumeAfterPicker));
            }
            catch (InvalidOperationException) { }
            return;
        }
        if (!_pickerSuspended)
            return;
        _pickerSuspended = false;
        if (_closed || !_resumeOnFocus || !_activity.InGame || !App.Settings.Prop.SessionDockEnabled)
            return;
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        PortableOverlay.ReturnFocus();
        RobloxWindowTracker.Refresh();
        if (!_opened && !_resumeQueued && RobloxWindowTracker.IsRobloxWindowActive())
        {
            _resumeQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ResumeDock));
        }
    }

    private void ResumeDock()
    {
        _resumeQueued = false;
        if (_closed || _opened || !_resumeOnFocus || _pickerSuspended)
            return;
        bool popout = _resumePopout;
        if (!RobloxWindowTracker.IsRobloxWindowActive())
            return;
        _resumeOnFocus = false;
        _resumePopout = false;
        if (!App.Settings.Prop.SessionDockEnabled || !_activity.InGame)
            return;
        // The player just clicked back into the game, so nothing takes the keyboard away from it
        Open(activatePanels: false, restorePopout: popout);
    }

    private readonly Dictionary<FrameworkElement, string> _actionTooltipText = [];

    private void RefreshActionTooltips()
    {
        foreach (FrameworkElement element in ActionButtons.Children.OfType<FrameworkElement>()
                     .Concat(TrailingButtons.Children.OfType<FrameworkElement>()))
        {
            if (element.Tag is not string action)
                continue;
            if (!_actionTooltipText.TryGetValue(element, out string? baseText))
            {
                baseText = element.ToolTip as string;
                if (baseText == null)
                    continue;
                _actionTooltipText[element] = baseText;
            }

            string? shortcut = null;
            if (action == "close")
            {
                shortcut = Voidstrap.UI.Elements.ContextMenu.MenuContainer.ShortcutText;
            }
            else if (App.Settings.Prop.SessionKeybindings is { } bindings)
            {
                string? command = action switch
                {
                    "chat" => "Chat with friends",
                    "browser" => "Server browser",
                    "games" => "Games",
                    "history" => "Game history",
                    "music" => "Music",
                    "details" => "Server details",
                    "reviews" => "Community reviews",
                    "web" => "Browser",
                    "invite" => "Copy invite",
                    "quick:location" => "Server location",
                    "quick:clock" => "Clock",
                    "quick:crosshair" => "Crosshair",
                    "quick:keystrokes" => "Keystrokes",
                    "quick:music" => "Music island",
                    _ => null,
                };
                if (command != null && bindings.TryGetValue(command, out OverlayShortcut? catalogShortcut) && catalogShortcut.IsSet)
                    shortcut = catalogShortcut.Describe();
            }

            if (action == "clips" && ClipperService.Enabled && ClipperService.Shortcut.IsSet)
            {
                shortcut = ClipperService.Shortcut.Describe();
            }
            else if (action == "quick:crosshair" && App.Settings.Prop.CrosshairShortcutEnabled)
            {
                OverlayShortcut? crosshair = App.Settings.Prop.CrosshairShortcut;
                if (crosshair?.IsSet == true)
                    shortcut = crosshair.Describe();
            }

            element.ToolTip = shortcut == null ? baseText : baseText + ", " + shortcut;
        }
    }

    private void Toggle()
    {
        if (_closed || _pickerSuspended || !App.Settings.Prop.SessionDockEnabled)
            return;
        if (_opened)
        {
            HideDock(true, playSound: true);
            return;
        }
        if (!_activity.InGame)
            return;
        Open();
    }

    private void Open(bool activatePanels = true, bool restorePopout = false)
    {
        const string LOG_IDENT = "SessionDock::Open";
        if (_closed || _opened || _showingDockWindow || _pickerSuspended)
            return;
        _resumeOnFocus = false;
        _resumePopout = false;
        _focusLoss?.Stop();
        RefreshActionTooltips();
        RobloxWindowTracker.Refresh();
        bool fresh = !IsVisible;
        DetachDockTransition();
        _popoutOnSettle = restorePopout;
        if (fresh)
            SetDeckVisibility(false, false);
        _prewarmTimer?.Stop();
        _deckOpening = true;
        _opened = true;
        UpdateClipperVisibility();
        RefreshNowPlaying();
        UpdateReadout();
        _showingDockWindow = true;
        try
        {
            if (activatePanels && Voidstrap.Utility.Platform.UsesLinuxHost
                && RobloxWindowTracker.Current is { Valid: true, Hwnd: 0 } bounds)
            {
                bool taken = Voidstrap.Platform.Linux.LinuxWindowInterop.TryTakeFocusFromNativeWindow(
                    bounds.Left + bounds.Width / 2,
                    bounds.Top + bounds.Height / 2
                );
                App.Logger.WriteLine(LOG_IDENT, taken
                    ? $"Asked the desktop to focus the dock over the game, focus window 0x{(long)Voidstrap.Platform.Linux.LinuxWindowInterop.FocusAnchor:x}"
                    : "The dock could not take focus from the game");
            }
            ShowDimmer();
            _anchor ??= new RobloxOverlayAnchor(
                this,
                hideWhenUnfocused: false,
                placement: RobloxOverlayPlacement.BottomCenter,
                keepZOrder: true,
                customPosition: ComputeDockPosition
            );
            Show();
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The dock could not be shown: " + ex.Message);
            _opened = false;
            _deckOpening = false;
            SetDeckVisibility(false, false);
            _popoutOnSettle = false;
            FinishDockTransition();
            FadeDimmer(0);
            return;
        }
        finally
        {
            _showingDockWindow = false;
        }
        if (_closed || !_opened)
            return;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            RobloxWindowTracker.Refresh();
            OnTrackerChanged(null, RobloxWindowTracker.Current);
        }
        if (_closed || !_opened)
            return;
        FitWidth();
        _anchor?.Refresh();
        ApplyLinuxDockShape();
        RaiseAboveDimmer();
        _clock.Start();
        _activateOnSettle = activatePanels;
        if (activatePanels)
            TakePointerFromGame();
        StartDockTransition(true, true, playSound: activatePanels);
    }

    internal static (int Left, int Top) ComputeDockPosition(RobloxWindowRect rect, double scaleX, double scaleY, int width, int height)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new OverlayLayoutSettings();
        int left = layout.DockSide == OverlayDockSide.Right ? rect.Left + Math.Max(0, rect.Width - width) : rect.Left;
        int top = layout.DockSideways || layout.DockTopEdge ? rect.Top : rect.Top + Math.Max(0, rect.Height - height);
        return (left, top);
    }

    private static double ResolveConfiguredDimmerOpacity()
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new OverlayLayoutSettings();
        return layout.ResolveDockBackdropOpacity(DimmerOpacity);
    }

    public void SetScreenDragDimOverride(bool active)
    {
        _screenDragDimOverride = active;
        DockSurface.Visibility = active ? Visibility.Hidden : Visibility.Visible;
        RefreshDeckVisibility();
        if (_opened && _dimmer != null)
            FadeDimmer(active ? Math.Min(0.10, ResolveConfiguredDimmerOpacity()) : ResolveConfiguredDimmerOpacity());
    }

    internal (
        string ProfileName,
        string ProfileHandle,
        ImageSource? ProfileAvatar,
        string GameTitle,
        ImageSource? GameIcon,
        string SessionTime,
        string ServerTime
    ) GetLiveSnapshot() =>
        (
            string.IsNullOrWhiteSpace(ProfileName.Text) ? "Roblox" : ProfileName.Text,
            string.IsNullOrWhiteSpace(ProfileHandle.Text) ? Voidstrap.Resources.Strings.Ui_Session_SignedOut : ProfileHandle.Text,
            ProfileAvatar.ImageSource,
            string.IsNullOrWhiteSpace(GameTitle.Text) ? "Roblox" : GameTitle.Text,
            GamePicture.Source,
            string.IsNullOrWhiteSpace(SessionClock.Text) ? "0:00" : SessionClock.Text,
            string.IsNullOrWhiteSpace(ServerClock.Text) ? "--" : ServerClock.Text
        );

    public void RefreshLayoutLive()
    {
        if (_closed)
            return;
        FitWidth();
        if (_opened)
        {
            _anchor?.Refresh();
            ApplyLinuxDockShape();
            UpdateNowPlayingVisibility(reposition: true);
            if (PopoutOpen)
                PlacePopout();
            if (_dimmer != null)
            {
                double target = _screenDragDimOverride
                    ? Math.Min(0.10, ResolveConfiguredDimmerOpacity())
                    : ResolveConfiguredDimmerOpacity();
                SetDimmerAlpha(target);
            }
            foreach (SessionPanelWindow panel in _panels.Values.ToArray())
            {
                if (!panel.IsClosed)
                    panel.ReloadLayoutLive();
            }
            RaiseAboveDimmer();
        }
    }

    public void OpenAction(string action)
    {
        if (_closed)
            return;
        try
        {
            _action(action);
            _panels.TryGetValue(PanelKeyFor(action), out SessionPanelWindow? active);
            RaiseAboveDimmer(active);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("SessionDock::OpenAction", ex);
        }
    }

    public void CenterPanelLive(string key)
    {
        if (_panels.TryGetValue(key, out SessionPanelWindow? panel) && !panel.IsClosed)
        {
            panel.CenterInBoundsLive();
            return;
        }
        App.State.Prop.SessionPanels ??= new();
        if (!App.State.Prop.SessionPanels.TryGetValue(key, out SessionPanelLayout? saved) || saved == null)
            saved = new SessionPanelLayout { Width = 540, Height = 460 };
        saved.X = 0.5;
        saved.Y = 0.5;
        App.State.Prop.SessionPanels[key] = saved;
        App.State.SaveDeferred();
    }

    public void SetPanelPinnedLive(string key, bool pinned)
    {
        if (_panels.TryGetValue(key, out SessionPanelWindow? panel) && !panel.IsClosed)
        {
            panel.SetPinStateLive(pinned);
            return;
        }
        App.State.Prop.SessionPanels ??= new();
        if (!App.State.Prop.SessionPanels.TryGetValue(key, out SessionPanelLayout? saved) || saved == null)
            saved = new SessionPanelLayout
            {
                X = 0.15,
                Y = 0.12,
                Width = 540,
                Height = 460,
            };
        saved.Pinned = pinned;
        App.State.Prop.SessionPanels[key] = saved;
        App.State.SaveDeferred();
    }

    public void ResetAllPanelLayoutsLive()
    {
        App.State.Prop.SessionPanels?.Clear();
        App.State.SaveDeferred();
        foreach (SessionPanelWindow panel in _panels.Values.ToArray())
        {
            if (!panel.IsClosed)
                panel.ReloadLayoutLive();
        }
    }

    private void Settle()
    {
        if (_closed || !_opened)
            return;
        ApplyLinuxDockShape();
        if (PortableOverlay.Active)
        {
            InvalidateVisual();
            LinuxOverlaySurface.WakePresentation(this);
        }
        if (_activateOnSettle || _resumePointer)
            TakePointerFromGame();
        _resumePointer = false;
        StartHeartbeat();
        if (_refreshTask is not { IsCompleted: false } && DateTime.UtcNow - _lastRefreshUtc >= RefreshInterval)
            StartRefresh();
        _ = PortableOverlay.RunAsync(this, LoadProfileAsync);
        foreach (SessionPanelWindow panel in _panels.Values.ToArray())
        {
            if (panel.IsRequested)
                panel.Present(true, _activateOnSettle);
        }
        RestorePinnedPanels();
        if (_popoutOnSettle)
        {
            _popoutOnSettle = false;
            ShowPopout();
        }
        _deckOpening = false;
        RefreshDeckVisibility();
        RaiseAboveDimmer();
        UpdateNowPlayingVisibility();
    }

    public void Preload()
    {
        if (_closed)
            return;
        KeystrokeAudioService.PrepareDockSounds();
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            try
            {
                new WindowInteropHelper(this).EnsureHandle();
            }
            catch (InvalidOperationException ex)
            {
                App.Logger.WriteLine("SessionDock", "The dock window could not be built ahead of time: " + ex.Message);
            }
        }
        StartPrewarm();
    }

    private void StartPrewarm()
    {
        if (_closed || _opened || IsVisible || _prewarmIndex >= PrewarmActions.Length)
            return;
        if (_prewarmTimer == null)
        {
            _prewarmTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = PrewarmStartDelay };
            _prewarmTimer.Tick += OnPrewarmTick;
        }
        _prewarmTimer.Start();
    }

    private void OnPrewarmTick(object? sender, EventArgs e)
    {
        if (_closed || _opened || IsVisible)
        {
            _prewarmTimer?.Stop();
            return;
        }
        if (_prewarmTimer != null)
            _prewarmTimer.Interval = PrewarmSpacing;
        if (NotificationWindow.AnyPresenting)
            return;
        while (_prewarmIndex < PrewarmActions.Length)
        {
            string action = PrewarmActions[_prewarmIndex++];
            if (action == "clips" && !ClipperService.Enabled)
                continue;
            if (_panels.TryGetValue(PanelKeyFor(action), out SessionPanelWindow? existing) && !existing.IsClosed)
                continue;
            _prewarming = true;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                _action(action);
                App.Logger.WriteLine(
                    "SessionDock",
                    $"Built the {action} panel ahead of time in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
                );
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("SessionDock", $"The {action} panel could not be built ahead of time: " + ex.Message);
            }
            finally
            {
                _prewarming = false;
            }
            return;
        }
        _prewarmTimer?.Stop();
        if (!_prewarmLogged)
        {
            _prewarmLogged = true;
            App.Logger.WriteLine(
                "SessionDock",
                _opened ? "Every dock panel is ready" : "Every dock panel is ready before the dock was opened"
            );
        }
    }

    private void RestorePinnedPanels()
    {
        if (_pinnedRestored)
            return;
        _pinnedRestored = true;
        Dictionary<string, SessionPanelLayout>? saved = App.State.Prop.SessionPanels;
        if (saved == null || saved.Count == 0)
            return;
        string[] pinned = saved
            .Where(pair => pair.Value is { Pinned: true } && !_panels.ContainsKey(pair.Key))
            .Select(pair => pair.Key)
            .ToArray();
        if (pinned.Length == 0)
            return;
        _restoringPinned = true;
        try
        {
            foreach (string key in pinned)
            {
                if (_closed || !_opened)
                    break;
                if (key == "clips" && !ClipperService.Enabled)
                    continue;
                if (!PanelActions.TryGetValue(key, out string? action))
                    continue;
                try
                {
                    _action(action);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("SessionDock", $"The pinned panel '{key}' could not be restored: " + ex.Message);
                }
            }
        }
        finally
        {
            _restoringPinned = false;
        }
        App.Logger.WriteLine("SessionDock", $"Restored {pinned.Length} pinned panel(s)");
    }

    private void StartDockTransition(bool opening, bool animate, bool playSound)
    {
        DetachDockTransition();
        DockSurface.IsHitTestVisible = opening;
        if (!animate || DockReducedMotion || !IsVisible || (!opening && DockBackdrop.Opacity <= 0.001))
        {
            StartDockFeedback(opening, playSound);
            FinishDockTransition();
            return;
        }

        double opacity = DockBackdrop.Opacity;
        Vector edge = DockEdgeDirection * 28;
        Vector from = opening && opacity <= 0.001 ? edge : new Vector(DockCommandMotion.X, DockCommandMotion.Y);
        Vector to = opening ? default : edge;
        TimeSpan duration = opening ? EntranceLength : ExitLength;
        EasingMode easing = opening ? EasingMode.EaseOut : EasingMode.EaseInOut;
        DoubleAnimation fade = DeckAnimation(opacity, opening ? 1 : 0, duration, easing);
        _dockTransition = fade;

        Wpf.Ui.Animations.RenderReady.Run(this, () =>
        {
            if (_closed || !ReferenceEquals(_dockTransition, fade))
                return;
            _dockTransitionClock = fade.CreateClock();
            _dockTransitionClock.Completed += OnDockTransitionCompleted;
            DockBackdrop.ApplyAnimationClock(OpacityProperty, _dockTransitionClock);
            DockCommands.ApplyAnimationClock(OpacityProperty, _dockTransitionClock);
            DockCommandMotion.BeginAnimation(TranslateTransform.XProperty, DeckAnimation(from.X, to.X, duration, easing));
            DockCommandMotion.BeginAnimation(TranslateTransform.YProperty, DeckAnimation(from.Y, to.Y, duration, easing));
            StartDockFeedback(opening, playSound);
            Wpf.Ui.Animations.RenderReady.Hold(this, duration);
        });
    }

    private void StartDockFeedback(bool opening, bool playSound)
    {
        if (playSound)
            _ = KeystrokeAudioService.PlayDockTransitionAsync(opening);
        if (opening)
            IntroduceGameCards();
    }

    private void OnDockTransitionCompleted(object? sender, EventArgs e)
    {
        if (ReferenceEquals(_dockTransitionClock, sender))
            FinishDockTransition();
    }

    private void DetachDockTransition()
    {
        _dockTransition = null;
        if (_dockTransitionClock != null)
        {
            _dockTransitionClock.Completed -= OnDockTransitionCompleted;
            _dockTransitionClock = null;
        }
    }

    private void FinishDockTransition()
    {
        DetachDockTransition();
        double opacity = _opened ? 1 : 0;
        DockBackdrop.Opacity = opacity;
        DockCommands.Opacity = opacity;
        DockBackdrop.BeginAnimation(OpacityProperty, null);
        DockCommands.BeginAnimation(OpacityProperty, null);
        DockCommandMotion.BeginAnimation(TranslateTransform.XProperty, null);
        DockCommandMotion.BeginAnimation(TranslateTransform.YProperty, null);
        if (_closed)
            return;
        if (_opened)
        {
            Settle();
            return;
        }
        _anchor?.Dispose();
        _anchor = null;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxWindowInterop.ReleaseFocusAnchor();
        if (IsVisible)
            Hide();
        StartPrewarm();
    }

    private static OverlayDockSide CurrentSide =>
        App.Settings.Prop.OverlayLayout is { DockSideways: true } layout ? layout.DockSide : OverlayDockSide.None;

    private OverlayDockSide VisualSide => _appliedSide ?? OverlayDockSide.None;

    private static int DockExtent(RobloxWindowRect bounds) => CurrentSide == OverlayDockSide.None ? bounds.Width : bounds.Height;

    private bool ApplyOrientation()
    {
        OverlayDockSide side = CurrentSide;
        bool top = App.Settings.Prop.OverlayLayout?.DockTopEdge == true;
        if (_appliedSide == side && _appliedTopEdge == top)
            return false;
        bool axisChanged = _appliedSide != side;
        _appliedSide = side;
        _appliedTopEdge = top;
        bool sideways = side != OverlayDockSide.None;
        if (axisChanged)
            ArrangeDockAxis(sideways);
        ArrangeDeck(side, top);
        _availableWidth = 0;
        return true;
    }

    private void ArrangeDockAxis(bool vertical)
    {
        Orientation flow = vertical ? Orientation.Vertical : Orientation.Horizontal;
        if (Pill.Parent is FrameworkElement host)
        {
            host.LayoutTransform = Transform.Identity;
            host.HorizontalAlignment = vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            host.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        }
        Pill.Width = vertical ? DockHeight : double.NaN;
        Pill.Height = vertical ? double.NaN : DockHeight;
        Pill.Padding = vertical ? new Thickness(0, 14, 0, 12) : new Thickness(14, 0, 12, 0);
        PillLayout.VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        PillLayout.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        SwapAxis(PillLayout, vertical);
        SwapAxis(DockContent, vertical);
        DockContent.VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        DockContent.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        DockScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        DockScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        DockScroll.ScrollToHome();
        foreach (FrameworkElement divider in new FrameworkElement[] { ProfileDivider, RobuxDivider, GameDivider, ActionsDivider })
        {
            divider.Width = vertical ? 30 : 1;
            divider.Height = vertical ? 1 : 30;
            divider.Margin = vertical ? new Thickness(0, 10, 0, 10) : new Thickness(10, 0, 10, 0);
            divider.HorizontalAlignment = vertical ? HorizontalAlignment.Center : ReferenceEquals(divider, GameDivider) ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            divider.VerticalAlignment = vertical && ReferenceEquals(divider, GameDivider) ? VerticalAlignment.Top : VerticalAlignment.Center;
        }
        Visibility text = vertical ? Visibility.Collapsed : Visibility.Visible;
        ProfileText.Visibility = text;
        ProfileChevron.Visibility = text;
        RobuxText.Visibility = text;
        RobuxChevron.Visibility = text;
        GameText.Visibility = text;
        GameChevron.Visibility = text;
        ProfileAvatarHost.Margin = vertical ? new Thickness(0) : new Thickness(0, 0, 12, 0);
        RobuxGlyph.Margin = vertical ? new Thickness(0) : new Thickness(0, 0, 6, 0);
        GamePicture.Margin = vertical ? new Thickness(0) : new Thickness(0, 0, 12, 0);
        ProfileCard.HorizontalAlignment = HorizontalAlignment.Center;
        RobuxCard.HorizontalAlignment = HorizontalAlignment.Center;
        GameCard.HorizontalAlignment = HorizontalAlignment.Center;
        ActionButtons.Orientation = flow;
        ActionButtons.Margin = vertical ? new Thickness(0, 6, 0, 6) : new Thickness(6, 0, 6, 0);
        ActionButtons.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (object child in ActionButtons.Children)
            if (child is FrameworkElement button)
                button.Margin = vertical ? new Thickness(0, 2, 0, 2) : new Thickness(2, 0, 2, 0);
        TrailingButtons.Orientation = flow;
        TrailingButtons.HorizontalAlignment = HorizontalAlignment.Center;
        CloseButton.Margin = vertical ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    private static void SwapAxis(Grid grid, bool vertical)
    {
        int count = Math.Max(grid.ColumnDefinitions.Count, grid.RowDefinitions.Count);
        List<GridLength> lengths = new(count);
        foreach (ColumnDefinition column in grid.ColumnDefinitions)
            lengths.Add(column.Width);
        foreach (RowDefinition row in grid.RowDefinitions)
            lengths.Add(row.Height);
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        foreach (GridLength length in lengths)
        {
            if (vertical)
                grid.RowDefinitions.Add(new RowDefinition { Height = length });
            else
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = length });
        }
        foreach (UIElement child in grid.Children)
        {
            int index = Math.Max(Grid.GetColumn(child), Grid.GetRow(child));
            Grid.SetColumn(child, vertical ? 0 : index);
            Grid.SetRow(child, vertical ? index : 0);
        }
    }

    public static readonly CustomPopupPlacementCallback ToolTipPlacement = PlaceToolTip;

    private static CustomPopupPlacement[] PlaceToolTip(Size popupSize, Size targetSize, Point offset)
    {
        OverlayDockSide side = ActiveInstance?.VisualSide ?? CurrentSide;
        if (side == OverlayDockSide.None)
        {
            if (App.Settings.Prop.OverlayLayout?.DockTopEdge == true)
                return [new CustomPopupPlacement(new Point((targetSize.Width - popupSize.Width) / 2, targetSize.Height + 6), PopupPrimaryAxis.Horizontal)];
            return Voidstrap.UI.OverlayToolTipPlacement.Above(popupSize, targetSize, offset);
        }
        double top = (targetSize.Height - popupSize.Height) / 2;
        CustomPopupPlacement after = new(new Point(targetSize.Width + 6, top), PopupPrimaryAxis.Vertical);
        CustomPopupPlacement before = new(new Point(-popupSize.Width - 6, top), PopupPrimaryAxis.Vertical);
        return side == OverlayDockSide.Left ? [after, before] : [before, after];
    }

    private void FitWidth()
    {
        bool orientationChanged = ApplyOrientation();
        bool sideways = _appliedSide is OverlayDockSide.Left or OverlayDockSide.Right;
        bool changed = FitDeckAndCommands(sideways, orientationChanged);
        if (!changed && !_fitAnchorPending)
            return;
        if (_anchor != null)
        {
            _fitAnchorPending = false;
            _anchor?.Refresh();
            ApplyLinuxDockShape();
        }
        else
            _fitAnchorPending = true;
    }

    private double PillLength(bool vertical) => vertical ? Pill.DesiredSize.Height : Pill.DesiredSize.Width;

    private void SetPillScale(double scale)
    {
        double current = Pill.LayoutTransform is ScaleTransform existing ? existing.ScaleX : 1.0;
        if (Math.Abs(current - scale) < 0.005)
            return;
        Pill.LayoutTransform = Math.Abs(scale - 1.0) > 0.005 ? new ScaleTransform(scale, scale) : Transform.Identity;
    }

    private void OnTrackerChanged(object? sender, RobloxWindowRect bounds)
    {
        if (_closed)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnTrackerChanged(sender, bounds)));
            return;
        }
        if (_showingDockWindow)
            return;
        if (_opened && !bounds.Valid)
        {
            SuspendDock();
            return;
        }
        if (bounds.Valid && (DockExtent(bounds) != _availableWidth || DockDepth(bounds) != _availableDepth))
            FitWidth();
        if (_opened && bounds.Hwnd != IntPtr.Zero)
            _gameWindow = bounds.Hwnd;
        if (_opened && (!bounds.Foreground || GameWindowClosed))
        {
            if (_focusLoss == null)
            {
                _focusLoss = new DispatcherTimer(DispatcherPriority.Input) { Interval = FocusLossGrace };
                _focusLoss.Tick += OnFocusLossTick;
            }
            if (!_focusLoss.IsEnabled)
                _focusLoss.Start();
            return;
        }
        _focusLoss?.Stop();
        if (!_opened && !_pickerSuspended && _resumeOnFocus && bounds.Valid && bounds.Foreground && !_resumeQueued && RobloxWindowTracker.IsRobloxWindowActive())
        {
            _resumeQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ResumeDock));
        }
        _dimmer?.Place(bounds);
        if (PopoutOpen)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(PlacePopout));
        if (Voidstrap.Utility.Platform.UsesLinuxHost && IsNowPlayingOpen)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => UpdateNowPlayingVisibility(reposition: true)));
    }

    private bool _dimmerFrameHooked;

    private void ShowDimmer()
    {
        if (_dimmer == null)
        {
            _dimmer = new SessionDimmer();
            _dimmer.Clicked += OnDimmerClicked;
            _dimmerFade = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _dimmerFade.Tick += DimmerFade_Tick;
        }
        if (!_dimmer.IsVisible)
            _dimmer.Show(RobloxWindowTracker.Current);
        double target = _screenDragDimOverride ? Math.Min(0.10, ResolveConfiguredDimmerOpacity()) : ResolveConfiguredDimmerOpacity();
        FadeDimmer(target);
    }

    private void RaiseAboveDimmer(Window? active = null)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost || !NowPlayingPopup.IsOpen)
            RaiseDockWindow(this);
        if (_islandWindow is { IsVisible: true })
            RaiseDockWindow(_islandWindow);
        foreach (SessionPanelWindow panel in _panels.Values)
            if (!ReferenceEquals(panel, active))
                RaiseDockWindow(panel);
        if (!ReferenceEquals(_popout, active))
            RaiseDockWindow(_popout);
        RaiseDockWindow(active);
        RaiseDockWindow(_deckJoinDialog);
    }

    private static void RaiseDockWindow(Window? window)
    {
        if (window is not { IsVisible: true })
            return;
        if (PortableOverlay.Active)
            PortableOverlay.Raise(window);
        else if (Voidstrap.Utility.Platform.IsWindows)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
                SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }

    private void FadeDimmer(double target)
    {
        if (_dimmer == null || _dimmerFade == null)
            return;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            CompositionTarget.Rendering -= OnLinuxDimmerFrame;
            _linuxDimmerFade.BeginAnimation(TranslateTransform.YProperty, null);
            _linuxDimmerGeneration++;
        }
        _dimmerFrom = _dimmerAlpha;
        _dimmerTarget = target;
        if (Math.Abs(_dimmerFrom - target) < 0.005)
        {
            UnhookDimmerFrame();
            _dimmerFade.Stop();
            SetDimmerAlpha(target);
            if (target == 0)
                ParkDimmer();
            return;
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            int generation = _linuxDimmerGeneration;
            TimeSpan duration = TimeSpan.FromMilliseconds(DimmerFadeMs);
            _dimmerFade.Stop();
            Wpf.Ui.Animations.RenderReady.Run(
                this,
                () =>
                {
                    if (_closed || _dimmerFade == null || generation != _linuxDimmerGeneration)
                        return;
                    _linuxDimmerFade.Y = target;
                    DoubleAnimation fade = new(_dimmerFrom, target, duration)
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
                        FillBehavior = FillBehavior.Stop,
                    };
                    fade.Completed += (_, _) => FinishLinuxDimmerFade(generation);
                    CompositionTarget.Rendering += OnLinuxDimmerFrame;
                    Wpf.Ui.Animations.RenderReady.Hold(this, duration);
                    _linuxDimmerFade.BeginAnimation(TranslateTransform.YProperty, fade);
                    _dimmerFade.Stop();
                    _dimmerFade.Interval = duration + TimeSpan.FromMilliseconds(1500);
                    _dimmerFade.Start();
                }
            );
            return;
        }
        _dimmerFadeStarted = Environment.TickCount64;
        if (!_dimmerFrameHooked)
        {
            CompositionTarget.Rendering += OnDimmerFrame;
            _dimmerFrameHooked = true;
        }
    }

    private void OnDimmerFrame(object? sender, EventArgs e)
    {
        double progress = Math.Clamp((Environment.TickCount64 - _dimmerFadeStarted) / DimmerFadeMs, 0, 1);
        double eased = progress < 0.5 ? 2 * progress * progress : 1 - Math.Pow(-2 * progress + 2, 2) / 2;
        SetDimmerAlpha(_dimmerFrom + (_dimmerTarget - _dimmerFrom) * eased);
        if (progress < 1)
            return;
        UnhookDimmerFrame();
        if (_dimmerTarget == 0)
            ParkDimmer();
    }

    private void UnhookDimmerFrame()
    {
        if (!_dimmerFrameHooked)
            return;
        CompositionTarget.Rendering -= OnDimmerFrame;
        _dimmerFrameHooked = false;
    }

    private void OnLinuxDimmerFrame(object? sender, EventArgs e) => SetDimmerAlpha(_linuxDimmerFade.Y);

    private void FinishLinuxDimmerFade(int generation)
    {
        if (generation != _linuxDimmerGeneration)
            return;
        _linuxDimmerGeneration++;
        CompositionTarget.Rendering -= OnLinuxDimmerFrame;
        _linuxDimmerFade.BeginAnimation(TranslateTransform.YProperty, null);
        _dimmerFade?.Stop();
        SetDimmerAlpha(_dimmerTarget);
        if (_dimmerTarget == 0)
            ParkDimmer();
    }

    private void DimmerFade_Tick(object? sender, EventArgs e)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            FinishLinuxDimmerFade(_linuxDimmerGeneration);
            return;
        }
        double progress = Math.Clamp((Environment.TickCount64 - _dimmerFadeStarted) / DimmerFadeMs, 0, 1);
        double eased = progress < 0.5 ? 2 * progress * progress : 1 - Math.Pow(-2 * progress + 2, 2) / 2;
        SetDimmerAlpha(_dimmerFrom + (_dimmerTarget - _dimmerFrom) * eased);
        if (progress < 1)
            return;
        _dimmerFade?.Stop();
        if (_dimmerTarget == 0)
            ParkDimmer();
    }

    private void SetDimmerAlpha(double opacity)
    {
        _dimmerAlpha = Math.Clamp(opacity, 0, 1);
        _dimmer?.SetOpacity(_dimmerAlpha);
    }

    private void ParkDimmer()
    {
        if (_dimmer == null || _opened)
            return;
        _dimmer.Hide();
    }

    private void HideDimmerNow()
    {
        if (_dimmer == null || _dimmerFade == null)
            return;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            CompositionTarget.Rendering -= OnLinuxDimmerFrame;
            _linuxDimmerFade.BeginAnimation(TranslateTransform.YProperty, null);
            _linuxDimmerGeneration++;
        }
        UnhookDimmerFrame();
        _dimmerFade.Stop();
        _dimmerTarget = 0;
        SetDimmerAlpha(0);
        ParkDimmer();
    }

    private void DestroyDimmer()
    {
        UnhookDimmerFrame();
        _linuxDimmerGeneration++;
        CompositionTarget.Rendering -= OnLinuxDimmerFrame;
        _linuxDimmerFade.BeginAnimation(TranslateTransform.YProperty, null);
        if (_dimmerFade != null)
        {
            _dimmerFade.Stop();
            _dimmerFade.Tick -= DimmerFade_Tick;
            _dimmerFade = null;
        }
        if (_dimmer != null)
            _dimmer.Clicked -= OnDimmerClicked;
        _dimmer?.Dispose();
        _dimmer = null;
        _dimmerAlpha = 0;
    }

    private void StartRefresh()
    {
        if (_closed || _data == null)
            return;
        CancelRefresh();
        _refreshCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _lastRefreshUtc = DateTime.UtcNow;
        ActivityData data = _data;
        CancellationToken token = _refreshCts.Token;
        _refreshTask = PortableOverlay.RunAsync(this, () => RefreshServerAsync(data, token));
    }

    private void CancelRefresh()
    {
        CancellationTokenSource? cts = _refreshCts;
        _refreshCts = null;
        _refreshTask = null;
        if (cts == null)
            return;
        cts.Cancel();
        cts.Dispose();
    }

    private async Task RefreshServerAsync(ActivityData data, CancellationToken token)
    {
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            Task<string?> location = data.QueryServerLocation(timeout.Token);
            Task<ServerStartLookup> uptime = data.ServerStartedUtc.HasValue
                ? Task.FromResult(new ServerStartLookup(ServerStartStatus.Found, data.ServerStartedUtc.Value))
                : VoidstrapMatchmaker.GetServerStartAsync(data.PlaceId, data.JobId, timeout.Token);
            Task<(int Current, int Max, int GameTotal, bool ServerFound)> players = _activity.GetServerPlayerStatsAsync();
            try
            {
                await Task.WhenAll(location, uptime, players).WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine("SessionDock", "Some server details are unavailable: " + ex.Message);
            }
            if (_closed || token.IsCancellationRequested || !ReferenceEquals(_data, data))
                return;
            if (location.IsCompletedSuccessfully)
                _location = location.Result ?? Strings.OverlayDiagnostics_Unavailable;
            if (uptime.IsCompletedSuccessfully && uptime.Result.Status == ServerStartStatus.Found)
                _serverStarted = uptime.Result.StartedUtc;
            if (players.IsCompletedSuccessfully)
            {
                var count = players.Result;
                _players =
                    count.Current > 0
                        ? count.Max > 0
                            ? $"{count.Current}/{count.Max}"
                            : count.Current.ToString(Locale.CurrentCulture)
                        : Strings.OverlayDiagnostics_Unavailable;
            }
            UpdateReadout();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Server information could not be loaded: " + ex.Message);
        }
    }

    private void OnClock(object? sender, EventArgs e)
    {
        if (!_activity.InGame)
        {
            HideDock();
            return;
        }
        if (_appliedSide != CurrentSide)
            RefreshLayoutLive();
        UpdateReadout();
        if (PopoutOpen && _popoutView == PopoutView.Server && _data is { } data && !_friendsRefreshing && DateTime.UtcNow - _friendsLoadedUtc >= FriendsInterval)
        {
            _friendsRefreshing = true;
            _ = PortableOverlay.RunAsync(this, () => RefreshFriendsQuietlyAsync(data));
        }
    }

    private async Task RefreshFriendsQuietlyAsync(ActivityData data)
    {
        try
        {
            await LoadFriendsAsync(data);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Friends in this server could not be refreshed: " + ex.Message);
        }
        finally
        {
            _friendsLoadedUtc = DateTime.UtcNow;
            _friendsRefreshing = false;
        }
    }

    private void UpdateReadout()
    {
        ActivityData? data = _data;
        if (data == null || _closed)
            return;
        _serverStarted ??= data.ServerStartedUtc;
        SetClock(SessionClock, data.TimeJoined == default ? "0:00" : FormatClock(DateTime.Now - data.TimeJoined));
        SetClock(ServerClock, _serverStarted.HasValue ? FormatClock(DateTimeOffset.UtcNow - _serverStarted.Value) : "--");
        if (!PopoutOpen)
            return;
        string uptime = _serverStarted.HasValue
            ? ServerInformationViewModel.FormatUptime(DateTimeOffset.UtcNow - _serverStarted.Value)
            : Strings.OverlayDiagnostics_Unavailable;
        if (_serverType.Length == 0)
            _serverType = data.ServerType.ToConnectedString();
        SetText(BannerTitle, GameTitle.Text);
        SetText(BannerSubtitle, _serverType);
        SetText(
            ServerReadout,
            string.Format(Strings.Ui_Session_ServerReadout, _location, uptime, _players.Length == 0 ? Strings.OverlayDiagnostics_Unavailable : _players)
        );
    }

    private static string FormatClock(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes}:{span.Seconds:00}";
    }

    private void SetClock(TextBlock clock, string text)
    {
        if (string.Equals(clock.Text, text, StringComparison.Ordinal))
            return;
        bool lengthChanged = clock.Text.Length != text.Length;
        clock.Text = text;
        if (!lengthChanged)
            return;
        _fitAnchorPending = true;
        QueueFitWidth();
    }

    private void DockScroll_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (VisualSide != OverlayDockSide.None)
        {
            if (DockScroll.ScrollableHeight <= 0)
                return;
            DockScroll.ScrollToVerticalOffset(Math.Clamp(DockScroll.VerticalOffset - e.Delta, 0, DockScroll.ScrollableHeight));
            e.Handled = true;
            return;
        }
        if (DockScroll.ScrollableWidth <= 0)
            return;
        DockScroll.ScrollToHorizontalOffset(Math.Clamp(DockScroll.HorizontalOffset - e.Delta, 0, DockScroll.ScrollableWidth));
        e.Handled = true;
    }

    private void OnPillSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (VisualSide == OverlayDockSide.None ? e.WidthChanged : e.HeightChanged)
            QueueFitWidth();
    }

    private void QueueFitWidth()
    {
        if (_closed || _fitWidthQueued)
            return;
        _fitWidthQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunQueuedFitWidth));
    }

    private void RunQueuedFitWidth()
    {
        _fitWidthQueued = false;
        if (!_closed)
            FitWidth();
    }

    private static void SetText(TextBlock block, string text)
    {
        if (!string.Equals(block.Text, text, StringComparison.Ordinal))
            block.Text = text;
    }

    // Your avatar and name open your profile in the popout above the dock, a second click closes it again
    private void ProfileCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopout(PopoutView.Profile);
    }

    private void RobuxCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        try
        {
            TogglePopout(PopoutView.Robux);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your Robux purchases could not be opened: " + ex.Message);
        }
    }

    private void GameCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopout(PopoutView.Server);
    }

    // Two quick beats, like a pulse: up, back, a smaller second beat, then rest until the next tick
    private static DoubleAnimationUsingKeyFrames CreateDotBeat()
    {
        DoubleAnimationUsingKeyFrames beat = new() { Duration = TimeSpan.FromMilliseconds(520) };
        beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        beat.KeyFrames.Add(
            new EasingDoubleKeyFrame(
                1.28,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)),
                new QuadraticEase { EasingMode = EasingMode.EaseOut }
            )
        );
        beat.KeyFrames.Add(
            new EasingDoubleKeyFrame(
                1.0,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230)),
                new QuadraticEase { EasingMode = EasingMode.EaseIn }
            )
        );
        beat.KeyFrames.Add(
            new EasingDoubleKeyFrame(
                1.14,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(330)),
                new QuadraticEase { EasingMode = EasingMode.EaseOut }
            )
        );
        beat.KeyFrames.Add(
            new EasingDoubleKeyFrame(
                1.0,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520)),
                new QuadraticEase { EasingMode = EasingMode.EaseIn }
            )
        );
        return beat;
    }

    private static AnimationTimeline Smooth(AnimationTimeline timeline)
    {
        Timeline.SetDesiredFrameRate(timeline, 60);
        timeline.Freeze();
        return timeline;
    }

    private static AnimationTimeline Frozen(AnimationTimeline timeline)
    {
        // A low frame rate is plenty for a 10 pixel dot and keeps the cost of each beat tiny
        Timeline.SetDesiredFrameRate(timeline, 20);
        timeline.Freeze();
        return timeline;
    }

    private void StartHeartbeat()
    {
        if (_closed || DockReducedMotion || Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        if (_heartbeat == null)
        {
            _heartbeat = new DispatcherTimer(DispatcherPriority.Background) { Interval = HeartbeatInterval };
            _heartbeat.Tick += OnHeartbeat;
        }
        _heartbeat.Start();
        OnHeartbeat(null, EventArgs.Empty);
    }

    private void StopHeartbeat()
    {
        _heartbeat?.Stop();
        PulseRing.BeginAnimation(OpacityProperty, null);
        PulseRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PulseRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PulseDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PulseDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PulseRing.Opacity = 0;
    }

    // Between beats nothing animates and nothing is redrawn; each beat lasts under a second
    private void OnHeartbeat(object? sender, EventArgs e)
    {
        if (_closed || !_opened || !IsVisible)
            return;
        Wpf.Ui.Animations.RenderReady.Hold(this, TimeSpan.FromMilliseconds(900));
        PulseRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, RingGrow);
        PulseRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, RingGrow);
        PulseRing.BeginAnimation(OpacityProperty, RingFade);
        PulseDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, DotBeat);
        PulseDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, DotBeat);
    }

    private bool PopoutOpen => _popout is { IsVisible: true };

    // The popout lives in its own opaque window above the dock. Drawn inside the dock it made the dock a large
    // transparent window that Windows renders in software, which made every hover and update stutter.
    private void DetachServerPanel()
    {
        if (ProfilePanel.Parent is Panel profileParent)
            profileParent.Children.Remove(ProfilePanel);
        ProfilePanel.Visibility = Visibility.Visible;
        if (RobuxPanel.Parent is Panel robuxParent)
            robuxParent.Children.Remove(RobuxPanel);
        RobuxPanel.Visibility = Visibility.Visible;
        if (ServerPanel.Parent is Panel parent)
            parent.Children.Remove(ServerPanel);
        ServerPanel.Margin = new Thickness(0);
        ServerPanel.BorderThickness = new Thickness(0);
        ServerPanel.CornerRadius = new CornerRadius(0);
        ServerPanel.Visibility = Visibility.Visible;
        if (ServerPanel.Child is Panel content)
        {
            foreach (UIElement child in content.Children)
            {
                if (child is Border layer)
                    layer.CornerRadius = new CornerRadius(0);
            }
        }
    }

    private void ToggleServerPanel() => TogglePopout(PopoutView.Server);

    // The same popout shows either the server or your profile; clicking the one already shown closes it,
    // clicking the other switches it in place
    private void TogglePopout(PopoutView view)
    {
        if (_closed)
            return;
        if (PopoutOpen && _popoutView == view)
        {
            HidePopout();
            return;
        }
        _popoutView = view;
        ShowPopout();
    }

    private void ShowPopout()
    {
        if (_closed || !_opened)
            return;
        if (_popout == null)
        {
            _popout = new Window
            {
                Title = "Session server",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = Pill.ActualWidth > 0 ? Pill.ActualWidth : 900,
                Height = PopoutHeight,
                Content = ServerPanel,
                FontFamily = FontFamily,
            };
            PortableOverlay.Prepare(_popout);
            _popout.SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            _popout.SourceInitialized += OnPopoutSourceInitialized;
            _popout.IsVisibleChanged += OnDeckWindowVisibilityChanged;
            if (PortableOverlay.Active)
            {
                _popout.PreviewKeyDown += OnDockKey;
                _popout.PreviewMouseDown += OnPopoutPointerDown;
            }
        }
        object view = _popoutView switch
        {
            PopoutView.Profile => ProfilePanel,
            PopoutView.Robux => RobuxPanel,
            _ => ServerPanel,
        };
        if (!ReferenceEquals(_popout.Content, view))
            _popout.Content = view;
        GameChevron.Text = _popoutView == PopoutView.Server ? "\uE70D" : "\uE70E";
        ProfileChevron.Text = _popoutView == PopoutView.Profile ? "\uE70D" : "\uE70E";
        RobuxChevron.Text = _popoutView == PopoutView.Robux ? "\uE70D" : "\uE70E";
        MarkOpenCard(_popoutView switch
        {
            PopoutView.Profile => ProfileCard,
            PopoutView.Robux => RobuxCard,
            _ => GameCard,
        });
        UpdateReadout();
        bool wasVisible = _popout.IsVisible;
        try
        {
            if (PortableOverlay.Active)
            {
                if (!PlacePortablePopout(_popout))
                {
                    HidePopout();
                    return;
                }
            }
            else
            {
                _popout.Show();
            }
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteLine("SessionDock", "The server popout could not be shown: " + ex.Message);
            return;
        }
        if (!PortableOverlay.Active)
        {
            if (!wasVisible)
                StartPopoutSlide();
            PlacePopout();
        }
        UpdateNowPlayingVisibility();
        RaiseAboveDimmer(_popout);
        if (_popoutView == PopoutView.Profile)
        {
            _ = PortableOverlay.RunAsync(this, LoadProfileDetailsAsync);
            return;
        }
        if (_popoutView == PopoutView.Robux)
        {
            _ = PortableOverlay.RunAsync(this, LoadRobuxPurchasesAsync);
            return;
        }
        UpdateReadout();
        _ = PortableOverlay.RunAsync(this, LoadPopoutAsync);
    }

    // Fills the profile view: names, pictures, account details and counts, kept for a few minutes
    private async Task LoadProfileDetailsAsync()
    {
        if (_profileInfo != null)
            ShowProfileDetails(_profileInfo);
        else
        {
            ProfileStatus.Text = "Loading your profile";
            ProfileStatus.Visibility = Visibility.Visible;
            if (ProfileAccountText.Parent is UIElement account)
                account.Visibility = Visibility.Collapsed;
            if (ProfileSocialText.Parent is UIElement social)
                social.Visibility = Visibility.Collapsed;
        }
        if (_profileInfoLoading || (_profileInfo != null && DateTime.UtcNow - _profileInfoUtc < TimeSpan.FromMinutes(5)))
            return;
        _profileInfoLoading = true;
        try
        {
            (RobloxChatStatus status, RobloxProfileInfo? info) = await RobloxProfile.GetMineAsync(_lifetimeToken);
            if (_closed)
                return;
            if (info == null)
            {
                if (_profileInfo == null)
                {
                    await Dispatcher.InvokeAsync(() =>
                        ProfileStatus.Text = status switch
                        {
                            RobloxChatStatus.NotSignedIn => "Sign in to Roblox to see your profile.",
                            RobloxChatStatus.SignInExpired => "Your Roblox sign in expired, sign in again to see your profile.",
                            _ => "Your profile could not be loaded right now.",
                        }
                    );
                }
                return;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed)
                    return;
                _profileInfo = info;
                _profileInfoUtc = DateTime.UtcNow;
                ShowProfileDetails(info);
            });
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your profile could not be loaded: " + ex.Message);
        }
        finally
        {
            _profileInfoLoading = false;
        }
    }

    private void ShowProfileDetails(RobloxProfileInfo info)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        ProfileStatus.Visibility = Visibility.Collapsed;
        if (ProfileAccountText.Parent is UIElement account)
            account.Visibility = Visibility.Visible;
        if (ProfileSocialText.Parent is UIElement social)
            social.Visibility = Visibility.Visible;
        ProfileBannerName.Text = info.DisplayName.Length > 0 ? info.DisplayName : info.Name;
        ProfileBannerHandle.Text = "@" + info.Name + (info.Premium == true ? "  ·  Premium" : string.Empty);
        ProfileVerified.Visibility = info.Verified ? Visibility.Visible : Visibility.Collapsed;
        string joined = info.Created is DateTimeOffset created
            ? created.LocalDateTime.ToString("d MMM yyyy", culture) + " (" + AccountAge(created) + ")"
            : "Unavailable";
        ProfileAccountText.Text =
            "User ID: "
            + info.UserId.ToString(CultureInfo.InvariantCulture)
            + "\nJoined: "
            + joined
            + "\nRobux: "
            + (info.Robux is long robux ? robux.ToString("N0", culture) : "Unavailable")
            + "\nPremium: "
            + (info.Premium is bool premium ? (premium ? "Yes" : "No") : "Unavailable");
        ProfileSocialText.Text =
            "Friends: "
            + Count(info.Friends)
            + "\nFollowers: "
            + Count(info.Followers)
            + "\nFollowing: "
            + Count(info.Following)
            + "\nPlaying: "
            + (string.IsNullOrWhiteSpace(GameTitle.Text) ? "Roblox" : GameTitle.Text);
        string about = info.Description.Trim();
        ProfileAboutText.Text = about;
        ProfileAboutText.Visibility = about.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = LoadProfilePicturesAsync(info);
    }

    private async Task LoadProfilePicturesAsync(RobloxProfileInfo info)
    {
        try
        {
            Task<System.Windows.Media.Imaging.BitmapSource?> headshotTask = Voidstrap.Utility.SafeImaging.FromHttpAsync(
                info.HeadshotUrl,
                144,
                _lifetimeToken
            );
            Task<System.Windows.Media.Imaging.BitmapSource?> bannerTask = info.BackgroundUrl.Length > 0
                ? Voidstrap.Utility.SafeImaging.FromHttpAsync(info.BackgroundUrl, 768, _lifetimeToken)
                : Task.FromResult<System.Windows.Media.Imaging.BitmapSource?>(null);
            await Task.WhenAll(headshotTask, bannerTask);
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed || !ReferenceEquals(_profileInfo, info))
                    return;
                if (ProfileHeadshotBrush.ImageSource == null)
                    ProfileHeadshotBrush.ImageSource = headshotTask.Result;
                if (ProfileBannerBrush.ImageSource == null)
                    ProfileBannerBrush.ImageSource = bannerTask.Result;
            });
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Profile images could not be loaded: " + ex.Message);
        }
    }

    private static string Count(long? value)
    {
        if (value is not long number)
            return "Unavailable";
        CultureInfo culture = CultureInfo.CurrentCulture;
        return number >= 1_000_000 ? (number / 1_000_000d).ToString("0.#", culture) + "M"
            : number >= 10_000 ? (number / 1_000d).ToString("0.#", culture) + "K"
            : number.ToString("N0", culture);
    }

    private static string AccountAge(DateTimeOffset created)
    {
        double days = (DateTimeOffset.UtcNow - created).TotalDays;
        int years = (int)(days / 365.25);
        if (years >= 1)
            return years == 1 ? "1 year" : years + " years";
        int months = (int)(days / 30.44);
        if (months >= 1)
            return months == 1 ? "1 month" : months + " months";
        int whole = Math.Max(0, (int)days);
        return whole == 1 ? "1 day" : whole + " days";
    }

    private string? ProfileLink =>
        _profileInfo is { UserId: > 0 } info
            ? RobloxProfileLink.Build(info.UserId)
            : null;

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileLink is not { } link || TaskbarJumpList.TryShowProfileInOpenWindow(_profileInfo?.UserId ?? 0))
            return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your profile could not be opened: " + ex.Message);
        }
    }

    private void CopyProfile_Click(object sender, RoutedEventArgs e) => _ = PortableOverlay.RunAsync(this, () => CopyProfileAsync());

    private async Task CopyProfileAsync()
    {
        if (ProfileLink is not { } link)
            return;
        try
        {
            if (!await Voidstrap.Utility.ClipboardService.SetTextAsync(link))
                return;
            CopyProfileButton.Content = "Copied";
            await Task.Delay(1200);
            if (!_closed)
                CopyProfileButton.Content = "Copy profile link";
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your profile link could not be copied: " + ex.Message);
        }
    }

    private void StartRobuxTimer()
    {
        if (_closed || _robuxTimer != null)
            return;
        _robuxTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
        _robuxTimer.Tick += OnRobuxTimerTick;
        _robuxTimer.Start();
    }

    private void OnRobuxTimerTick(object? sender, EventArgs e)
    {
        try
        {
            if (!_closed)
                _ = RefreshRobuxAsync();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your Robux timer failed: " + ex.Message);
        }
    }

    private async Task RefreshRobuxAsync()
    {
        if (_closed || _robuxRefreshing || _selfUserId <= 0)
            return;
        _robuxRefreshing = true;
        try
        {
            long? robux = await RobloxEconomy.GetRobuxAsync(_selfUserId, _lifetimeToken);
            if (_closed || robux is not long value)
                return;
            await Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (_closed)
                        return;
                    RobuxText.Text = value.ToString("N0", CultureInfo.CurrentCulture);
                    RobuxCard.Visibility = Visibility.Visible;
                    RobuxDivider.Visibility = Visibility.Visible;
                    QueueFitWidth();
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("SessionDock", "Your Robux balance could not be shown: " + ex.Message);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your Robux balance could not be loaded: " + ex.Message);
        }
        finally
        {
            _robuxRefreshing = false;
        }
    }

    private async Task LoadRobuxPurchasesAsync()
    {
        bool owns = false;
        try
        {
            _ = RefreshRobuxAsync();
            if (_closed)
                return;
            if (_selfUserId <= 0)
            {
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_SignIn, "Sign in to see purchases"));
                return;
            }

            long universeId = _data is { } data ? (data.UniverseId > 0 ? data.UniverseId : data.UniverseDetails?.Data?.Id ?? 0) : 0;
            long placeId = _data?.PlaceId ?? 0;
            if (universeId <= 0 && placeId <= 0)
            {
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_LoadFailed, "Could not load purchases"));
                return;
            }

            (long UniverseId, long PlaceId) key = (universeId, placeId);
            if (_robuxPurchasesCache != null && _robuxPurchasesCacheKey == key && DateTime.UtcNow - _robuxPurchasesUtc < TimeSpan.FromMinutes(2))
            {
                ShowRobuxPurchases(_robuxPurchasesCache);
                return;
            }

            if (_robuxPurchasesLoading)
                return;

            _robuxPurchasesLoading = true;
            owns = true;
            ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Misc2_Loading, "Loading..."));

            IReadOnlyList<RobloxPurchase>? purchases = await RobloxEconomy.GetGamePurchasesAsync(_selfUserId, universeId, placeId, _lifetimeToken);
            if (_closed || _popoutView != PopoutView.Robux)
                return;
            if (purchases == null)
            {
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_LoadFailed, "Could not load purchases"));
                return;
            }

            _robuxPurchasesCacheKey = key;
            _robuxPurchasesUtc = DateTime.UtcNow;
            _robuxPurchasesCache = purchases;
            ShowRobuxPurchases(purchases);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your game purchases could not be loaded: " + ex.Message);
            if (!_closed && _popoutView == PopoutView.Robux)
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_LoadFailed, "Could not load purchases"));
        }
        finally
        {
            if (owns)
                _robuxPurchasesLoading = false;
        }
    }

    private void ShowRobuxStatus(string message)
    {
        try
        {
            RobuxList.ItemsSource = null;
            RobuxList.Visibility = Visibility.Collapsed;
            RobuxCountText.Text = string.Empty;
            RobuxTotal.Visibility = Visibility.Collapsed;
            RobuxStatus.Text = message ?? string.Empty;
            RobuxStatus.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your Robux status could not be updated: " + ex.Message);
        }
    }

    private void ShowRobuxPurchases(IReadOnlyList<RobloxPurchase> purchases)
    {
        try
        {
            if (purchases == null || purchases.Count == 0)
            {
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_None, "No purchases in this game yet"));
                return;
            }

            string? gameIcon = _data?.UniverseDetails?.Thumbnail?.ImageUrl;
            List<RobuxPurchaseRow> rows = new(purchases.Count);
            long total = 0;
            foreach (RobloxPurchase purchase in purchases)
            {
                if (purchase == null)
                    continue;
                total = purchase.Amount > long.MaxValue - total ? long.MaxValue : total + purchase.Amount;
                string name = string.IsNullOrWhiteSpace(purchase.Name)
                    ? Res(Voidstrap.Resources.Strings.Ui_Session_Robux_DefaultName, "Purchase")
                    : purchase.Name;
                string typeLabel = FormatPurchaseType(purchase.Type);
                string when = string.Empty;
                try
                {
                    when = purchase.CreatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
                }
                catch
                {
                }
                string subtitle = string.IsNullOrEmpty(typeLabel) ? when : (string.IsNullOrEmpty(when) ? typeLabel : typeLabel + " · " + when);
                rows.Add(new RobuxPurchaseRow(
                    name,
                    subtitle,
                    purchase.Amount.ToString("N0", CultureInfo.CurrentCulture),
                    purchase.ImageUrl ?? gameIcon
                ));
            }

            if (rows.Count == 0)
            {
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_None, "No purchases in this game yet"));
                return;
            }

            RobuxStatus.Visibility = Visibility.Collapsed;
            RobuxList.ItemsSource = rows;
            RobuxList.Visibility = Visibility.Visible;
            RobuxCountText.Text = rows.Count == 1
                ? Res(Voidstrap.Resources.Strings.Ui_Session_Robux_OnePurchase, "1 purchase")
                : SafeFormat(
                    Voidstrap.Resources.Strings.Ui_Session_Robux_PurchaseCount,
                    "{0} purchases",
                    rows.Count.ToString("N0", CultureInfo.CurrentCulture)
                );
            RobuxTotalText.Text = total.ToString("N0", CultureInfo.CurrentCulture);
            RobuxTotal.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "Your game purchases could not be rendered: " + ex.Message);
            ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_LoadFailed, "Could not load purchases"));
        }
    }

    private static string Res(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string SafeFormat(string? format, string fallback, params object[] args)
    {
        string template = string.IsNullOrWhiteSpace(format) ? fallback : format;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            try
            {
                return string.Format(CultureInfo.InvariantCulture, fallback, args);
            }
            catch
            {
                return string.Join(" ", args);
            }
        }
    }

    private static string FormatPurchaseType(string type) => type switch
    {
        "DeveloperProduct" => Res(Voidstrap.Resources.Strings.Ui_Session_Robux_DeveloperProduct, "Developer Product"),
        "GamePass" => Res(Voidstrap.Resources.Strings.Ui_Session_Robux_GamePass, "Game Pass"),
        "PrivateServer" => Res(Voidstrap.Resources.Strings.Ui_Session_Robux_PrivateServer, "Private Server"),
        _ => type ?? string.Empty,
    };

    private double OpenCardTop()
    {
        Border card = _popoutView switch
        {
            PopoutView.Profile => ProfileCard,
            PopoutView.Robux => RobuxCard,
            _ => GameCard,
        };
        if (!card.IsVisible || !card.IsDescendantOf(this))
            return Pill.TransformToAncestor(this).Transform(new Point(0, 0)).Y - DockCommandMotion.Y;
        return card.TransformToAncestor(this).Transform(new Point(0, 0)).Y - DockCommandMotion.Y;
    }

    private void MarkOpenCard(Border? open)
    {
        foreach (Border card in new[] { ProfileCard, RobuxCard, GameCard })
        {
            if (ReferenceEquals(card, open))
                card.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            else
                card.ClearValue(Border.BackgroundProperty);
        }
    }

    private void HidePopout()
    {
        MarkOpenCard(null);
        GameChevron.Text = "\uE70E";
        ProfileChevron.Text = "\uE70E";
        RobuxChevron.Text = "\uE70E";
        if (_popout is { IsVisible: true } popout)
            popout.Hide();
        UpdateNowPlayingVisibility();
    }

    private void OnPopoutPointerDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_opened && _popout is { IsVisible: true })
            PortableOverlay.Focus(_popout);
    }

    private void OnPopoutSourceInitialized(object? sender, EventArgs e)
    {
        if (_popout == null)
            return;
        if (PortableOverlay.Active)
        {
            _popoutHandle = PortableOverlay.Handle(_popout);
            return;
        }
        _popoutHandle = new WindowInteropHelper(_popout).Handle;
        if (_popoutHandle == IntPtr.Zero)
            return;
        nint style = GetWindowLongPtrW(_popoutHandle, GwlExStyle);
        SetWindowLongPtrW(_popoutHandle, GwlExStyle, style | WsExNoActivate | WsExToolWindow);
        int round = 2;
        _ = DwmSetWindowAttribute(_popoutHandle, 33, ref round, sizeof(int));
        int disabled = 1;
        _ = DwmSetWindowAttribute(_popoutHandle, 3, ref disabled, sizeof(int));
        OverlayDiagnostics.RegisterOverlayHandle(_popoutHandle);
    }

    private void PlacePopout()
    {
        if (_popout is not { IsVisible: true } popout)
            return;
        if (PortableOverlay.Active)
        {
            if (!PlacePortablePopout(popout))
                HidePopout();
            return;
        }
        bool topEdge = App.Settings.Prop.OverlayLayout?.DockTopEdge == true;
        OverlayDockSide side = VisualSide;
        if (_popoutHandle == IntPtr.Zero)
            return;
        IntPtr dock = new WindowInteropHelper(this).Handle;
        if (dock == IntPtr.Zero || !GetWindowRect(dock, out NativeRect rect) || Pill.ActualWidth <= 0)
            return;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Rect pill = Pill.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Pill.ActualWidth, Pill.ActualHeight));
        pill.Offset(-DockCommandMotion.X, -DockCommandMotion.Y);
        int left = rect.Left + (int)Math.Round(pill.Left * dpi.DpiScaleX);
        int top = rect.Top + (int)Math.Round(pill.Top * dpi.DpiScaleY);
        int bottom = rect.Top + (int)Math.Round(pill.Bottom * dpi.DpiScaleY);
        int width = (int)Math.Ceiling(pill.Width * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(PopoutHeight * dpi.DpiScaleY);
        int gap = (int)Math.Round(PopoutGap * dpi.DpiScaleY);
        if (side != OverlayDockSide.None)
        {
            bool onLeft = side == OverlayDockSide.Left;
            int right = rect.Left + (int)Math.Round(pill.Right * dpi.DpiScaleX);
            int sideGap = (int)Math.Round(PopoutGap * dpi.DpiScaleX);
            int sideWidth = (int)Math.Ceiling(SidePopoutWidth * dpi.DpiScaleX);
            int cardTop = rect.Top + (int)Math.Round((OpenCardTop() - 8) * dpi.DpiScaleY);
            int sideY = cardTop;
            if (RobloxWindowTracker.Current is { Valid: true } sideGame)
            {
                int room = onLeft ? sideGame.Left + sideGame.Width - right - sideGap : left - sideGap - sideGame.Left;
                sideWidth = Math.Max(1, Math.Min(sideWidth, room));
                height = Math.Min(height, Math.Max(1, sideGame.Height));
                sideY = Math.Clamp(cardTop, sideGame.Top, sideGame.Top + Math.Max(0, sideGame.Height - height));
            }
            _popoutX = onLeft ? right + sideGap : left - sideGap - sideWidth;
            if (RobloxWindowTracker.Current is { Valid: true } clampGame)
                _popoutX = Math.Clamp(_popoutX, clampGame.Left, clampGame.Left + Math.Max(0, clampGame.Width - sideWidth));
            _popoutY = sideY;
            _popoutSlideHorizontal = true;
            _popoutSlideFrom = (int)Math.Round(PopoutSlideDistance * dpi.DpiScaleX) * (onLeft ? -1 : 1);
            int sideLeft = _popoutSlide is { IsEnabled: true } ? _popoutX + SlideOffset() : _popoutX;
            SetWindowPos(_popoutHandle, HwndTopmost, sideLeft, sideY, sideWidth, height, 0x0010 | 0x0040);
            return;
        }
        if (RobloxWindowTracker.Current is { Valid: true } gameRect)
        {
            int room = topEdge ? gameRect.Top + gameRect.Height - bottom - gap : top - gap - gameRect.Top;
            if (room > 80)
                height = Math.Min(height, room);
        }
        int targetY = topEdge ? bottom + gap : top - gap - height;
        _popoutX = left;
        _popoutY = targetY;
        _popoutSlideHorizontal = false;
        _popoutSlideFrom = topEdge ? -(int)Math.Round(PopoutSlideDistance * dpi.DpiScaleY) : (int)Math.Round(PopoutSlideDistance * dpi.DpiScaleY);
        int y = _popoutSlide is { IsEnabled: true } ? targetY + SlideOffset() : targetY;
        SetWindowPos(_popoutHandle, HwndTopmost, left, y, width, height, 0x0010 | 0x0040);
    }

    private bool PlacePortablePopout(Window popout)
    {
        RobloxWindowRect game = RobloxWindowTracker.Current;
        if (!game.Valid || Pill.ActualWidth <= 0 || Pill.ActualHeight <= 0 || !Pill.IsDescendantOf(this))
            return false;

        Rect pill = Pill.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Pill.ActualWidth, Pill.ActualHeight));
        pill.Offset(Left - DockCommandMotion.X, Top - DockCommandMotion.Y);
        int gameRight = game.Left + game.Width;
        int gameBottom = game.Top + game.Height;
        int left;
        int top;
        int width;
        int height;
        OverlayDockSide side = VisualSide;
        if (side != OverlayDockSide.None)
        {
            bool opensRight = side == OverlayDockSide.Left;
            int edge = opensRight
                ? Math.Clamp((int)Math.Ceiling(pill.Right + PopoutGap), game.Left, gameRight)
                : Math.Clamp((int)Math.Floor(pill.Left - PopoutGap), game.Left, gameRight);
            width = Math.Min((int)SidePopoutWidth, opensRight ? gameRight - edge : edge - game.Left);
            height = Math.Min((int)PopoutHeight, game.Height);
            left = opensRight ? edge : edge - width;
            top = Math.Clamp((int)Math.Round(Top + OpenCardTop() - 8), game.Top, gameBottom - height);
        }
        else
        {
            bool opensDown = App.Settings.Prop.OverlayLayout?.DockTopEdge == true;
            int edge = opensDown
                ? Math.Clamp((int)Math.Ceiling(pill.Bottom + PopoutGap), game.Top, gameBottom)
                : Math.Clamp((int)Math.Floor(pill.Top - PopoutGap), game.Top, gameBottom);
            width = Math.Min((int)Math.Round(pill.Width), game.Width);
            height = Math.Min((int)PopoutHeight, opensDown ? gameBottom - edge : edge - game.Top);
            left = Math.Clamp((int)Math.Round(pill.Left), game.Left, gameRight - width);
            top = opensDown ? edge : edge - height;
        }
        if (width <= 1 || height <= 1)
            return false;

        PortableOverlay.Place(popout, left, top, width, height);
        PortableOverlay.SetLinuxRoundedCorners(popout, width, height, 12);
        return true;
    }

    private const double PopoutSlideDistance = 22;

    private static readonly TimeSpan PopoutSlideDuration = TimeSpan.FromMilliseconds(420);

    private static readonly Voidstrap.UI.SpringEase PopoutSlideEase = new();

    private DispatcherTimer? _popoutSlide;

    private DateTime _popoutSlideStart;

    private int _popoutX;

    private int _popoutY;

    private int _popoutSlideFrom;

    private bool _popoutSlideHorizontal;

    private int SlideOffset()
    {
        double progress = Math.Clamp((DateTime.UtcNow - _popoutSlideStart).TotalMilliseconds / PopoutSlideDuration.TotalMilliseconds, 0, 1);
        return (int)Math.Round(_popoutSlideFrom * (1 - PopoutSlideEase.Ease(progress)));
    }

    private void StartPopoutSlide()
    {
        if (_popoutHandle == IntPtr.Zero || PortableOverlay.Active || !Voidstrap.Utility.Platform.IsWindows)
            return;
        if (_popoutSlide == null)
        {
            _popoutSlide = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _popoutSlide.Tick += OnPopoutSlideTick;
        }
        _popoutSlideStart = DateTime.UtcNow;
        _popoutSlide.Start();
        OnPopoutSlideTick(null, EventArgs.Empty);
    }

    private void OnPopoutSlideTick(object? sender, EventArgs e)
    {
        if (_closed || !PopoutOpen || _popoutHandle == IntPtr.Zero)
        {
            _popoutSlide?.Stop();
            return;
        }
        bool done = DateTime.UtcNow - _popoutSlideStart >= PopoutSlideDuration;
        int offset = done ? 0 : SlideOffset();
        int x = _popoutSlideHorizontal ? _popoutX + offset : _popoutX;
        int y = _popoutSlideHorizontal ? _popoutY : _popoutY + offset;
        SetWindowPos(_popoutHandle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        if (done)
            _popoutSlide?.Stop();
    }

    // Fills the popout: the game's main thumbnail as the banner and the friends who are in this server
    private async Task LoadPopoutAsync()
    {
        ActivityData? data = _data;
        if (data == null || _closed)
            return;
        try
        {
            await Task.WhenAll(LoadBannerAsync(data), LoadFriendsAsync(data));
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionDock", "The server popout could not be filled: " + ex.Message);
        }
    }

    private async Task LoadBannerAsync(ActivityData data)
    {
        if (_closed || !ReferenceEquals(_data, data))
            return;
        if (BannerBrush.ImageSource == null && GamePicture.Source is BitmapSource icon)
            SetServerBanner(icon);
        long universeId = data.UniverseId;
        if (universeId <= 0)
        {
            await UniverseDetails.FetchForEntriesAsync(new[] { data }, _lifetimeToken);
            universeId = data.UniverseId > 0 ? data.UniverseId : data.UniverseDetails?.Data?.Id ?? 0;
        }
        if (universeId <= 0 || universeId == _bannerUniverse || _closed || !ReferenceEquals(_data, data))
            return;
        BitmapSource? banner = _experienceCards.FirstOrDefault() is { HasCover: true, Artwork.Background: ImageBrush { ImageSource: BitmapSource currentCover } }
            && _deckPlaceId == data.PlaceId ? currentCover : null;
        if (banner == null)
        {
            Dictionary<long, string> artwork = await UniverseDetails.FetchArtworkUrlsAsync([universeId], _lifetimeToken);
            banner = await LoadDockArtworkAsync(artwork.GetValueOrDefault(universeId), 820, _lifetimeToken);
        }
        if (banner == null || _closed || !ReferenceEquals(_data, data))
            return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (_closed || !ReferenceEquals(_data, data))
                return;
            SetServerBanner(banner);
            _bannerUniverse = universeId;
        });
    }

    private void SetServerBanner(BitmapSource? image)
    {
        BannerBrush.ImageSource = image;
        Voidstrap.Utility.DynamicRenderSystem.SetPortableBrushImage(BannerImageHost, image);
    }

    private async Task LoadFriendsAsync(ActivityData data)
    {
        if (_friendsLoading || _closed)
            return;
        if (
            string.Equals(_friendsJobId, data.JobId, StringComparison.OrdinalIgnoreCase)
            && DateTime.UtcNow - _friendsLoadedUtc < FriendsInterval
        )
            return;
        _friendsLoading = true;
        try
        {
            if (FriendsList.ItemsSource == null)
                FriendsStatus.Text = "Looking for friends";
            FriendsInServerResult result = await RobloxPresence.GetFriendsInServerAsync(data.UserId, data.JobId, _lifetimeToken);
            if (_closed || !ReferenceEquals(_data, data))
                return;
            DockFriend[] loadedFriends = await Task.WhenAll(
                result.Friends.Select(
                    async (friend, index) =>
                    {
                        System.Windows.Media.Imaging.BitmapSource? avatar = null;
                        if (index < 12)
                        {
                            try
                            {
                                avatar = await Voidstrap.Utility.SafeImaging.FromHttpAsync(friend.HeadshotUrl, 56, _lifetimeToken);
                            }
                            catch (Exception) { }
                        }
                        return new DockFriend(friend, avatar);
                    }
                )
            );
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed || !ReferenceEquals(_data, data))
                    return;
                _friendsJobId = data.JobId ?? string.Empty;
                _friendsLoadedUtc = DateTime.UtcNow;
                FriendCountText.Text =
                    result.FriendCount > 0 ? "Friends: " + result.FriendCount.ToString(Locale.CurrentCulture) : string.Empty;
                List<DockFriend> friends = loadedFriends.ToList();
                FriendsList.ItemsSource = friends;
                FriendsHeader.Text = friends.Count > 0 ? $"Friends in this server ({friends.Count})" : "Friends in this server";
                FriendsStatus.Text = result.Status switch
                {
                    FriendsInServerStatus.NotSignedIn => "Sign in to Roblox in Voidstrap to see friends in this server",
                    FriendsInServerStatus.SignInExpired => "Your Roblox sign in expired, sign in again to see friends",
                    FriendsInServerStatus.Unavailable => "Friends could not be checked right now",
                    _ => friends.Count == 0 ? "None of your friends are in this server" : string.Empty,
                };
                FriendsStatus.Visibility = FriendsStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            });
        }
        finally
        {
            _friendsLoading = false;
        }
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string action })
            return;
        if (action == "server")
        {
            ToggleServerPanel();
            return;
        }
        if (action == "close")
        {
            CloseDock();
            return;
        }
        if (IsQuickAction(action))
        {
            RunQuickToggle(action);
            return;
        }
        // A highlighted button closes its open panel again, like toggling a tab
        if (
            PanelActions.ContainsValue(action)
            && _panels.TryGetValue(PanelKeyFor(action), out SessionPanelWindow? open)
            && open.IsRequested
            && open.IsVisible
        )
        {
            if (action == "web")
                open.HideForSession();
            else
                open.CloseFromDock();
            return;
        }
        try
        {
            _action(action);
            _panels.TryGetValue(PanelKeyFor(action), out SessionPanelWindow? active);
            RaiseAboveDimmer(active);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("SessionDock::Action", ex);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        _disposed = true;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxWindowInterop.ReleaseFocusAnchor();
        if (ReferenceEquals(ActiveInstance, this))
            ActiveInstance = null;
        _closed = true;
        _opened = false;
        Closing -= OnClosing;
        LocationChanged -= OnDockMoved;
        if (Voidstrap.Utility.Platform.IsWindows)
            DpiChanged -= OnDockDpiChanged;
        _nowPlayingTimer.Stop();
        _nowPlayingTimer.Tick -= OnNowPlayingTick;
        _islandClock.Stop();
        _islandClock.Tick -= OnIslandClockTick;
        if (_robuxTimer != null)
        {
            _robuxTimer.Stop();
            _robuxTimer.Tick -= OnRobuxTimerTick;
            _robuxTimer = null;
        }
        if (_popoutSlide != null)
        {
            _popoutSlide.Stop();
            _popoutSlide.Tick -= OnPopoutSlideTick;
        }
        NowPlayingPopup.IsOpen = false;
        if (_islandWindow != null)
        {
            PortableOverlay.Release(_islandWindow);
            _islandWindow.PreviewKeyDown -= OnDockKey;
            _islandWindow.MouseLeave -= LinuxIslandWindow_MouseLeave;
            _islandWindow.Loaded -= OnLinuxIslandLoaded;
            _islandWindow.Content = null;
            try
            {
                _islandWindow.Close();
            }
            catch (InvalidOperationException) { }
            _islandWindow = null;
        }
        ClipperService.StateChanged -= OnClipperStateChanged;
        RobloxWindowTracker.Changed -= OnTrackerChanged;
        foreach (SessionPanelWindow panel in _panels.Values.ToArray())
        {
            panel.Closed -= OnPanelClosed;
            panel.DismissRequested -= OnPanelDismissed;
            panel.HiddenByUser -= UpdateActiveButtons;
            panel.IsVisibleChanged -= OnDeckWindowVisibilityChanged;
            panel.Close();
        }
        _panels.Clear();
        _clock.Stop();
        _clock.Tick -= OnClock;
        DetachDockTransition();
        StopHeartbeat();
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxWindowShadow.Forget(PortableOverlay.Handle(this));
        if (_prewarmTimer != null)
        {
            _prewarmTimer.Stop();
            _prewarmTimer.Tick -= OnPrewarmTick;
            _prewarmTimer = null;
        }
        if (_focusLoss != null)
        {
            _focusLoss.Stop();
            _focusLoss.Tick -= OnFocusLossTick;
            _focusLoss = null;
        }
        if (_heartbeat != null)
        {
            _heartbeat.Stop();
            _heartbeat.Tick -= OnHeartbeat;
            _heartbeat = null;
        }
        if (_cardTimer != null)
        {
            _cardTimer.Stop();
            _cardTimer.Tick -= OnCardFrame;
            _cardTimer = null;
        }
        PreviewKeyDown -= OnDockKey;
        PortableOverlay.Release(this);
        SourceInitialized -= OnSourceInitialized;
        Loaded -= OnDockLoaded;
        Closed -= OnClosed;
        Pill.SizeChanged -= OnPillSizeChanged;
        ProfileCard.SizeChanged -= OnPillSizeChanged;
        GameCard.SizeChanged -= OnPillSizeChanged;
        ActionButtons.SizeChanged -= OnPillSizeChanged;
        TrailingButtons.SizeChanged -= OnPillSizeChanged;
        DestroyDimmer();
        if (_popout != null)
        {
            PortableOverlay.Release(_popout);
            _popout.SourceInitialized -= OnPopoutSourceInitialized;
            _popout.IsVisibleChanged -= OnDeckWindowVisibilityChanged;
            _popout.PreviewKeyDown -= OnDockKey;
            _popout.PreviewMouseDown -= OnPopoutPointerDown;
            OverlayDiagnostics.UnregisterOverlayHandle(_popoutHandle);
            _popout.Content = null;
            try
            {
                _popout.Close();
            }
            catch (InvalidOperationException) { }
            _popout = null;
        }
        _anchor?.Dispose();
        _anchor = null;
        CancelRefresh();
        _lifetime.Cancel();
        ClearExperienceCards();
        _lifetime.Dispose();
        _trackerLease.Dispose();
        GamePicture.Source = null;
        _data = null;
        GC.SuppressFinalize(this);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtrW(IntPtr hwnd, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        // The dock is clicked while Roblox keeps focus, so the game stays foreground and the hotkey keeps working
        nint style = GetWindowLongPtrW(handle, GwlExStyle);
        SetWindowLongPtrW(handle, GwlExStyle, style | WsExNoActivate | WsExToolWindow);
        // Its own slide is the only animation, Windows' fade when a window appears would fight it
        int disabled = 1;
        _ = DwmSetWindowAttribute(handle, 3, ref disabled, sizeof(int));
    }

    private void OnDockLoaded(object sender, RoutedEventArgs e)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ApplyLinuxDockShape));
    }

    private void ApplyLinuxDockShape()
    {
        if (_closed || !Voidstrap.Utility.Platform.UsesLinuxHost || !IsVisible)
            return;
        nint handle = PortableOverlay.Handle(this);
        if (handle != 0)
            Voidstrap.Platform.Linux.LinuxWindowInterop.TryClearShape(handle);
    }
}

public sealed class DockFriend
{
    public string Name { get; }
    public string Username { get; }
    public ImageSource? Avatar { get; }

    public DockFriend(ServerFriend friend, ImageSource? avatar = null)
    {
        Name = friend.Label;
        Username = string.IsNullOrWhiteSpace(friend.Username) ? friend.Label : "@" + friend.Username;
        Avatar = avatar;
    }
}
