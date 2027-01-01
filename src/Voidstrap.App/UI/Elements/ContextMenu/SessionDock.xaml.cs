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
    private const int WmWindowPosChanging = 0x0046;
    private const uint SwpNoZOrder = 0x0004;
    private const uint GwHwndNext = 2;
    private HwndSource? _surface;
    private const double DimmerFadeMs = 190;
    private const string SpeedName = "Session dock";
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
    private bool _spotifyTabActive;

    private bool _fitAnchorPending;
    public static SessionDock? ActiveInstance { get; private set; }
    private bool _screenDragDimOverride;
    private bool _profileLoaded;
    private bool _profileLoading;

    private enum PopoutView
    {
        Server,
        Profile,
        Robux,
    }

    private sealed record RobuxPurchaseRow(string Name, string Subtitle, string AmountText, string? ImageUrl);

    private sealed class RobuxPurchasePair(RobuxPurchaseRow left, RobuxPurchaseRow? right)
    {
        public RobuxPurchaseRow Left { get; } = left;

        public RobuxPurchaseRow? Right { get; } = right;
    }

    private PopoutView _popoutView = PopoutView.Server;
    private long _selfUserId;
    private DispatcherTimer? _robuxTimer;
    private bool _robuxRefreshing;
    private DateTime _robuxLoadedUtc = DateTime.MinValue;
    private List<RobuxPurchaseRow> _purchaseRows = new();
    private RobloxProfileInfo? _profileInfo;
    private DateTime _profileInfoUtc = DateTime.MinValue;
    private bool _profileInfoLoading;
    private bool _restoringPinned;
    private static readonly Dictionary<string, string> PanelActions = new(StringComparer.Ordinal)
    {
        ["server"] = "details",
        ["notifications"] = "adjustments",
        ["layout"] = "layout",
        [SearchKey] = SearchKey,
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
        if (UsesGlassSurface)
            AllowsTransparency = false;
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
        IsVisibleChanged += OnDockVisibleChanged;
        Closing += OnClosing;
        Closed += OnClosed;
        if (Voidstrap.Utility.Platform.IsWindows)
            DpiChanged += OnDockDpiChanged;
        Pill.SizeChanged += OnPillSizeChanged;
        ProfileCard.SizeChanged += OnPillSizeChanged;
        GameCard.SizeChanged += OnPillSizeChanged;
        ActionButtons.SizeChanged += OnPillSizeChanged;
        TrailingButtons.SizeChanged += OnPillSizeChanged;
        RobloxPurchases.Updated += OnPurchasesUpdated;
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
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.Previous);
                return true;
            case "Play / pause":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.PlayPause);
                return true;
            case "Next track":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.Next);
                return true;
            case "Seek backward":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.SeekBackward, App.Settings.Prop.MusicIsland.SeekStep);
                return true;
            case "Seek forward":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.SeekForward, App.Settings.Prop.MusicIsland.SeekStep);
                return true;
            case "Volume down":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.VolumeDown, App.Settings.Prop.MusicIsland.VolumeStep / 100.0);
                return true;
            case "Volume up":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.VolumeUp, App.Settings.Prop.MusicIsland.VolumeStep / 100.0);
                return true;
            case "Mute":
                _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.Mute);
                return true;
            default:
                return false;
        }
    }

    public void RunCatalogKeybinding(string command)
    {
        switch (command)
        {
            case SearchCommand:
                OpenForCatalogAction();
                OpenAction(SearchKey);
                break;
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
            case KeystrokeOverlayWindow.ResetStatisticsCommand: KeystrokeOverlayWindow.ResetStatistics(); break;
            case "Music island": RunQuickToggle("quick:music"); break;
            case "Previous track": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.Previous); break;
            case "Play / pause": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.PlayPause); break;
            case "Next track": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.Next); break;
            case "Seek backward": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.SeekBackward, App.Settings.Prop.MusicIsland.SeekStep); break;
            case "Seek forward": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.SeekForward, App.Settings.Prop.MusicIsland.SeekStep); break;
            case "Volume down": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.VolumeDown, App.Settings.Prop.MusicIsland.VolumeStep / 100.0); break;
            case "Volume up": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.VolumeUp, App.Settings.Prop.MusicIsland.VolumeStep / 100.0); break;
            case "Mute": _ = SpotifyNowPlaying.ExecuteShortcutAsync(MusicCommand.Mute); break;
            case "Expand / collapse island":
                if (!ToggleMusicPlayer())
                    MusicIslandOverlayWindow.ToggleExpanded();
                break;
            case "Close / hide island":
                if (!HideMusicPlayer())
                    MusicIslandOverlayWindow.HideForNow();
                break;
        }
    }

    public bool IsOpen => _opened && !_closed;

    public void SetSpotifyTabActive(bool active)
    {
        if (_spotifyTabActive == active)
            return;
        _spotifyTabActive = active;
        App.Logger.WriteLine("SessionDock", active ? "Keeping the dock open while the Spotify tab is active" : "Spotify tab became inactive");
    }

    public bool IsMusicPanelOpen => _panels.TryGetValue("music", out SessionPanelWindow? panel) && panel.IsRequested && !panel.IsClosed;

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

    private void OnDockDpiChanged(object? sender, DpiChangedEventArgs e) => QueueFitWidth();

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
        MusicIslandOverlayWindow.SyncWithDock();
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
        RaiseAboveDimmer();
        _dimmer?.SetCatchesPointer(true);
        App.Logger.WriteLine(LOG_IDENT, "The game had the mouse locked, the dock took it so it can be clicked");
    }

    internal static void ReturnFocusFromPanel()
    {
        if (ActiveInstance is { _tookPointer: true, IsOpen: true } dock)
        {
            PortableOverlay.Focus(dock);
            dock.RaiseAboveDimmer();
        }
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
                    ProfileName.Text = Strings.Accounts_NotSignedIn;
                    ProfileHandle.Text = self.Status == RobloxChatStatus.SignInExpired ? Strings.Accounts_SignInAgain : string.Empty;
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
            App.Logger.WriteWarning("SessionDock", "Your profile could not be loaded: " + ex.Message);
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
        RefreshMusicPlayer();
        _deckJoinDialog?.Close();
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
            else if (panel.PanelKey == SearchKey)
                panel.HideForSession();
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
        if (_spotifyTabActive || SpotifyEngine.Shared.IsStarting || SpotifyEngine.Shared.IsHostForeground)
        {
            _focusLoss?.Start();
            return;
        }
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
        App.Logger.WriteLine(LOG_IDENT, "Hiding the dock because Roblox lost focus");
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

            string? shortcut = ShortcutOf(action);
            element.ToolTip = shortcut == null ? baseText : baseText + ", " + shortcut;
        }
    }

    internal static string? ShortcutOf(string action)
    {
        if (action == "close")
            return Voidstrap.UI.Elements.ContextMenu.MenuContainer.ShortcutText;
        OverlayShortcut clip = ClipperService.ClipMode ? ClipperService.SaveShortcut : ClipperService.RecordShortcut;
        if (action == "clips" && ClipperService.Enabled && clip.IsSet)
            return clip.Describe();
        if (action == "quick:crosshair" && App.Settings.Prop.CrosshairShortcutEnabled && App.Settings.Prop.CrosshairShortcut is { IsSet: true } crosshair)
            return crosshair.Describe();
        string command = action switch
        {
            SearchKey => SearchCommand,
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
            _ => action,
        };
        return App.Settings.Prop.SessionKeybindings?.GetValueOrDefault(command) is { IsSet: true } shortcut ? shortcut.Describe() : null;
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
        UpdateSpeed();
        RefreshMusicPlayer();
        UpdateClipperVisibility();
        UpdateReadout();
        FitWidth();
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
                App.Logger.Write(taken ? LogSeverity.Info : LogSeverity.Warning, LOG_IDENT, taken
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
            App.Logger.WriteWarning(LOG_IDENT, "The dock could not be shown: " + ex.Message);
            _opened = false;
            _deckOpening = false;
            UpdateSpeed();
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
        CloakGlassSurface(active);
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
            ApplyLinuxDockShape();
            PlaceAttachedWindows();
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
                    panel.FollowDockLayout();
            }
        }
    }

    private void PlaceAttachedWindows()
    {
        if (_closed || !_opened || (!PopoutOpen && !_musicShown))
            return;
        UpdateLayout();
        if (PopoutOpen)
            PlacePopout();
        FollowDockWithMusic();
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
        if (_robuxTimer != null && DateTime.UtcNow - _robuxLoadedUtc >= _robuxTimer.Interval)
            _ = RefreshRobuxAsync();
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
            .Where(pair => pair.Value is { Pinned: true } && !(_panels.TryGetValue(pair.Key, out SessionPanelWindow? panel) && panel.IsRequested))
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
                    App.Logger.WriteWarning("SessionDock", $"The pinned panel '{key}' could not be restored: " + ex.Message);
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
        StartPrewarm(RebuildDelay);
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
        bool changed = FitDeckAndCommands(sideways, orientationChanged) || orientationChanged;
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

    private double PillScale => Pill.LayoutTransform is ScaleTransform existing ? existing.ScaleX : 1.0;

    private void SetPillScale(double scale)
    {
        if (Math.Abs(PillScale - scale) < 0.005)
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
        if (PopoutOpen || _musicShown)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PlaceAttachedWindows));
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
        if (!Voidstrap.Utility.Platform.IsWindows)
            RaiseDockWindow(this);
        RaiseMusicPlayer();
        foreach (SessionPanelWindow panel in _panels.Values)
            if (!ReferenceEquals(panel, active))
                RaiseDockWindow(panel);
        if (!ReferenceEquals(_popout, active))
            RaiseDockWindow(_popout);
        RaiseDockWindow(active);
        RaiseDockWindow(_deckJoinDialog);
        if (Voidstrap.Utility.Platform.IsWindows)
            RaiseDockWindow(this);
    }

    private IntPtr KeepBelowPanels(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmWindowPosChanging || lParam == IntPtr.Zero)
            return IntPtr.Zero;
        WindowPosition position = Marshal.PtrToStructure<WindowPosition>(lParam);
        if ((position.Flags & SwpNoZOrder) != 0)
            return IntPtr.Zero;
        IntPtr lowest = LowestPanel();
        if (lowest == IntPtr.Zero)
            return IntPtr.Zero;
        position.InsertAfter = lowest;
        Marshal.StructureToPtr(position, lParam, false);
        return IntPtr.Zero;
    }

    private IntPtr LowestPanel()
    {
        HashSet<IntPtr> panels = _panels.Values
            .Append<Window?>(_popout)
            .Append(_musicWindow)
            .Where(static window => window is { IsVisible: true, Topmost: true })
            .Select(static window => new WindowInteropHelper(window!).Handle)
            .Where(static handle => handle != IntPtr.Zero)
            .ToHashSet();
        IntPtr lowest = panels.FirstOrDefault();
        for (IntPtr below = lowest; below != IntPtr.Zero; below = GetWindow(below, GwHwndNext))
        {
            if (panels.Contains(below))
                lowest = below;
        }
        return lowest;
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
        _dimmerFadeStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_dimmerFrameHooked)
        {
            CompositionTarget.Rendering += OnDimmerFrame;
            _dimmerFrameHooked = true;
        }
    }

    private void OnDimmerFrame(object? sender, EventArgs e)
    {
        double progress = Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(_dimmerFadeStarted).TotalMilliseconds / DimmerFadeMs, 0, 1);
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

    private void DimmerFade_Tick(object? sender, EventArgs e) => FinishLinuxDimmerFade(_linuxDimmerGeneration);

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
                App.Logger.WriteWarning("SessionDock", "Some server details are unavailable: " + ex.Message);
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
            App.Logger.WriteWarning("SessionDock", "Server information could not be loaded: " + ex.Message);
        }
    }

    private void OnClock(object? sender, EventArgs e)
    {
        if (!_activity.InGame)
        {
            HideDock();
            return;
        }
        if (_appliedSide != CurrentSide || _appliedTopEdge != (App.Settings.Prop.OverlayLayout?.DockTopEdge == true))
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
            App.Logger.WriteWarning("SessionDock", "Friends in this server could not be refreshed: " + ex.Message);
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
        InviteButton.Visibility = ServerInviteButton.Visibility =
            data.ServerType == ServerType.Public ? Visibility.Visible : Visibility.Collapsed;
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
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RunQueuedFitWidth));
    }

    private void RunQueuedFitWidth()
    {
        _fitWidthQueued = false;
        if (_closed)
            return;
        FitWidth();
        PlaceAttachedWindows();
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
            App.Logger.WriteWarning("SessionDock", "Your Robux purchases could not be opened: " + ex.Message);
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

    private Window EnsurePopout()
    {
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
        return _popout;
    }

    private void ShowPopout()
    {
        if (_closed || !_opened)
            return;
        Window popout = EnsurePopout();
        object view = _popoutView switch
        {
            PopoutView.Profile => ProfilePanel,
            PopoutView.Robux => RobuxPanel,
            _ => ServerPanel,
        };
        if (!ReferenceEquals(popout.Content, view))
            popout.Content = view;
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
        bool wasVisible = popout.IsVisible;
        if (_popoutView == PopoutView.Robux)
            ShowKnownPurchases();
        try
        {
            if (PortableOverlay.Active)
            {
                if (!PlacePortablePopout(popout))
                {
                    HidePopout();
                    return;
                }
            }
            else
            {
                new WindowInteropHelper(popout).EnsureHandle();
                if (!wasVisible)
                    StartPopoutSlide();
                PlacePopout(opening: true);
                popout.Show();
            }
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteWarning("SessionDock", "The server popout could not be shown: " + ex.Message);
            return;
        }
        RaiseAboveDimmer(popout);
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
            ProfileStatus.Text = Strings.Ui_Misc2_Loading;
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
            App.Logger.WriteWarning("SessionDock", "Your profile could not be loaded: " + ex.Message);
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
        ProfileBannerHandle.Text = "@" + info.Name + (info.Premium == true ? "  ·  " + Strings.Accounts_Premium : string.Empty);
        ProfileVerified.Visibility = info.Verified ? Visibility.Visible : Visibility.Collapsed;
        string joined = info.Created is DateTimeOffset created
            ? created.LocalDateTime.ToString("d MMM yyyy", culture) + " (" + AccountAge(created) + ")"
            : Strings.OverlayDiagnostics_Unavailable;
        ProfileAccountText.Text =
            "User ID: "
            + info.UserId.ToString(CultureInfo.InvariantCulture)
            + "\n" + Strings.Accounts_Joined + ": "
            + joined
            + "\n" + Strings.Accounts_Robux + ": "
            + (info.Robux is long robux ? robux.ToString("N0", culture) : Strings.OverlayDiagnostics_Unavailable)
            + "\n" + Strings.Accounts_Premium + ": "
            + (info.Premium is bool premium ? (premium ? Strings.Common_Yes : Strings.Common_No) : Strings.OverlayDiagnostics_Unavailable);
        ProfileSocialText.Text =
            Strings.Accounts_Friends + ": "
            + Count(info.Friends)
            + "\n" + Strings.Accounts_Followers + ": "
            + Count(info.Followers)
            + "\n" + Strings.Ui_Profile_Following + ": "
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
            App.Logger.WriteWarning("SessionDock", "Profile images could not be loaded: " + ex.Message);
        }
    }

    private static string Count(long? value)
    {
        if (value is not long number)
            return Strings.OverlayDiagnostics_Unavailable;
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
        if (ProfileLink is { } link && !TaskbarJumpList.TryShowProfileInOpenWindow(_profileInfo?.UserId ?? 0))
            Utilities.OpenWebLink(link);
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
            CopyProfileButton.Content = Strings.Accounts_Copied;
            await Task.Delay(1200);
            if (!_closed)
                CopyProfileButton.Content = Strings.Ui_Session_CopyProfileLink;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionDock", "Your profile link could not be copied: " + ex.Message);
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
            if (!_closed && _opened)
                _ = RefreshRobuxAsync();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionDock", "Your Robux timer failed: " + ex.Message);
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
            _robuxLoadedUtc = DateTime.UtcNow;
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
                    App.Logger.WriteWarning("SessionDock", "Your Robux balance could not be shown: " + ex.Message);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionDock", "Your Robux balance could not be loaded: " + ex.Message);
        }
        finally
        {
            _robuxRefreshing = false;
        }
    }

    private static (long UniverseId, long PlaceId) GameIds(ActivityData? data) =>
        data == null ? default : (data.UniverseId > 0 ? data.UniverseId : data.UniverseDetails?.Data?.Id ?? 0, data.PlaceId);

    private void OnPurchasesUpdated()
    {
        if (!_closed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowUpdatedPurchases));
    }

    private void ShowUpdatedPurchases()
    {
        if (!_closed && PopoutOpen && _popoutView == PopoutView.Robux)
            ShowKnownPurchases();
    }

    private bool ShowKnownPurchases()
    {
        (long universeId, long placeId) = GameIds(_data);
        if (_selfUserId <= 0 || RobloxPurchases.Find(_selfUserId, universeId, placeId) is not { } purchases)
        {
            ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Misc2_Loading, "Loading..."));
            return false;
        }
        ShowRobuxPurchases(purchases);
        return true;
    }

    private async Task LoadRobuxPurchasesAsync()
    {
        const string LOG_IDENT = "SessionDock::LoadRobuxPurchasesAsync";
        try
        {
            _ = RefreshRobuxAsync();
            if (_selfUserId <= 0)
            {
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_SignIn, "Sign in to see purchases"));
                return;
            }
            (long universeId, long placeId) = GameIds(_data);
            bool loaded = await RobloxPurchases.RefreshAsync(_selfUserId, universeId, placeId);
            if (_closed || _popoutView != PopoutView.Robux)
                return;
            if (!ShowKnownPurchases() && !loaded)
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_LoadFailed, "Could not load purchases"));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Your game purchases could not be loaded: " + ex.Message);
            if (!_closed && _popoutView == PopoutView.Robux)
                ShowRobuxStatus(Res(Voidstrap.Resources.Strings.Ui_Session_Robux_LoadFailed, "Could not load purchases"));
        }
    }

    private void ShowRobuxStatus(string message)
    {
        try
        {
            _purchaseRows = new();
            RobuxList.ItemsSource = null;
            RobuxList.Visibility = Visibility.Collapsed;
            RobuxCountText.Text = string.Empty;
            RobuxTotal.Visibility = Visibility.Collapsed;
            RobuxStatus.Text = message ?? string.Empty;
            RobuxStatus.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionDock", "Your Robux status could not be updated: " + ex.Message);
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
            if (!_purchaseRows.SequenceEqual(rows))
            {
                _purchaseRows = rows;
                RobuxList.ItemsSource = rows.Chunk(2).Select(static pair => new RobuxPurchasePair(pair[0], pair.ElementAtOrDefault(1))).ToList();
            }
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
            App.Logger.WriteWarning("SessionDock", "Your game purchases could not be rendered: " + ex.Message);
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

    private void PlacePopout(bool opening = false)
    {
        if (_popout is not { } popout || (!opening && !popout.IsVisible))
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
            int sideLeft = _popoutSliding ? _popoutX + SlideOffset() : _popoutX;
            SetWindowPos(_popoutHandle, HwndTopmost, sideLeft, sideY, sideWidth, height, 0x0010);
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
        int y = _popoutSliding ? targetY + SlideOffset() : targetY;
        SetWindowPos(_popoutHandle, HwndTopmost, left, y, width, height, 0x0010);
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

    private bool _popoutSliding;

    private long _popoutSlideStart;

    private int _popoutX;

    private int _popoutY;

    private int _popoutSlideFrom;

    private bool _popoutSlideHorizontal;

    private int SlideOffset()
    {
        double progress = Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(_popoutSlideStart) / PopoutSlideDuration, 0, 1);
        return (int)Math.Round(_popoutSlideFrom * (1 - PopoutSlideEase.Ease(progress)));
    }

    private void StartPopoutSlide()
    {
        if (_popoutHandle == IntPtr.Zero || DockReducedMotion || !Voidstrap.Utility.Platform.IsWindows)
            return;
        _popoutSlideStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_popoutSliding)
            return;
        _popoutSliding = true;
        CompositionTarget.Rendering += OnPopoutSlideFrame;
    }

    private void StopPopoutSlide()
    {
        if (!_popoutSliding)
            return;
        _popoutSliding = false;
        CompositionTarget.Rendering -= OnPopoutSlideFrame;
    }

    private void OnPopoutSlideFrame(object? sender, EventArgs e)
    {
        if (_closed || !PopoutOpen || _popoutHandle == IntPtr.Zero)
        {
            StopPopoutSlide();
            return;
        }
        bool done = System.Diagnostics.Stopwatch.GetElapsedTime(_popoutSlideStart) >= PopoutSlideDuration;
        int offset = done ? 0 : SlideOffset();
        int x = _popoutSlideHorizontal ? _popoutX + offset : _popoutX;
        int y = _popoutSlideHorizontal ? _popoutY : _popoutY + offset;
        SetWindowPos(_popoutHandle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        if (done)
            StopPopoutSlide();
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
            App.Logger.WriteWarning("SessionDock", "The server popout could not be filled: " + ex.Message);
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
                FriendsStatus.Text = Strings.Ui_Session_LookingForFriends;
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
                    result.FriendCount > 0 ? Strings.Accounts_Friends + ": " + result.FriendCount.ToString(Locale.CurrentCulture) : string.Empty;
                List<DockFriend> friends = loadedFriends.ToList();
                FriendsList.ItemsSource = friends;
                FriendsHeader.Text = friends.Count > 0 ? $"{Strings.Ui_Session_FriendsInThisServer} ({friends.Count})" : Strings.Ui_Session_FriendsInThisServer;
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
            else if (action == SearchKey)
                CloseSearch();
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
        UpdateSpeed();
        IsVisibleChanged -= OnDockVisibleChanged;
        Closing -= OnClosing;
        if (Voidstrap.Utility.Platform.IsWindows)
            DpiChanged -= OnDockDpiChanged;
        if (_robuxTimer != null)
        {
            _robuxTimer.Stop();
            _robuxTimer.Tick -= OnRobuxTimerTick;
            _robuxTimer = null;
        }
        StopPopoutSlide();
        CloseMusicPlayer();
        ClipperService.StateChanged -= OnClipperStateChanged;
        RobloxPurchases.Updated -= OnPurchasesUpdated;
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
        StopPrewarm();
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxWindowShadow.Forget(PortableOverlay.Handle(this));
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
        _surface?.RemoveHook(KeepBelowPanels);
        _surface = null;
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

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr hwnd, uint command);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public IntPtr Hwnd;
        public IntPtr InsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }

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
        if (UsesGlassSurface)
            ApplyGlassSurface(handle);
        _surface = HwndSource.FromHwnd(handle);
        _surface?.AddHook(KeepBelowPanels);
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
