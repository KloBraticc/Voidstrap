using System.Runtime.InteropServices;
using System.Windows;
using Voidstrap.Core;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.UI.Elements.Crosshair;
using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap;

public partial class Watcher : IDisposable
{
    private const int SettingsPollMilliseconds = 2000;

    private const string SessionMarkerPrefix = "Voidstrap-WatcherSession-";

    private readonly InterProcessLock _lock = new InterProcessLock(
        "Watcher",
        App.LaunchSettings.MatchmakerRejoinFlag.Active ? TimeSpan.FromSeconds(90) : TimeSpan.FromSeconds(5)
    );

    private readonly WatcherData? _watcherData;
    private Process? _robloxClientProcess;

    private readonly CancellationTokenSource _lifetimeCancellation = new CancellationTokenSource();

    private readonly object _lifecycleGate = new object();

    private bool _disposed;

    private NotifyIconWrapper? _notifyIcon;

    public ActivityWatcher? ActivityWatcher;

    public DiscordRichPresence? RichPresence;

    public static Watcher? Current { get; private set; }

    public int RobloxProcessId => _watcherData?.ProcessId ?? 0;

    public bool JoiningFriend => _watcherData?.JoiningFriend ?? false;

    public IntegrationWatcher? IntegrationWatcher;

    public WindowController? WindowController;

    public HistoryPersister? HistoryPersister;

    public ServerMatchmaker? ServerMatchmaker;

    private WindowManipulation? _windowManipulation;

    private Voidstrap.Integrations.LinuxRobloxWindow? _linuxRobloxWindow;

    private FileSystemWatcher? _settingsWatcher;

    private Timer? _settingsReloadTimer;

    private Timer? _settingsPollTimer;

    private DateTime _settingsWrittenAt;

    private bool _activityTrackingEnabled;
    private bool _overlayGameStateEnabled;

    private bool _discordRichPresenceEnabled;

    private bool _disableAppPatchEnabled;

    private RobloxProcessOptimizer? _runtimeOptimizer;

    private TasxOptimizer? _tasxOptimizer;

    private Voidstrap.Utility.MacTasxOptimizer? _macTasxOptimizer;

    private Voidstrap.Utility.MacVirtualDisplaySession? _virtualDisplay;

    private LinuxRobloxResourceOptimizer? _linuxResourceOptimizer;

    private Task? _windowManipulationTask;

    public Watcher()
    {
        if (!_lock.IsAcquired)
        {
            App.Logger.WriteLine("Watcher", "Watcher instance already exists");
            return;
        }
        string? data = App.LaunchSettings.WatcherFlag.Data;
        if (string.IsNullOrEmpty(data))
        {
            throw new Exception("Watcher data not specified");
        }
        if (!string.IsNullOrEmpty(data))
        {
            _watcherData = JsonSerializer.Deserialize<WatcherData>(Encoding.UTF8.GetString(Convert.FromBase64String(data)));
        }
        if (_watcherData == null)
        {
            throw new Exception("Watcher data is invalid");
        }
        InitializeIntegrations();
    }

    internal Watcher(WatcherData data)
    {
        if (!_lock.IsAcquired)
        {
            App.Logger.WriteLine("Watcher::InProcess", "Watcher instance already exists");
            return;
        }
        _watcherData = data ?? throw new Exception("Watcher data is invalid");
        InitializeIntegrations();
    }

    private void InitializeIntegrations()
    {
        if (_watcherData == null)
        {
            return;
        }
        Current = this;
        if (_watcherData.MatchmakerPick is { } pick)
            VoidstrapMatchmaker.RememberLaunchPick(pick);
        if (Voidstrap.Utility.Platform.IsWindows)
            MonitorRobloxClientProcess();
        StartSettingsWatcher();
        UpdateVirtualDisplay();
        bool enableActivityTracking = App.Settings.Prop.EnableActivityTracking;
        bool flag = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VOIDSTRAP_STATUS_FILE"));
        _activityTrackingEnabled = enableActivityTracking;
        _overlayGameStateEnabled = OverlaysNeedGameState() || NeedsInGameHotkeys;
        _discordRichPresenceEnabled = App.Settings.Prop.UseDiscordRichPresence;
        _disableAppPatchEnabled = App.Settings.Prop.UseDisableAppPatch;
        if (enableActivityTracking || flag || _overlayGameStateEnabled || FullscreenModeActive)
        {
            ActivityWatcher = new ActivityWatcher(_watcherData.LogFile, _watcherData.ProcessId)
            {
                ExpectPrivateJoin = _watcherData.JoiningPrivateServer,
                ExpectGameJoin = _watcherData.JoiningGame,
            };
            FollowGames(ActivityWatcher);
            if (enableActivityTracking && App.Settings.Prop.UseDisableAppPatch)
            {
                ActivityWatcher.OnAppClose += OnActivityAppClose;
            }
            if ((enableActivityTracking && App.Settings.Prop.UseDiscordRichPresence) || flag)
            {
                RichPresence = new DiscordRichPresence(ActivityWatcher);
            }
            if (enableActivityTracking)
            {
                IntegrationWatcher = new IntegrationWatcher(ActivityWatcher);
                if (Voidstrap.Utility.Platform.IsWindows)
                    WindowController = new WindowController(ActivityWatcher, _watcherData.ProcessId, FindControlledWindow, ApplyGameTitle);
                HistoryPersister = new HistoryPersister(ActivityWatcher);
                ServerMatchmaker = new ServerMatchmaker(ActivityWatcher, this);
            }
        }
        ReconcileTrayIcon();
        if (ServerMatchmaker != null)
            ServerMatchmaker.NotifyIconResolver = () => _notifyIcon;
        MemoryManager.SetGameplayActive(true);
    }

    private void StartSettingsWatcher()
    {
        App.Settings.ExternalChangesAdopted += OnExternalSettingsAdopted;
        try
        {
            _settingsReloadTimer = new Timer(SettingsReloadTimerCallback, null, Timeout.Infinite, Timeout.Infinite);
            _settingsWatcher = new FileSystemWatcher(Paths.Config, "AppSettings.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.FileName,
            };
            _settingsWatcher.Changed += SettingsFileChanged;
            _settingsWatcher.Created += SettingsFileChanged;
            _settingsWatcher.Renamed += SettingsFileRenamed;
            _settingsWatcher.Error += SettingsWatcherError;
            _settingsWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("Watcher", "Settings watcher failed: " + ex.Message);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                PollSettings();
        }
    }

    // Linux usually allows 128 of these watchers for all programs of a user together, so there may be none left
    private void PollSettings()
    {
        string path = App.Settings.FileLocation;
        _settingsWrittenAt = File.GetLastWriteTimeUtc(path);
        _settingsPollTimer = new Timer(
            _ =>
            {
                try
                {
                    DateTime writtenAt = File.GetLastWriteTimeUtc(path);
                    if (writtenAt == _settingsWrittenAt)
                        return;
                    _settingsWrittenAt = writtenAt;
                    ScheduleSettingsReload();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            },
            null,
            SettingsPollMilliseconds,
            SettingsPollMilliseconds
        );
    }

    private void MonitorRobloxClientProcess()
    {
        if (_watcherData == null)
            return;

        try
        {
            _robloxClientProcess = Process.GetProcessById(_watcherData.ProcessId);
            if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                _robloxClientProcess.EnableRaisingEvents = true;
                _robloxClientProcess.Exited += OnRobloxClientExited;
            }
            Voidstrap.Integrations.Overlays.OverlayHub.SetRobloxProcessRunning(true);
            if (_robloxClientProcess.HasExited)
                Voidstrap.Integrations.Overlays.OverlayHub.SetRobloxProcessRunning(false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            App.Logger.WriteWarning("Watcher", "Could not monitor the Roblox process lifetime: " + ex.Message);
        }
    }

    private void OnRobloxClientExited(object? sender, EventArgs e)
    {
        try
        {
            Voidstrap.Integrations.Overlays.OverlayHub.SetRobloxProcessRunning(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("Watcher::OnRobloxClientExited", ex);
        }
    }

    private void SettingsFileChanged(object sender, FileSystemEventArgs e)
    {
        ScheduleSettingsReload();
    }

    private void SettingsFileRenamed(object sender, RenamedEventArgs e)
    {
        ScheduleSettingsReload();
    }

    private void SettingsWatcherError(object sender, ErrorEventArgs e)
    {
        App.Logger.WriteWarning("Watcher", "The settings file watch hit an error: " + e.GetException().Message);
    }

    private void ScheduleSettingsReload()
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            _settingsReloadTimer?.Change(500, Timeout.Infinite);
        }
        catch (ObjectDisposedException) { }
    }

    private void SettingsReloadTimerCallback(object? state)
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            App.Settings.RefreshFromDisk();
            lock (_lifecycleGate)
            {
                if (_disposed)
                {
                    return;
                }
                ApplyLiveSettings();
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("Watcher", "Settings reload failed: " + ex.Message);
        }
    }

    private void OnExternalSettingsAdopted(IReadOnlyList<string> names)
    {
        if (_disposed)
            return;
        if (names.Contains(nameof(AppSettings.SessionDockSounds)))
            RunOnApplicationDispatcher(SessionDockSettingsViewModel.Instance.Refresh);
        if (names.Contains(nameof(AppSettings.SessionDockGameCards)) || names.Contains(nameof(AppSettings.SessionDockGameCardSize)))
            RunOnApplicationDispatcher(SessionDockSettingsViewModel.Instance.RefreshGameCards);
        if (names.Contains(nameof(AppSettings.OverlayLayout)))
            RunOnApplicationDispatcher(RefreshSessionDockLayout);
    }

    private static void RefreshSessionDockLayout()
    {
        SessionDock.ActiveInstance?.RefreshLayoutLive();
        SessionDock.ActiveInstance?.RefreshDockActionLayoutLive();
    }

    private void ApplyLiveSettings()
    {
        bool activityTrackingEnabled = App.Settings.Prop.EnableActivityTracking;
        bool overlayGameStateEnabled = OverlaysNeedGameState() || NeedsInGameHotkeys;
        bool discordRichPresenceEnabled = App.Settings.Prop.UseDiscordRichPresence;
        bool disableAppPatchEnabled = App.Settings.Prop.UseDisableAppPatch;
        if (activityTrackingEnabled != _activityTrackingEnabled)
        {
            _activityTrackingEnabled = activityTrackingEnabled;
            if (activityTrackingEnabled)
            {
                EnableActivityIntegrations();
            }
            else
            {
                DisableActivityIntegrations();
            }
        }
        if (overlayGameStateEnabled != _overlayGameStateEnabled)
        {
            _overlayGameStateEnabled = overlayGameStateEnabled;
            ReconcileOverlayGameState();
        }
        ReconcileTrayIcon();
        if (discordRichPresenceEnabled != _discordRichPresenceEnabled)
        {
            _discordRichPresenceEnabled = discordRichPresenceEnabled;
            if (discordRichPresenceEnabled && _activityTrackingEnabled && ActivityWatcher != null)
            {
                RichPresence ??= new DiscordRichPresence(ActivityWatcher);
                RichPresence.Refresh();
            }
            else
            {
                RichPresence?.Dispose();
                RichPresence = null;
            }
        }
        if (disableAppPatchEnabled != _disableAppPatchEnabled)
        {
            _disableAppPatchEnabled = disableAppPatchEnabled;
            if (_activityTrackingEnabled && ActivityWatcher != null)
            {
                ActivityWatcher.OnAppClose -= OnActivityAppClose;
                if (disableAppPatchEnabled)
                {
                    ActivityWatcher.OnAppClose += OnActivityAppClose;
                }
            }
        }
        UpdateRuntimeOptimizer();
        UpdateVirtualDisplay();
        Voidstrap.KeyRouting.SnapTapHook.ApplyFromSettings();
        _notifyIcon?.RefreshGameJoinSubscription();
        WindowController?.ApplySettings();
        Voidstrap.Integrations.Overlays.OverlayHub.Refresh();
        RunOnApplicationDispatcher(ReconcileRuntimeSessionWindows);
        MenuContainer.SyncClipperHotkey();
        MenuContainer.SyncSessionDockHotkey();
        MenuContainer.SyncCrosshairHotkey();
        MenuContainer.SyncCatalogHotkeys();
        MenuContainer.SyncRiShadeHotkey();
        ClipperService.ApplySettings();
    }

    private void ReconcileTrayIcon()
    {
        if (_activityTrackingEnabled || App.LaunchSettings.TestModeFlag.Active || NeedsInGameHotkeys)
        {
            if (Voidstrap.Utility.Platform.SupportsTrayIcon)
                _notifyIcon ??= new NotifyIconWrapper(this);
            return;
        }
        _notifyIcon?.Dispose();
        _notifyIcon = null;
    }

    private void StartRuntimeOptimizer()
    {
        UpdateRuntimeOptimizer();
    }

    private void UpdateVirtualDisplay()
    {
        if (_disposed || !Voidstrap.Utility.MacVirtualDisplaySession.Enabled)
        {
            _virtualDisplay?.Dispose();
            _virtualDisplay = null;
            return;
        }
        if (_virtualDisplay != null && _virtualDisplay.RefreshRate == Voidstrap.Utility.MacVirtualDisplaySession.CurrentRefreshRate)
            return;
        _virtualDisplay?.Dispose();
        _virtualDisplay = Voidstrap.Utility.MacVirtualDisplaySession.TakePrestarted();
        if (_virtualDisplay != null)
            return;
        _virtualDisplay = new Voidstrap.Utility.MacVirtualDisplaySession();
        _virtualDisplay.Start();
    }

    private void UpdateRuntimeOptimizer()
    {
        if (_watcherData == null)
        {
            return;
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            UpdateLinuxResourceOptimizer();
            return;
        }
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            return;
        }
        UpdateTasxOptimizer();
        if (!RobloxProcessOptimizer.ShouldRun(App.Settings.Prop))
        {
            _runtimeOptimizer?.Dispose();
            _runtimeOptimizer = null;
            return;
        }
        _runtimeOptimizer ??= new RobloxProcessOptimizer(_watcherData.ProcessId);
        _runtimeOptimizer.Start();
    }

    private void UpdateLinuxResourceOptimizer()
    {
        if (!LinuxRobloxResourceOptimizer.ShouldRun(App.Settings.Prop))
        {
            _linuxResourceOptimizer?.Dispose();
            _linuxResourceOptimizer = null;
            return;
        }
        _linuxResourceOptimizer ??= new LinuxRobloxResourceOptimizer();
        _linuxResourceOptimizer.Start();
    }

    private void UpdateTasxOptimizer()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            if (!Voidstrap.Utility.MacTasxOptimizer.ShouldRun(App.Settings.Prop))
            {
                _macTasxOptimizer?.Dispose();
                _macTasxOptimizer = null;
                return;
            }
            _macTasxOptimizer ??= new Voidstrap.Utility.MacTasxOptimizer();
            _macTasxOptimizer.Start();
            return;
        }
        if (!TasxOptimizer.ShouldRun(App.Settings.Prop))
        {
            _tasxOptimizer?.Dispose();
            _tasxOptimizer = null;
            return;
        }
        _tasxOptimizer ??= new TasxOptimizer();
        _tasxOptimizer.Start();
    }

    private void EnableActivityIntegrations()
    {
        if (_watcherData == null)
        {
            return;
        }
        if (ActivityWatcher == null)
        {
            ActivityWatcher = new ActivityWatcher(_watcherData.LogFile, _watcherData.ProcessId)
            {
                ExpectPrivateJoin = _watcherData.JoiningPrivateServer,
                ExpectGameJoin = _watcherData.JoiningGame,
            };
            FollowGames(ActivityWatcher);
            ActivityWatcher.Start();
        }
        SynchronizeLinuxGameState();
        if (App.Settings.Prop.UseDisableAppPatch)
        {
            ActivityWatcher.OnAppClose -= OnActivityAppClose;
            ActivityWatcher.OnAppClose += OnActivityAppClose;
        }
        if (App.Settings.Prop.UseDiscordRichPresence)
        {
            RichPresence ??= new DiscordRichPresence(ActivityWatcher);
        }
        IntegrationWatcher ??= new IntegrationWatcher(ActivityWatcher);
        if (Voidstrap.Utility.Platform.IsWindows)
            WindowController ??= new WindowController(ActivityWatcher, _watcherData.ProcessId, FindControlledWindow, ApplyGameTitle);
        HistoryPersister ??= new HistoryPersister(ActivityWatcher);
        ServerMatchmaker ??= new ServerMatchmaker(ActivityWatcher, this);
        if (ServerMatchmaker != null)
            ServerMatchmaker.NotifyIconResolver = () => _notifyIcon;
    }

    private void DisableActivityIntegrations()
    {
        ServerMatchmaker?.Dispose();
        ServerMatchmaker = null;
        HistoryPersister?.Dispose();
        HistoryPersister = null;
        WindowController?.Dispose();
        WindowController = null;
        IntegrationWatcher?.Dispose();
        IntegrationWatcher = null;
        RichPresence?.Dispose();
        RichPresence = null;
        if (ActivityWatcher != null)
        {
            ActivityWatcher.OnAppClose -= OnActivityAppClose;
            if (!Voidstrap.Utility.Platform.UsesLinuxHost && !_overlayGameStateEnabled)
            {
                UnfollowGames(ActivityWatcher);
                ActivityWatcher.Dispose();
                ActivityWatcher = null;
                _notifyIcon?.Dispose();
                _notifyIcon = null;
            }
        }
        SynchronizeLinuxGameState();
    }

    internal static bool NeedsInGameHotkeys =>
        ClipperService.Enabled || Voidstrap.Utility.Platform.IsWindows && App.Settings.Prop.CrosshairShortcutEnabled;

    internal static bool OverlaysNeedGameState()
    {
        return OverlayWindow.SurfaceRequired
            || App.Settings.Prop.Crosshair
            || Voidstrap.Integrations.Keystrokes.KeystrokeOverlayWindow.Wanted
            || Voidstrap.Integrations.MusicDucking.MusicDucker.Wanted
            || (App.Settings.Prop.MusicIslandOverlay && !Voidstrap.Utility.Platform.IsMacOS)
            || ScreenColorEffect.Wanted
            || (Voidstrap.Utility.Platform.IsWindows && App.Settings.Prop.ClassicTopBarEnabled)
            || Voidstrap.Integrations.Overlays.OverlaySettings.HomepageBackgroundEnabled
            || (!Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Integrations.Overlays.OverlaySettings.GameEffectsEnabled);
    }

    private void ReconcileOverlayGameState()
    {
        if (_watcherData == null || _activityTrackingEnabled)
            return;
        if (_overlayGameStateEnabled)
        {
            if (ActivityWatcher == null)
            {
                ActivityWatcher = new ActivityWatcher(_watcherData.LogFile, _watcherData.ProcessId)
                {
                    ExpectPrivateJoin = _watcherData.JoiningPrivateServer,
                    ExpectGameJoin = _watcherData.JoiningGame,
                };
                FollowGames(ActivityWatcher);
                ActivityWatcher.Start();
            }
        }
        SynchronizeLinuxGameState();
    }

    private void FollowGames(ActivityWatcher activity)
    {
        activity.OnGameJoining += OnRuntimeGameJoining;
        activity.OnGameJoin += OnRuntimeGameJoin;
        activity.OnGameLeave += OnRuntimeGameLeave;
    }

    private void UnfollowGames(ActivityWatcher activity)
    {
        activity.OnGameJoining -= OnRuntimeGameJoining;
        activity.OnGameJoin -= OnRuntimeGameJoin;
        activity.OnGameLeave -= OnRuntimeGameLeave;
    }

    private void SynchronizeLinuxGameState()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && ActivityWatcher != null)
            Voidstrap.Integrations.Overlays.OverlayHub.SynchronizeLinuxGameState(
                ActivityWatcher.InGame || ActivityWatcher.IsTeleporting || ActivityWatcher.Data.PlaceId != 0
            );
    }

    private void OnActivityAppClose(object? sender, EventArgs e)
    {
        if (_watcherData == null)
        {
            return;
        }
        try
        {
            App.Logger.WriteLine("Watcher", "Received desktop app exit, closing Roblox");
            using Process process = Process.GetProcessById(_watcherData.ProcessId);
            process.CloseMainWindow();
        }
        catch { }
    }

    private void OnRuntimeGameJoining(object? sender, EventArgs e)
    {
        if (Voidstrap.Utility.Platform.IsWindows && ActivityWatcher?.Data.IsTeleport == false)
            RunOnApplicationDispatcher(PrepareRuntimeSessionWindows);
    }

    private void OnRuntimeGameJoin(object? sender, EventArgs e)
    {
        RunRuntimeAction(() => Voidstrap.Integrations.Plugins.PluginHost.Invoke("game.join", DescribeGame()), "PluginGameJoin");
        RunRuntimeAction(Voidstrap.Utility.RobloxProcessOptimizer.NoteGameTransition, "NoteGameTransition");
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            RunRuntimeAction(() => Voidstrap.Integrations.Overlays.OverlayHub.SynchronizeLinuxGameState(true), "SyncGameJoin");
            RunOnApplicationDispatcher(EnsureRuntimeSessionWindows, System.Windows.Threading.DispatcherPriority.Normal);
            return;
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            RunRuntimeAction(() => Voidstrap.Integrations.Overlays.OverlayHub.SynchronizeLinuxGameState(true), "SyncGameJoin");
        RunRuntimeAction(Voidstrap.Integrations.Fullscreen.RobloxFullscreen.OnGameJoin, "FullscreenJoin");
        RunRuntimeAction(Voidstrap.Integrations.AntiAliasing.AntiAliasingManager.OnGameJoin, "AntiAliasingJoin");
        RunOnApplicationDispatcher(EnsureRuntimeSessionWindows, System.Windows.Threading.DispatcherPriority.Normal);
    }

    private System.Text.Json.Nodes.JsonObject DescribeGame()
    {
        ActivityData? data = ActivityWatcher?.Data;
        return new System.Text.Json.Nodes.JsonObject
        {
            ["placeId"] = data?.PlaceId ?? 0,
            ["universeId"] = data?.UniverseId ?? 0,
            ["jobId"] = data?.JobId ?? "",
        };
    }

    private void OnRuntimeGameLeave(object? sender, EventArgs e)
    {
        RunRuntimeAction(() => Voidstrap.Integrations.Plugins.PluginHost.Invoke("game.leave", DescribeGame()), "PluginGameLeave");
        RunRuntimeAction(Voidstrap.Utility.RobloxProcessOptimizer.NoteGameTransition, "NoteGameTransition");
        bool teleporting = ActivityWatcher?.IsTeleporting == true;
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            if (!teleporting)
            {
                RunRuntimeAction(() => Voidstrap.Integrations.Overlays.OverlayHub.SynchronizeLinuxGameState(false), "SyncGameLeave");
                RunOnApplicationDispatcher(CloseRuntimeSessionWindows);
                RunRuntimeAction(Voidstrap.UI.LinuxWindowMemory.CompactAfterGame, "CompactAfterGame");
            }
            return;
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost && !teleporting)
            RunRuntimeAction(() => Voidstrap.Integrations.Overlays.OverlayHub.SynchronizeLinuxGameState(false), "SyncGameLeave");
        if (!teleporting)
        {
            RunRuntimeAction(Voidstrap.Integrations.AntiAliasing.AntiAliasingManager.OnGameLeave, "AntiAliasingLeave");
            RunRuntimeAction(Voidstrap.Integrations.FrameGeneration.FrameGenManager.OnGameLeave, "FrameGenerationLeave");
            RunOnApplicationDispatcher(CloseRuntimeSessionWindows);
            RunRuntimeAction(Voidstrap.UI.LinuxWindowMemory.CompactAfterGame, "CompactAfterGame");
        }
    }

    private static void RunRuntimeAction(Action action, string operation)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("Watcher::" + operation, ex);
        }
    }

    private static void RunOnApplicationDispatcher(
        Action action,
        System.Windows.Threading.DispatcherPriority priority = System.Windows.Threading.DispatcherPriority.Background
    )
    {
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.HasShutdownStarted)
        {
            return;
        }
        application.Dispatcher.BeginInvoke(action, priority);
    }

    private void PrepareRuntimeSessionWindows()
    {
        if (_disposed || ActivityWatcher is not { InGame: false, Data.PlaceId: > 0 })
            return;
        Voidstrap.Integrations.Overlays.RobloxOverlayAnchor.HoldBack(true);
        OpenRuntimeSessionWindows();
    }

    private void EnsureRuntimeSessionWindows()
    {
        if (_disposed || ActivityWatcher?.InGame != true)
        {
            return;
        }
        Voidstrap.Integrations.Overlays.RobloxOverlayAnchor.HoldBack(false);
        OpenRuntimeSessionWindows();
        RunRuntimeAction(Voidstrap.UI.Elements.ClassicTopBar.ClassicTopBarOverlay.Reconcile, "CreateClassicTopBar");
        RunRuntimeAction(ScreenColorEffect.ApplyConfigured, "ApplyScreenColors");
        RunRuntimeAction(Voidstrap.Integrations.MusicDucking.MusicDucker.Reconcile, "StartMusicDucking");
    }

    private void OpenRuntimeSessionWindows()
    {
        RunRuntimeAction(CrosshairWindow.Reconcile, "CreateCrosshair");
        RunRuntimeAction(() => OverlayWindow.Reconcile(ActivityWatcher), "CreateOverlay");
        RunRuntimeAction(Voidstrap.Integrations.Keystrokes.KeystrokeOverlayWindow.Reconcile, "CreateKeystrokes");
        RunRuntimeAction(Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.Reconcile, "CreateMusicIsland");
    }

    internal void RefreshOverlayLive()
    {
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.HasShutdownStarted)
            return;
        if (!application.Dispatcher.CheckAccess())
        {
            RunOnApplicationDispatcher(RefreshOverlayLive);
            return;
        }
        ReconcileRuntimeSessionWindows();
    }

    private void ReconcileRuntimeSessionWindows()
    {
        if (_disposed || ActivityWatcher?.InGame != true)
        {
            return;
        }

        RunRuntimeAction(CrosshairWindow.Reconcile, "RefreshCrosshair");
        RunRuntimeAction(Voidstrap.UI.Elements.ClassicTopBar.ClassicTopBarOverlay.Reconcile, "RefreshClassicTopBar");
        RunRuntimeAction(() => OverlayWindow.Reconcile(ActivityWatcher), "RefreshOverlay");
        RunRuntimeAction(Voidstrap.Integrations.Keystrokes.KeystrokeOverlayWindow.Reconcile, "RefreshKeystrokes");
        RunRuntimeAction(Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.ApplyVisualSettings, "RefreshMusicIsland");
        RunRuntimeAction(ScreenColorEffect.ApplyConfigured, "RefreshScreenColors");
        RunRuntimeAction(Voidstrap.Integrations.MusicDucking.MusicDucker.Reconcile, "RefreshMusicDucking");
    }

    private static void CloseRuntimeSessionWindows()
    {
        Application? application = Application.Current;
        if (application is null)
        {
            return;
        }

        Voidstrap.Integrations.Overlays.RobloxOverlayAnchor.HoldBack(false);
        RunRuntimeAction(CrosshairWindow.CloseAll, "CloseCrosshair");
        RunRuntimeAction(Voidstrap.UI.Elements.ClassicTopBar.ClassicTopBarOverlay.CloseAll, "CloseClassicTopBar");
        RunRuntimeAction(Voidstrap.Integrations.Keystrokes.KeystrokeOverlayWindow.CloseAll, "CloseKeystrokes");
        RunRuntimeAction(Voidstrap.Integrations.Overlays.MusicIslandOverlayWindow.CloseAll, "CloseMusicIsland");
        RunRuntimeAction(Voidstrap.Integrations.MusicDucking.MusicDucker.Stop, "StopMusicDucking");
        if (application.Resources["OverlayWindow"] is OverlayWindow overlay)
        {
            RunRuntimeAction(overlay.Close, "CloseOverlay");
        }
        application.Resources.Remove("OverlayWindow");
        ScreenColorEffect.Reset();
    }

    public void KillRobloxProcess()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            try
            {
                bool closed = false;
                if (Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow())
                {
                    closed = Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.TryCloseMocktail();
                }
                else if (Voidstrap.Platform.Linux.LinuxRosemary.IsPlayerRunning)
                {
                    closed = Voidstrap.Platform.Linux.LinuxRosemary.CloseAsync(Voidstrap.Platform.Linux.RosemaryApplication.Player).GetAwaiter().GetResult();
                }
                else if (Voidstrap.Platform.Linux.LinuxSoberProcessProbe.IsRunningNow())
                {
                    closed = Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.TryCloseSober();
                }

                if (closed)
                {
                    App.Logger.WriteLine("Watcher::KillRobloxProcess", "Closed the Roblox runtime");
                    return;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("Watcher::KillRobloxProcess", "The Roblox runtime could not be closed: " + ex.Message);
            }
        }

        if (_watcherData != null && _watcherData.ProcessId > 0)
            CloseProcess(_watcherData.ProcessId, force: true);
    }

    public static bool IsAnyRobloxRunning()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return Voidstrap.Utility.MacRobloxProcesses.IsGameRunning();
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            if (
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow()
                || Voidstrap.Platform.Linux.LinuxSoberProcessProbe.IsRunningNow()
            )
            {
                return true;
            }
        }
        try
        {
            Process[] processesByName = Process.GetProcessesByName(Voidstrap.Utility.Platform.RobloxPlayerProcessName);
            bool result = processesByName.Length != 0;
            Process[] array = processesByName;
            foreach (Process process in array)
            {
                try
                {
                    process.Dispose();
                }
                catch { }
            }
            return result;
        }
        catch
        {
            return false;
        }
    }

    public static void ForceShutdownAfterRobloxExit(string logIdent)
    {
        if (IsAnyRobloxRunning())
        {
            App.Terminate();
            return;
        }
        App.Terminate();
    }

    public void CloseProcess(int pid, bool force = false)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            App.Logger.WriteLine("Watcher::CloseProcess", $"Killing process '{process.ProcessName}' (pid={pid}, force={force})");
            if (process.HasExited)
            {
                App.Logger.WriteLine("Watcher::CloseProcess", $"PID {pid} has already exited");
            }
            else if (force)
            {
                process.Kill();
            }
            else
            {
                process.CloseMainWindow();
            }
        }
        catch (ArgumentException)
        {
            App.Logger.WriteLine("Watcher::CloseProcess", $"PID {pid} already exited before close");
        }
        catch (InvalidOperationException)
        {
            App.Logger.WriteLine("Watcher::CloseProcess", $"PID {pid} exited during close");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("Watcher::CloseProcess", $"PID {pid} could not be closed", ex);
        }
    }

    private const int StartupCrashSeconds = 30;

    private const int CrashReportAgeSeconds = 60;

    private Action? _crashMessage;

    internal void ShowCrashMessage()
    {
        try
        {
            _crashMessage?.Invoke();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("Watcher::ShowCrashMessage", ex);
        }
    }

    private static void ShowDirectX12CrashMessage() => Frontend.ShowMessageBox(Strings.Ui_Bootstrapper_DirectX12_Crashed, MessageBoxImage.Warning);

    private const int CrashHandlerDelaySeconds = 60;

    private const int CrashHandlerPollSeconds = 5;

    private async Task MonitorModCrashAsync(DateTime sessionStartedUtc, CancellationToken token)
    {
        const int CheckIntervalMs = 2000;
        const int SettleSeconds = 120;
        bool startedOnDirectX12 = RobloxDirectX12.Active;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(CheckIntervalMs, token).ConfigureAwait(false);
                if (ModCrashGuard.HasCrashReportSince(sessionStartedUtc))
                {
                    if (!await RobloxExitsSoonAsync().ConfigureAwait(false))
                    {
                        App.Logger.WriteWarning(
                            "Watcher::MonitorModCrash",
                            "Roblox wrote a crash report but kept running, so it was not treated as a crash"
                        );
                        sessionStartedUtc = DateTime.UtcNow.AddSeconds(3);
                        continue;
                    }
                    if (startedOnDirectX12)
                    {
                        if (RobloxDirectX12.TurnOffAfterCrash(new Voidstrap.AppData.RobloxPlayerData().ExecutablePath))
                            _crashMessage = ShowDirectX12CrashMessage;
                        return;
                    }
                    IReadOnlyList<string> disabled = ModCrashGuard.HandleCrash();
                    _crashMessage = () => ReportModCrash(disabled);
                    return;
                }
                if ((DateTime.UtcNow - sessionStartedUtc).TotalSeconds >= SettleSeconds)
                {
                    ModCrashGuard.MarkHealthy();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("Watcher::MonitorModCrash", "The crash guard stopped: " + ex.Message);
        }
    }

    private async Task<bool> RobloxExitsSoonAsync()
    {
        if (_watcherData == null)
        {
            return true;
        }
        try
        {
            using Process roblox = Process.GetProcessById(_watcherData.ProcessId);
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await roblox.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private async Task DisableCrashHandlerWhenSettledAsync(DateTime sessionStartedUtc, CancellationToken token)
    {
        if (App.Settings.Prop.DisableCrash != true || _watcherData == null)
        {
            return;
        }
        try
        {
            using Process roblox = Process.GetProcessById(_watcherData.ProcessId);
            int stableSeconds = 0;
            while (stableSeconds < CrashHandlerDelaySeconds)
            {
                await Task.Delay(TimeSpan.FromSeconds(CrashHandlerPollSeconds), token).ConfigureAwait(false);
                roblox.Refresh();
                if (roblox.HasExited || ModCrashGuard.HasCrashReportSince(sessionStartedUtc))
                {
                    return;
                }
                bool settled = ActivityWatcher is { InGame: true, IsTeleporting: false } && roblox.Responding;
                stableSeconds = settled ? stableSeconds + CrashHandlerPollSeconds : 0;
            }
            DateTime robloxStartedUtc = roblox.StartTime.ToUniversalTime();
            foreach (Process handler in Process.GetProcessesByName("RobloxCrashHandler"))
            {
                using (handler)
                {
                    try
                    {
                        if (!handler.HasExited && handler.StartTime.ToUniversalTime() >= robloxStartedUtc.AddSeconds(-2))
                        {
                            handler.Kill();
                            App.Logger.WriteLine(
                                "Watcher::DisableCrashHandler",
                                "Closed CrashHandler " + handler.Id + " after Roblox stayed stable in game"
                            );
                        }
                    }
                    catch (Exception ex)
                        when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        App.Logger.WriteWarning(
                            "Watcher::DisableCrashHandler",
                            "CrashHandler " + handler.Id + " could not be closed: " + ex.Message
                        );
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            App.Logger.WriteWarning("Watcher::DisableCrashHandler", "The crash handler check stopped: " + ex.Message);
        }
    }

    private void ReportModCrash(IReadOnlyList<string> disabled)
    {
        if (disabled.Count == 0)
        {
            Frontend.ShowMessageBox(
                "Roblox crashed while starting. None of your recently added mods look responsible, so nothing was turned off. If it keeps happening, try turning off recent mods in My Mods.",
                MessageBoxImage.Warning
            );
            return;
        }
        if (_watcherData != null)
        {
            CloseProcess(_watcherData.ProcessId, force: true);
        }
        string list = string.Join("\n", disabled.Select(name => "  " + name));
        MessageBoxResult answer = Frontend.ShowMessageBox(
            "Roblox crashed while loading your mods, so Voidstrap turned these off:\n\n"
                + list
                + "\n\nYou can turn them back on in the settings. Launch Roblox again now?",
            MessageBoxImage.Warning,
            MessageBoxButton.YesNo,
            MessageBoxResult.Yes
        );
        if (answer == MessageBoxResult.Yes)
        {
            RelaunchRoblox();
        }
    }

    private static void RelaunchRoblox()
    {
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo { FileName = Paths.LaunchExecutable, UseShellExecute = false };
            startInfo.ArgumentList.Add("-player");
            string launchArgs = App.LaunchSettings.RobloxLaunchArgs ?? "";
            if (launchArgs.StartsWith("roblox", StringComparison.OrdinalIgnoreCase))
            {
                startInfo.ArgumentList.Add(launchArgs);
            }
            using Process? relaunch = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("Watcher::RelaunchRoblox", "Roblox could not be launched again: " + ex.Message);
        }
    }

    internal static bool IsHostingSession(int processId)
    {
        try
        {
            if (!Mutex.TryOpenExisting(SessionMarkerPrefix + processId, out Mutex? marker))
                return false;
            marker.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public async Task Run()
    {
        if (_disposed || !_lock.IsAcquired || _watcherData == null)
        {
            return;
        }
        using Mutex? sessionMarker = Voidstrap.Utility.Platform.IsWindows ? new Mutex(false, SessionMarkerPrefix + Environment.ProcessId) : null;
        Voidstrap.Integrations.Overlays.OverlayHub.MarkHostProcess();
        ActivityWatcher?.Start();
        Voidstrap.Integrations.Overlays.OverlayHub.Refresh();
        StartWindowManipulation();
        if (FullscreenModeActive)
            RunOnApplicationDispatcher(Voidstrap.Integrations.Fullscreen.RobloxFullscreen.Start);
        if (Voidstrap.Integrations.Fullscreen.RobloxTitleBarGuard.Enabled)
            RunOnApplicationDispatcher(Voidstrap.Integrations.Fullscreen.RobloxTitleBarGuard.Start);
        StartRuntimeOptimizer();
        DateTime sessionStartedUtc = ModCrashGuard.BeginSession();
        Task crashMonitor = MonitorModCrashAsync(sessionStartedUtc, _lifetimeCancellation.SafeToken());
        _ = DisableCrashHandlerWhenSettledAsync(sessionStartedUtc, _lifetimeCancellation.SafeToken());
        _ = RobloxPlayerGuard.WatchAsync(_lifetimeCancellation.SafeToken());
        _ = RobloxDirectX12.WatchAsync(_watcherData.ProcessId, _lifetimeCancellation.SafeToken());
        _ = JoinAlerts.WatchAsync(_lifetimeCancellation.SafeToken());
        using CancellationTokenSource controllerCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.SafeToken());
        Task controllerFeedback = _watcherData.ControllerFeedbackSupported
            ? Task.Run(() => DualSenseFeedback.RunAsync(_watcherData.ProcessId, controllerCancellation.Token))
            : Task.CompletedTask;
        try
        {
            await WaitForProcessExitAsync(_watcherData.ProcessId, _lifetimeCancellation.SafeToken()).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            await controllerCancellation.CancelAsync().ConfigureAwait(false);
            await controllerFeedback.ConfigureAwait(false);
        }
        Voidstrap.Integrations.Overlays.OverlayHub.SetRobloxProcessRunning(false);
        Voidstrap.Integrations.Fullscreen.RobloxTitleBarGuard.Shutdown();
        await RobloxPlayerGuard.WaitForLaunchAsync(_lifetimeCancellation.SafeToken()).ConfigureAwait(false);
        if (AnotherRobloxRunning(_watcherData.ProcessId))
        {
            App.Logger.WriteLine("Watcher::Run", "Another Roblox took over this session, handing the watcher to it");
            return;
        }
        bool crashed = ModCrashGuard.HasCrashReportSince(DateTime.UtcNow.AddSeconds(-CrashReportAgeSeconds));
        if (crashed || DateTime.UtcNow - sessionStartedUtc < TimeSpan.FromSeconds(StartupCrashSeconds))
        {
            await Task.WhenAny(crashMonitor, Task.Delay(5000)).ConfigureAwait(false);
        }
        if (RobloxDirectX12.Active && RobloxDirectX12.EndSession(new Voidstrap.AppData.RobloxPlayerData().ExecutablePath, crashed))
            _crashMessage = ShowDirectX12CrashMessage;
        if (_watcherData.AutoclosePids != null)
        {
            foreach (int autoclosePid in _watcherData.AutoclosePids)
            {
                CloseProcess(autoclosePid);
            }
        }
        ReopenSettingsForTestMode();
        ReopenHomeAfterRobloxCloses();
    }

    private static bool AnotherRobloxRunning(int exitedProcessId)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            foreach (int processId in UnixSystem.ProcessIds())
            {
                if (processId != exitedProcessId
                    && UnixSystem.ProcessName(processId)?.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase) == true)
                    return true;
            }
            foreach (int processId in Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.GetMocktailProcessIds())
            {
                if (processId != exitedProcessId)
                    return true;
            }
            return false;
        }

        Process[] processes = Process.GetProcessesByName(Voidstrap.Utility.Platform.RobloxPlayerProcessName);
        bool found = false;
        foreach (Process process in processes)
        {
            if (process.Id != exitedProcessId)
                found = true;
            process.Dispose();
        }
        return found;
    }

    private const int ExitPollMilliseconds = 1000;

    private static async Task WaitForProcessExitAsync(int processId, CancellationToken token)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            string? linuxName = UnixSystem.ProcessName(processId);
            while (linuxName != null && string.Equals(UnixSystem.ProcessName(processId), linuxName, StringComparison.Ordinal))
                await Task.Delay(ExitPollMilliseconds, token).ConfigureAwait(false);
            return;
        }
        string? processName = null;
        try
        {
            using Process process = Process.GetProcessById(processId);
            processName = process.ProcessName;
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            App.Logger.WriteLine("Watcher::WaitForProcessExitAsync", $"Roblox closed with code 0x{(uint)process.ExitCode:X8}");
            return;
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            App.Logger.WriteWarning(
                "Watcher::WaitForProcessExitAsync",
                $"Roblox process {processId} does not allow a wait handle ({ex.Message}), watching it by polling instead"
            );
        }
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(ExitPollMilliseconds, token).ConfigureAwait(false);
            if (!IsProcessAlive(processId, processName))
            {
                return;
            }
        }
    }

    private static bool IsProcessAlive(int processId, string? processName)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return processName == null || string.Equals(process.ProcessName, processName, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void ReopenSettingsForTestMode()
    {
        if (_disposed || _lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }
        ReopenSettingsForTestModeOnce();
    }

    private void ReopenHomeAfterRobloxCloses()
    {
        if (!_disposed && !_lifetimeCancellation.IsCancellationRequested)
            ReopenHomeIfEnabled("Roblox closed");
    }

    internal static void ReopenHomeIfEnabled(string reason)
    {
        const string LOG_IDENT = "Watcher::ReopenHomeIfEnabled";

        if (
            !Voidstrap.Utility.Platform.IsWindows
            || !App.Settings.Prop.ReopenAfterRobloxCloses
            || App.Settings.Prop.LaunchWithoutVoidstrap
            || App.LaunchSettings.TestModeFlag.Active
        )
        {
            return;
        }
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo { FileName = Paths.LaunchExecutable, UseShellExecute = false };
            startInfo.ArgumentList.Add("-settings");
            startInfo.ArgumentList.Add(Voidstrap.UI.TaskbarJumpList.HomeView);
            using Process? settingsProcess = Process.Start(startInfo);
            App.Logger.Write(
                settingsProcess != null ? LogSeverity.Info : LogSeverity.Warning,
                LOG_IDENT,
                settingsProcess == null ? "Voidstrap could not reopen: " + reason : reason + ", Voidstrap reopened on the Home page"
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private static int _testModeReopened;

    internal static void ReopenSettingsForTestModeOnce()
    {
        if (!App.LaunchSettings.TestModeFlag.Active || Interlocked.Exchange(ref _testModeReopened, 1) != 0)
        {
            return;
        }
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo { FileName = Paths.LaunchExecutable, UseShellExecute = false };
            startInfo.ArgumentList.Add("-settings");
            startInfo.ArgumentList.Add("-testmode");
            using Process? settingsProcess = Process.Start(startInfo);
            if (settingsProcess == null)
            {
                App.Logger.WriteWarning("Watcher::ReopenSettingsForTestMode", "Settings did not reopen, the test mode cycle has stopped");
                return;
            }
            App.Logger.WriteLine("Watcher::ReopenSettingsForTestMode", "Roblox closed, settings reopened for the next test mode pass");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("Watcher::ReopenSettingsForTestMode", ex);
        }
    }

    public static bool FullscreenModeActive =>
        Voidstrap.Utility.Platform.IsWindows && (App.Settings.Prop.FakeBorderlessFullscreen || App.Settings.Prop.FakeExclusiveFullscreen);

    private static bool IsWindowManipulationEnabled()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            return false;
        }

        var prop = App.Settings.Prop;
        if (
            prop.CycleTitleWithGameName
            || prop.UseGameIconForRobloxWindow
            || prop.RobloxIcon != Voidstrap.Enums.BootstrapperIcon.IconVoidstrap
            || Voidstrap.Utility.RobloxWindowIcons.HasOverrides
        )
        {
            return true;
        }
        return !string.IsNullOrWhiteSpace(prop.RobloxTitle) && prop.RobloxTitle != "Voidstrap";
    }

    private delegate bool WatcherEnumWindowsProc(IntPtr hwnd, IntPtr lparam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(IntPtr callback, IntPtr lparam);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private partial struct WatcherRect
    {
        public int Left;

        public int Top;

        public int Right;

        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(IntPtr hwnd, out WatcherRect rect);

    private IntPtr FindControlledWindow()
    {
        int pid = _watcherData?.ProcessId ?? 0;
        return pid > 0 ? FindRobloxGameWindow(pid, includeMinimized: true) : IntPtr.Zero;
    }

    private void ApplyGameTitle(IntPtr hwnd, string? title)
    {
        WindowManipulation? manipulation = _windowManipulation;
        if (manipulation != null)
        {
            manipulation.SetGameTitle(title);
            return;
        }
        SetWindowTitle(hwnd, title ?? "Roblox");
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowTitle(IntPtr hWnd, string text);

    private static IntPtr FindRobloxGameWindow(int processId, bool includeMinimized = false)
    {
        IntPtr best = IntPtr.Zero;
        long bestArea = includeMinimized ? -1 : 0;
        uint target = (uint)processId;

        try
        {
            WatcherEnumWindowsProc callback = delegate (IntPtr hwnd, IntPtr lparam)
            {
                if (!IsWindowVisible(hwnd) || (!includeMinimized && IsIconic(hwnd)))
                    return true;

                GetWindowThreadProcessId(hwnd, out uint owner);
                if (owner != target)
                    return true;

                char[] className = new char[64];
                int classLength = GetClassName(hwnd, className, className.Length);
                if (!className.AsSpan(0, Math.Max(0, classLength)).SequenceEqual("WINDOWSCLIENT"))
                    return true;

                if (!GetClientRect(hwnd, out WatcherRect rect))
                    return true;

                long area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = hwnd;
                }

                return true;
            };
            _ = EnumWindows(Marshal.GetFunctionPointerForDelegate(callback), IntPtr.Zero);
            GC.KeepAlive(callback);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("Watcher::FindRobloxGameWindow", "Window search failed: " + ex.Message);
            return IntPtr.Zero;
        }

        return best;
    }

    private void StartWindowManipulation()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            if (
                ActivityWatcher != null
                && Voidstrap.Integrations.LinuxRobloxWindow.IsEnabled
                && Voidstrap.Integrations.Overlays.OverlaySettings.SoberHasX11Window
            )
            {
                lock (_lifecycleGate)
                {
                    if (!_disposed)
                        _linuxRobloxWindow = Voidstrap.Integrations.LinuxRobloxWindow.Start(ActivityWatcher);
                }
            }
            return;
        }
        if (_watcherData == null || !IsWindowManipulationEnabled())
        {
            return;
        }
        int pid = _watcherData.ProcessId;
        CancellationToken token = _lifetimeCancellation.SafeToken();
        _windowManipulationTask = Task.Run(
            async delegate
            {
                try
                {
                    using Process process = Process.GetProcessById(pid);
                    IntPtr handle = IntPtr.Zero;
                    for (int i = 0; i < 120 && !token.IsCancellationRequested && !process.HasExited; i++)
                    {
                        try
                        {
                            process.Refresh();
                            handle = FindRobloxGameWindow(pid);
                            if (handle == IntPtr.Zero)
                                handle = process.MainWindowHandle;
                        }
                        catch { }
                        if (handle != IntPtr.Zero)
                        {
                            break;
                        }
                        await Task.Delay(500, token);
                    }
                    if (!token.IsCancellationRequested && !(handle == IntPtr.Zero))
                    {
                        WindowManipulation manipulation = new WindowManipulation((long)handle, pid, ActivityWatcher);
                        lock (_lifecycleGate)
                        {
                            if (_disposed || token.IsCancellationRequested)
                            {
                                manipulation.Dispose();
                                return;
                            }
                            _windowManipulation = manipulation;
                            manipulation.Start();
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning("Watcher::StartWindowManipulation", "The Roblox window changes could not be started: " + ex.Message);
                }
            }
        );
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (Voidstrap.Utility.Platform.IsWindows)
            Voidstrap.Integrations.Overlays.OverlayHub.SetRobloxProcessRunning(false);
        if (_robloxClientProcess != null)
        {
            _robloxClientProcess.Exited -= OnRobloxClientExited;
            _robloxClientProcess.Dispose();
            _robloxClientProcess = null;
        }
        _virtualDisplay?.Dispose();
        _virtualDisplay = null;
        Voidstrap.Integrations.Overlays.OverlayHub.ReleaseLinuxGameplayLease();
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
        _lifetimeCancellation.Cancel();
        lock (_lifecycleGate) { }
        App.Logger.WriteLine("Watcher::Dispose", "Disposing Watcher");
        App.Settings.ExternalChangesAdopted -= OnExternalSettingsAdopted;
        try
        {
            if (_settingsWatcher != null)
            {
                _settingsWatcher.EnableRaisingEvents = false;
                _settingsWatcher.Changed -= SettingsFileChanged;
                _settingsWatcher.Created -= SettingsFileChanged;
                _settingsWatcher.Renamed -= SettingsFileRenamed;
                _settingsWatcher.Dispose();
                _settingsWatcher = null;
            }
            _settingsPollTimer?.Dispose();
            _settingsPollTimer = null;
            if (_settingsReloadTimer != null)
            {
                _settingsReloadTimer.DisposeAsync().AsTask().ConfigureAwait(continueOnCapturedContext: false).GetAwaiter().GetResult();
            }
            _settingsReloadTimer = null;
        }
        catch { }
        WaitForBackgroundTask(_windowManipulationTask);
        _windowManipulationTask = null;
        try
        {
            _runtimeOptimizer?.Dispose();
            _runtimeOptimizer = null;
        }
        catch { }
        try
        {
            _tasxOptimizer?.Dispose();
            _tasxOptimizer = null;
            _macTasxOptimizer?.Dispose();
            _macTasxOptimizer = null;
        }
        catch { }
        try
        {
            _linuxResourceOptimizer?.Dispose();
            _linuxResourceOptimizer = null;
        }
        catch { }
        try
        {
            WindowController?.Dispose();
            WindowController = null;
        }
        catch { }
        try
        {
            _windowManipulation?.Dispose();
            _windowManipulation = null;
            _linuxRobloxWindow?.Dispose();
            _linuxRobloxWindow = null;
        }
        catch { }
        try
        {
            ServerMatchmaker?.Dispose();
            ServerMatchmaker = null;
        }
        catch { }
        try
        {
            HistoryPersister?.Dispose();
            HistoryPersister = null;
        }
        catch { }
        try
        {
            IntegrationWatcher?.Dispose();
            IntegrationWatcher = null;
        }
        catch { }
        try
        {
            _notifyIcon?.Dispose();
            _notifyIcon = null;
        }
        catch { }
        try
        {
            RichPresence?.Dispose();
            RichPresence = null;
        }
        catch { }
        try
        {
            if (ActivityWatcher != null)
            {
                UnfollowGames(ActivityWatcher);
            }
            ActivityWatcher?.OnAppClose -= OnActivityAppClose;
            ActivityWatcher?.Dispose();
            ActivityWatcher = null;
        }
        catch { }
        RunOnApplicationDispatcher(CloseRuntimeSessionWindows);
        try
        {
            _lock.Dispose();
        }
        catch { }
        _lifetimeCancellation.Dispose();
        MemoryManager.SetGameplayActive(false);
        GC.SuppressFinalize(this);
    }

    private static void WaitForBackgroundTask(Task? task)
    {
        if (task == null)
        {
            return;
        }
        try
        {
            task.ConfigureAwait(continueOnCapturedContext: false).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
        catch { }
    }
}
