using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Enums;
using Voidstrap.Extensions;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Clipper;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models;
using Voidstrap.Models.APIs;
using Voidstrap.Models.Entities;
using Voidstrap.Models.Persistable;
using Voidstrap.Resources;
using Voidstrap.UI.Chat;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Crosshair;
using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.ViewModels.Settings;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Voidstrap.UI.Elements.ContextMenu;

public partial class MenuContainer : WpfUiWindow
{
    private const int SessionDockHotkeyId = 0x564C;
    private const int ClipperHotkeyId = 0x564F;
    private const int ClipperRecordHotkeyId = 0x5652;

    private const int CrosshairHotkeyId = 0x5651;
    private static MenuContainer? _currentInstance;
    private readonly Watcher _watcher;
    private readonly ActivityWatcher? _activityWatcher;
    private readonly DispatcherTimer _memoryTimer;
    private readonly DispatcherTimer _playTimer;
    private readonly HwndSource? _source;
    private readonly IntPtr _handle;

    private readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();

    private readonly CancellationToken _lifetime;
    private readonly object _sessionSync = new object();

    private DateTime _closestServerBackoffUntilUtc = DateTime.MinValue;
    private ServerInfo? _lastClosestServer;
    private long _lastClosestPlaceId;
    private int _memoryUpdateActive;
    private DateTime _lastMemoryRefreshUtc = DateTime.MinValue;
    private int _joinClosestActive;

    private ServerInformation? _serverInformationWindow;
    private SessionDock? _sessionDock;

    private ServerHistory? _gameHistoryWindow;

    private MusicPlayer? _musicPlayerWindow;

    private GamePassConsole? _gamePassWindow;

    private OutputConsole? _outputConsole;

    private DiagnosticsWindow? _diagnosticsWindow;

    private CancellationTokenSource? _sessionCts;

    private bool _closed;
    private bool _frameGenUsed;
    private bool _frameWarpUsed;
    private bool _sessionDockHotkeyRegistered;
    private bool _riShadeHotkeyRegistered;
    private IDisposable? _portableRiShadeHome;
    private IDisposable? _portableRiShadeInsert;


    private bool _clipperHotkeyRegistered;
    private bool _clipperRecordHotkeyRegistered;
    private OverlayShortcut? _registeredShortcut;
    private OverlayShortcut? _registeredClipperShortcut;
    private OverlayShortcut? _registeredClipperRecordShortcut;
    private OverlayShortcut? _takenClipperShortcut;

    private OverlayShortcut? _takenClipperRecordShortcut;
    private IDisposable? _portableHotkey;
    private IDisposable? _portableClipperHotkey;
    private IDisposable? _portableClipperRecordHotkey;
    private bool _sessionDockHotkeySuspended;
    private bool _clipperHotkeySuspended;
    private bool _crosshairHotkeyRegistered;
    private bool _crosshairHotkeySuspended;
    private OverlayShortcut? _registeredCrosshairShortcut;
    private IDisposable? _portableCrosshairHotkey;
    private readonly Dictionary<int, string> _catalogHotkeyCommands = [];
    private string _registeredCatalog = string.Empty;
    private readonly Dictionary<int, IDisposable> _portableCatalogHotkeys = [];
    private readonly ClipperIndicator? _clipperIndicator;
    private int _clipperTriggered;
    private SessionNotifier? _sessionNotifier;

    private RobloxScreenshotWatcher? _screenshotWatcher;

    private NotificationWindow? _screenshotNotification;

    private static string TrimWithThreeDots(string text, int maxChars = 18)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
        {
            return text;
        }
        int num = maxChars - "...".Length;
        if (num <= 0)
        {
            return "...";
        }
        return string.Concat(text.AsSpan(0, num), "...");
    }

    private DateTime _flagsWriteTimeUtc = DateTime.MinValue;

    private long _currentGameIconPlaceId;

    private System.Windows.Media.ImageSource? CurrentGameIconSource() => CurrentGameIcon.Source;

    private void LoadFlags()
    {
        try
        {
            string path = Path.Combine(Paths.Mods, "ClientSettings", "ClientAppSettings.json");
            if (!File.Exists(path))
            {
                _flagsWriteTimeUtc = DateTime.MinValue;
                FlagsTextBlock.Text = "Flags: 0";
                return;
            }
            DateTime writeTime = File.GetLastWriteTimeUtc(path);
            if (writeTime == _flagsWriteTimeUtc)
                return;
            _flagsWriteTimeUtc = writeTime;
            int totalFlags = Voidstrap
                .Utility.JsonFile.Deserialize<Dictionary<string, JsonElement>>(path, JsonOptions.Tolerant, 16777216)
                .Count;
            FlagsTextBlock.Text = $"Flags: {totalFlags}";
        }
        catch
        {
            _flagsWriteTimeUtc = DateTime.MinValue;
            FlagsTextBlock.Text = "Flags: Error";
        }
    }

    public MenuContainer(Watcher watcher)
    {
        _lifetime = _lifetimeCts.Token;
        _watcher = watcher ?? throw new ArgumentNullException(nameof(watcher));
        _activityWatcher = watcher.ActivityWatcher;
        InitializeComponent();
        _currentInstance = this;
        SpotifyEngine.Shared.EngineStateChanged += OnSpotifyEngineStateChanged;
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            _handle = new WindowInteropHelper(this).EnsureHandle();
            _source = HwndSource.FromHwnd(_handle);
            _source?.AddHook(WindowMessage);
        }
        RefreshSessionDockHotkey();
        RefreshCatalogHotkeys();
        RefreshRiShadeHotkey();
        RefreshClipperHotkey();
        RefreshCrosshairHotkey();
        if (ClipperService.Supported)
        {
            _clipperIndicator = new ClipperIndicator();
            ClipperService.ClipSaved += OnClipSaved;
            ClipperService.Failed += OnClipperFailed;
            ClipperService.BeginSession(_activityWatcher != null);
        }
        MenuContainerViewModel dataContext = (MenuContainerViewModel)(base.DataContext = new MenuContainerViewModel());
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            LoadFlags();
#if CROSSPLAT
            AttachTrayMenuProvider();
#endif
        }

        if (base.ContextMenu != null)
        {
            base.ContextMenu.DataContext = dataContext;
            base.ContextMenu.Opened += ContextMenu_Opened;
            base.ContextMenu.Closed += ContextMenu_Closed;
        }
        _memoryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10L) };
        _memoryTimer.Tick += MemoryTimer_Tick;
        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1L) };
        _playTimer.Tick += PlayTimer_Tick;
        if (_activityWatcher != null)
        {
            _activityWatcher.OnLogOpen += ActivityWatcher_OnLogOpen;
            _activityWatcher.OnGameJoin += ActivityWatcher_OnGameJoin;
            _activityWatcher.OnGameLeave += ActivityWatcher_OnGameLeave;
            if (!App.Settings.Prop.UseDisableAppPatch)
            {
                GameHistoryMenuItem.Visibility = Visibility.Visible;
            }
            MusicMenuItem.Visibility = Visibility.Visible;
        }
        if (_watcher.RichPresence != null)
        {
            RichPresenceMenuItem.Visibility = Visibility.Visible;
        }
        SyncFrameGenItems();
        SyncSpotifyItems();
        VersionTextBlock.Text = "Voidstrap v" + App.Version;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            SettingsMenuItem.Visibility = Visibility.Visible;
        if (!string.IsNullOrEmpty(_activityWatcher?.LogLocation))
            LogTracerMenuItem.Visibility = Visibility.Visible;
        if (_activityWatcher?.InGame == true)
            ActivityWatcher_OnGameJoin(_activityWatcher, EventArgs.Empty);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(PrewarmJoinNotification));
    }

    public static void SyncSessionDockHotkey()
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        if (!instance.Dispatcher.CheckAccess())
        {
            instance.Dispatcher.BeginInvoke(new Action(instance.RefreshSessionDockHotkey));
            return;
        }
        instance.RefreshSessionDockHotkey();
    }

    public static void SyncCatalogHotkeys()
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        if (!instance.Dispatcher.CheckAccess())
        {
            instance.Dispatcher.BeginInvoke(new Action(instance.RefreshCatalogHotkeys));
            return;
        }
        instance.RefreshCatalogHotkeys();
    }

    private const int CatalogHotkeyBase = 0x5800;
    private const int CatalogHotkeyLimit = 0x58FF;

    private void RefreshCatalogHotkeys()
    {
        if (_closed)
            return;
        string requested = string.Join(
            '|',
            (App.Settings.Prop.SessionKeybindings ?? []).Where(entry => entry.Value?.IsSet == true).Select(entry => $"{entry.Key}:{entry.Value.Modifiers}:{entry.Value.Key}")
        );
        if (requested == _registeredCatalog)
            return;
        _registeredCatalog = requested;
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            foreach (int id in _catalogHotkeyCommands.Keys.ToArray())
                UnregisterHotKey(_handle, id);
        }
        foreach (IDisposable hotkey in _portableCatalogHotkeys.Values)
            hotkey.Dispose();
        _catalogHotkeyCommands.Clear();
        _portableCatalogHotkeys.Clear();

        int idCounter = CatalogHotkeyBase;
        foreach (KeyValuePair<string, OverlayShortcut> entry in App.Settings.Prop.SessionKeybindings ?? [])
        {
            if (idCounter > CatalogHotkeyLimit || entry.Value?.IsSet != true)
                continue;
            int id = idCounter++;
            _catalogHotkeyCommands[id] = entry.Key;
            if (Voidstrap.UI.PortableOverlay.Active)
            {
                string command = entry.Key;
                IDisposable? hotkey = RegisterPortableShortcut(
                    entry.Value,
                    () =>
                    {
                        if (!_closed && !Dispatcher.HasShutdownStarted)
                            Dispatcher.BeginInvoke(new Action(() => ExecuteCatalogHotkey(command)));
                    }
                );
                if (hotkey != null)
                    _portableCatalogHotkeys[id] = hotkey;
            }
            else if (Voidstrap.Utility.Platform.IsWindows)
                RegisterHotKey(_handle, id, entry.Value.Modifiers | 0x4000, entry.Value.Key);
        }
    }

    private void ExecuteCatalogHotkey(string command)
    {
        if (_closed)
            return;
        try
        {
            if (SessionDock.IsMusicCatalogKeybinding(command))
            {
                if (_activityWatcher is { InGame: true } || App.Settings.Prop.AllowMusicIslandShortcutsOutsideGame)
                    SessionDock.TryRunGlobalCatalogKeybinding(command);
                return;
            }
            if (command == "Music")
            {
                if (_activityWatcher is { InGame: true } activityWatcher)
                {
                    SessionDock activeDock = EnsureCurrentGameDock(activityWatcher);
                    activeDock.OpenForCatalogAction();
                    activeDock.RunCatalogKeybinding(command);
                }
                else if (_activityWatcher != null && App.Settings.Prop.AllowMusicIslandShortcutsOutsideGame)
                {
                    ShowMusicPlayerWindow();
                }
                return;
            }
            if (_activityWatcher is not { InGame: true })
                return;
            if (_activityWatcher == null)
            {
                if (_sessionDock != null)
                    _sessionDock.RunCatalogKeybinding(command);
                return;
            }
            SessionDock dock = EnsureSessionDock(_activityWatcher);
            dock.RunCatalogKeybinding(command);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::CatalogHotkey", ex);
        }
    }

    public static void SyncRiShadeHotkey()
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        if (!instance.Dispatcher.CheckAccess())
        {
            instance.Dispatcher.BeginInvoke(new Action(instance.RefreshRiShadeHotkey));
            return;
        }
        instance.RefreshRiShadeHotkey();
    }

    private void RefreshRiShadeHotkey()
    {
        if (_closed)
            return;
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        bool wanted = App.Settings.Prop.RiShadeEnabled && Voidstrap.Integrations.RiShade.LinuxRiShadeShaders.RuntimeSupported && _activityWatcher != null;
        if (wanted == _riShadeHotkeyRegistered)
            return;
        _portableRiShadeHome?.Dispose();
        _portableRiShadeInsert?.Dispose();
        _portableRiShadeHome = null;
        _portableRiShadeInsert = null;
        _riShadeHotkeyRegistered = false;
        if (wanted)
        {
            Action toggle = () =>
            {
                if (!_closed && !Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(() => Voidstrap.Integrations.RiShade.RiShadePanel.Toggle()));
            };
            _portableRiShadeHome = Voidstrap.Platform.Linux.LinuxGlobalHotkey.Register(0, 0x24, toggle);
            _portableRiShadeInsert = Voidstrap.Platform.Linux.LinuxGlobalHotkey.Register(0, 0x2D, toggle);
            _riShadeHotkeyRegistered = _portableRiShadeHome != null || _portableRiShadeInsert != null;
            App.Logger.Write(_riShadeHotkeyRegistered ? LogSeverity.Info : LogSeverity.Warning, "MenuContainer", _riShadeHotkeyRegistered
                ? "RiShade overlay listens for Home and Insert (Fn may be handled by the keyboard itself)"
                : "RiShade overlay Home/Insert shortcuts could not be registered");
        }
    }

    public static void SuspendSessionDockHotkey(bool suspend)
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        instance.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                instance._sessionDockHotkeySuspended = suspend;
                instance.RefreshSessionDockHotkey();
            })
        );
    }

    // Whether a shortcut can be registered, it fails when another app already owns it
    public static bool TryShortcut(OverlayShortcut shortcut)
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed || shortcut.Key == 0)
            return true;
        if (
            shortcut.SameAs(instance._registeredShortcut)
            || shortcut.SameAs(instance._registeredClipperShortcut)
            || shortcut.SameAs(instance._registeredClipperRecordShortcut)
            || shortcut.SameAs(instance._registeredCrosshairShortcut)
        )
            return true;
        if (Voidstrap.UI.PortableOverlay.Active)
        {
            using IDisposable? probe = RegisterPortableShortcut(shortcut, IgnoreShortcut);
            return probe != null;
        }
        const int probeId = 0x564D;
        if (!RegisterHotKey(instance._handle, probeId, shortcut.Modifiers | 0x4000, shortcut.Key))
            return false;
        UnregisterHotKey(instance._handle, probeId);
        return true;
    }

    public static string ShortcutText =>
        App.Settings.Prop.SessionDockShortcut is { IsSet: true } shortcut ? shortcut.Describe() : string.Empty;

    private void RefreshSessionDockHotkey()
    {
        if (_closed)
            return;
        OverlayShortcut shortcut = App.Settings.Prop.SessionDockShortcut ??= new OverlayShortcut();
        bool enabled = App.Settings.Prop.SessionDockEnabled && _activityWatcher != null && shortcut.IsSet && !_sessionDockHotkeySuspended;
        if (enabled && _sessionDockHotkeyRegistered && shortcut.SameAs(_registeredShortcut))
            return;
        if (_sessionDockHotkeyRegistered)
        {
            if (Voidstrap.Utility.Platform.IsWindows)
                UnregisterHotKey(_handle, SessionDockHotkeyId);
            _portableHotkey?.Dispose();
            _portableHotkey = null;
            _sessionDockHotkeyRegistered = false;
            _registeredShortcut = null;
        }
        if (!enabled)
        {
            // Only turning the dock off closes it, pausing the shortcut while a new one is recorded does not
            if (!App.Settings.Prop.SessionDockEnabled)
                CloseSessionDock();
            return;
        }
        // MOD_NOREPEAT so holding the keys does not toggle the dock over and over
        if (Voidstrap.UI.PortableOverlay.Active)
        {
            _portableHotkey = RegisterPortableShortcut(shortcut, OnPortableShortcut);
            _sessionDockHotkeyRegistered = _portableHotkey != null;
        }
        else
            _sessionDockHotkeyRegistered = RegisterHotKey(_handle, SessionDockHotkeyId, shortcut.Modifiers | 0x4000, shortcut.Key);
        if (_sessionDockHotkeyRegistered)
        {
            _registeredShortcut = shortcut.Copy();
            App.Logger.WriteLine("MenuContainer", shortcut.Describe() + " opens the dock");
        }
        else
            App.Logger.WriteWarning("MenuContainer", shortcut.Describe() + " could not be registered because the shortcut is unavailable");
    }

    private static void IgnoreShortcut() { }

    private static IDisposable? RegisterPortableShortcut(OverlayShortcut shortcut, Action callback)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            return Voidstrap.Platform.Linux.LinuxGlobalHotkey.Register(shortcut.Modifiers, shortcut.Key, callback);
        if (Voidstrap.Utility.Platform.IsMacOS)
            return Voidstrap.Platform.MacOS.MacOSGlobalHotkey.Register(shortcut.Modifiers, shortcut.Key, callback);
        return null;
    }

    private void OnPortableShortcut()
    {
        if (!_closed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(HandlePortableShortcut));
    }

    private void HandlePortableShortcut()
    {
        if (_closed || !_sessionDockHotkeyRegistered)
            return;
        try
        {
            ToggleSessionDock();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::HandlePortableShortcut", ex);
            CloseSessionDock();
        }
    }

    private void CloseSessionDock()
    {
        SessionDock? dock = _sessionDock;
        _sessionDock = null;
        if (dock == null)
            return;
        dock.Closed -= SessionDock_Closed;
        try
        {
            dock.Close();
        }
        catch (InvalidOperationException) { }
    }

    private void SessionDock_Closed(object? sender, EventArgs e)
    {
        if (sender is not SessionDock dock)
            return;
        dock.Closed -= SessionDock_Closed;
        if (ReferenceEquals(_sessionDock, dock))
            _sessionDock = null;
    }

    public static void SyncCrosshairHotkey()
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        instance.Dispatcher.BeginInvoke(new Action(instance.RefreshCrosshairHotkey));
    }

    public static void SuspendCrosshairHotkey(bool suspend)
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        instance._crosshairHotkeySuspended = suspend;
        instance.Dispatcher.BeginInvoke(new Action(instance.RefreshCrosshairHotkey));
    }

    private void RefreshCrosshairHotkey()
    {
        if (_closed)
            return;
        OverlayShortcut shortcut = App.Settings.Prop.CrosshairShortcut ??= new OverlayShortcut
        {
            Modifiers = OverlayShortcut.Alt,
            Key = 0x58,
        };
        bool enabled = App.Settings.Prop.CrosshairShortcutEnabled && shortcut.IsSet && !_crosshairHotkeySuspended;
        if (enabled && _crosshairHotkeyRegistered && shortcut.SameAs(_registeredCrosshairShortcut))
            return;
        if (_crosshairHotkeyRegistered)
        {
            if (Voidstrap.Utility.Platform.IsWindows)
                UnregisterHotKey(_handle, CrosshairHotkeyId);
            _portableCrosshairHotkey?.Dispose();
            _portableCrosshairHotkey = null;
            _crosshairHotkeyRegistered = false;
            _registeredCrosshairShortcut = null;
        }
        if (!enabled)
            return;
        if (Voidstrap.UI.PortableOverlay.Active)
        {
            _portableCrosshairHotkey = RegisterPortableShortcut(shortcut, OnPortableCrosshairShortcut);
            _crosshairHotkeyRegistered = _portableCrosshairHotkey != null;
        }
        else
        {
            _crosshairHotkeyRegistered = RegisterHotKey(_handle, CrosshairHotkeyId, shortcut.Modifiers | 0x4000, shortcut.Key);
        }
        if (_crosshairHotkeyRegistered)
            _registeredCrosshairShortcut = shortcut.Copy();
        else
            App.Logger.WriteWarning("MenuContainer", shortcut.Describe() + " could not be registered for the crosshair");
    }

    private void OnPortableCrosshairShortcut()
    {
        if (!_closed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(ToggleCrosshairFromHotkey));
    }

    private void ToggleCrosshairFromHotkey()
    {
        if (_closed || !App.Settings.Prop.CrosshairShortcutEnabled)
            return;
        try
        {
            CrosshairPresetStore.Instance.SetEnabled(!App.Settings.Prop.Crosshair);
            App.Logger.WriteLine(
                "MenuContainer",
                "Crosshair turned " + (App.Settings.Prop.Crosshair ? "on" : "off") + " from its shortcut"
            );
            System
                .Windows.Application.Current?.Windows.OfType<Voidstrap.UI.Elements.Settings.MainWindow>()
                .FirstOrDefault()
                ?.RefreshCurrentPage();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::ToggleCrosshairFromHotkey", ex);
        }
    }

    public static void SyncClipperHotkey()
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        instance.Dispatcher.BeginInvoke(new Action(instance.RefreshClipperHotkey));
    }

    public static void SuspendClipperHotkey(bool suspend)
    {
        MenuContainer? instance = _currentInstance;
        if (instance == null || instance._closed)
            return;
        instance.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                instance._clipperHotkeySuspended = suspend;
                instance.RefreshClipperHotkey();
            })
        );
    }

    private void RefreshClipperHotkey()
    {
        if (_closed)
            return;
        _sessionDock?.UpdateClipperVisibility();
        OverlayShortcut none = new() { Key = 0, Modifiers = 0 };
        bool active = ClipperService.Enabled && !_clipperHotkeySuspended;
        OverlayShortcut save = active && ClipperService.ClipMode ? ClipperService.SaveShortcut : none;
        OverlayShortcut record = active ? ClipperService.RecordShortcut : none;
        if (record.SameAs(save))
            record = none;
        if (save.SameAs(_registeredClipperShortcut ?? none) && record.SameAs(_registeredClipperRecordShortcut ?? none))
            return;
        ReleaseClipperHotkeys();
        RegisterClipperShortcut(ClipperHotkeyId, save, OnPortableClipperShortcut, ref _clipperHotkeyRegistered, ref _portableClipperHotkey, ref _registeredClipperShortcut, ref _takenClipperShortcut);
        RegisterClipperShortcut(ClipperRecordHotkeyId, record, OnPortableClipperRecordShortcut, ref _clipperRecordHotkeyRegistered, ref _portableClipperRecordHotkey, ref _registeredClipperRecordShortcut, ref _takenClipperRecordShortcut);
    }

    private void RegisterClipperShortcut(
        int id,
        OverlayShortcut shortcut,
        Action portable,
        ref bool registered,
        ref IDisposable? portableRegistration,
        ref OverlayShortcut? saved,
        ref OverlayShortcut? taken)
    {
        if (!shortcut.IsSet)
            return;
        if (PortableOverlay.Active)
        {
            portableRegistration = RegisterPortableShortcut(shortcut, portable);
            registered = portableRegistration != null;
        }
        else
        {
            registered = RegisterHotKey(_handle, id, shortcut.Modifiers | 0x4000, shortcut.Key);
        }
        if (registered)
        {
            saved = shortcut.Copy();
            taken = null;
            return;
        }
        App.Logger.WriteWarning("MenuContainer", shortcut.Describe() + " could not be registered for the clipper, another app already uses it");
        if (shortcut.SameAs(taken))
            return;
        taken = shortcut.Copy();
        OnClipperFailed(string.Format(Strings.Ui_Keybindings_UnavailableHint, shortcut.Describe()));
    }

    private void ReleaseClipperHotkeys()
    {
        if (_clipperHotkeyRegistered && Voidstrap.Utility.Platform.IsWindows && !PortableOverlay.Active)
            UnregisterHotKey(_handle, ClipperHotkeyId);
        if (_clipperRecordHotkeyRegistered && Voidstrap.Utility.Platform.IsWindows && !PortableOverlay.Active)
            UnregisterHotKey(_handle, ClipperRecordHotkeyId);
        _portableClipperHotkey?.Dispose();
        _portableClipperHotkey = null;
        _portableClipperRecordHotkey?.Dispose();
        _portableClipperRecordHotkey = null;
        _clipperHotkeyRegistered = false;
        _clipperRecordHotkeyRegistered = false;
        _registeredClipperShortcut = null;
        _registeredClipperRecordShortcut = null;
    }

    private void OnPortableClipperShortcut()
    {
        if (!_closed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(TriggerClipperSave));
    }

    private void OnPortableClipperRecordShortcut()
    {
        if (!_closed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(TriggerClipperRecord));
    }

    private void TriggerClipperSave()
    {
        if (ClipperService.SaveShortcut.SameAs(ClipperService.RecordShortcut))
            TriggerClipper(ClipperService.TriggerAsync);
        else
            TriggerClipper(static () => ClipperService.SaveClipAsync(true));
    }

    private void TriggerClipperRecord() => TriggerClipper(static () => ClipperService.ToggleRecordingAsync(true));

    private async void TriggerClipper(Func<Task> action)
    {
        if (_closed || !ClipperService.Enabled || Interlocked.Exchange(ref _clipperTriggered, 1) != 0)
            return;
        await action();
        Interlocked.Exchange(ref _clipperTriggered, 0);
    }

    private void OnClipSaved(SavedClipInfo clip) =>
        ShowClipperNotification(
            Strings.Ui_Clipper_ClipSaved,
            $"{clip.FileName}\n{clip.FormattedDuration} • {clip.FormattedSize}",
            Strings.Ui_Clipper_Title
        );

    private void OnClipperFailed(string error) => ShowClipperNotification(Strings.Ui_Clipper_Title, error, string.Empty);

    private void ShowClipperNotification(string title, string message, string status)
    {
        const string LOG_IDENT = "MenuContainer::ShowClipperNotification";
        if (_closed || Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (_closed)
                    return;
                try
                {
                    NotificationWindow.Shared
                        .ShowNotification(
                            title,
                            message,
                            CurrentGameIcon.Source as BitmapSource,
                            4.5,
                            null,
                            status,
                            default,
                            Voidstrap.UI.NotificationKind.Server
                        );
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "The clipper notification could not be shown: " + ex.Message);
                }
            })
        );
    }

    private static async Task FinishGameClipsAsync()
    {
        await ClipperService.LeaveGameAsync();
        await VoidEditClipHandoff.PromptAsync();
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0312 && _catalogHotkeyCommands.TryGetValue(wParam.ToInt32(), out string? catalogCommand))
        {
            handled = true;
            ExecuteCatalogHotkey(catalogCommand);
            return IntPtr.Zero;
        }
        if (message == 0x0312 && wParam.ToInt32() == CrosshairHotkeyId)
        {
            handled = true;
            ToggleCrosshairFromHotkey();
            return IntPtr.Zero;
        }
        if (message == 0x0312 && wParam.ToInt32() == ClipperHotkeyId)
        {
            handled = true;
            TriggerClipperSave();
            return IntPtr.Zero;
        }
        if (message == 0x0312 && wParam.ToInt32() == ClipperRecordHotkeyId)
        {
            handled = true;
            TriggerClipperRecord();
            return IntPtr.Zero;
        }
        if (message != 0x0312 || wParam.ToInt32() != SessionDockHotkeyId)
            return IntPtr.Zero;
        handled = true;
        try
        {
            ToggleSessionDock();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::WindowMessage", ex);
            CloseSessionDock();
        }
        return IntPtr.Zero;
    }

    private void ToggleSessionDock()
    {
        if (_closed)
            return;
        // Closing always works, even when one of the dock panels holds focus instead of Roblox
        if (_sessionDock is { IsOpen: true } openDock)
        {
            openDock.CloseDock();
            return;
        }
        if (!App.Settings.Prop.SessionDockEnabled)
            return;
        if (_activityWatcher is not { InGame: true } activityWatcher)
        {
            App.Logger.WriteLine("MenuContainer::ToggleSessionDock", "The dock stays closed because no game is running yet");
            return;
        }
        if (!(RobloxWindowTracker.IsProcessForeground(_watcher.RobloxProcessId) || RobloxWindowTracker.IsRobloxWindowActive()))
        {
            App.Logger.WriteLine("MenuContainer::ToggleSessionDock", "The dock stays closed because Roblox is not the active window");
            return;
        }
        EnsureCurrentGameDock(activityWatcher).ToggleFromHotkey();
    }

    private SessionDock EnsureCurrentGameDock(ActivityWatcher activityWatcher)
    {
        SessionDock dock = EnsureSessionDock(activityWatcher);
        ActivityData data = activityWatcher.Data;
        BitmapSource? icon = _currentGameIconPlaceId == data.PlaceId ? CurrentGameIcon.Source as BitmapSource : null;
        dock.SetGame(data, data.GameName, icon);
        return dock;
    }

    private SessionDock EnsureSessionDock(ActivityWatcher activityWatcher)
    {
        if (_sessionDock == null)
        {
            _sessionDock = new SessionDock(activityWatcher, RunDockAction, _watcher.ServerMatchmaker);
            _sessionDock.Closed += SessionDock_Closed;
        }
        return _sessionDock;
    }

    private void PreloadSessionDock(ActivityData data, string name, BitmapSource? icon)
    {
        if (
            _closed
            || !App.Settings.Prop.SessionDockEnabled
            || !_sessionDockHotkeyRegistered
            || _activityWatcher is not { InGame: true } activityWatcher
        )
            return;
        try
        {
            SessionDock dock = EnsureSessionDock(activityWatcher);
            dock.SetGame(data, name, icon);
            dock.Preload();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::PreloadSessionDock", ex);
            CloseSessionDock();
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hwnd, int id);

    private void RunDockAction(string action)
    {
        switch (action)
        {
            case SessionDock.SearchKey:
                if (_activityWatcher is { } searchActivityWatcher && _sessionDock is { } searchDock)
                    searchDock.ShowTool(action, Strings.ContextMenu_GameBrowser_Search, () => new SessionSearchPanel(searchDock, searchActivityWatcher));
                break;
            case "details":
                _sessionDock?.ShowTool("server", Strings.ContextMenu_ServerInformation_Title, () => new ServerInformation(_watcher));
                break;
            case "history":
                if (_activityWatcher != null)
                    _sessionDock?.ShowTool("history", Strings.ContextMenu_GameHistory_Title, () => new ServerHistory(_activityWatcher));
                break;
            case "browser":
                if (_activityWatcher is { } activityWatcher)
                    _sessionDock?.ShowTool(
                        "browser",
                        Strings.Ui_Session_Servers,
                        () => new SessionServerBrowser(activityWatcher, _watcher.ServerMatchmaker)
                    );
                break;
            case "games":
                if (_activityWatcher is { } gameActivityWatcher)
                    _sessionDock?.ShowTool("games", Strings.Ui_Session_Games, () => new SessionGameBrowser(gameActivityWatcher, _watcher.ServerMatchmaker));
                break;
            case "chat":
                _sessionDock?.ShowTool("chat", Strings.Ui_Session_ChatWithFriends, () => new SessionChatWindow());
                break;
            case "music":
                _sessionDock?.ShowTool("music", Strings.Ui_Session_Music, () => new MusicPlayer(_activityWatcher));
                break;
            case "adjustments":
                _sessionDock?.ShowTool(
                    "notifications",
                    Strings.Ui_Nav_Settings,
                    () => new SessionNotificationSettings()
                );
                break;
            case "keybindings":
                _sessionDock?.ShowTool("keybindings", Strings.Ui_Keybindings_Title, () => new SessionKeybindingsWindow());
                break;
            case "clips":
                if (App.Settings.Prop.ClipperEnabled)
                    _sessionDock?.ShowTool("clips", Strings.Ui_Clipper_Title, () => new SessionClipperPanel());
                break;
            case "layout":
                _sessionDock?.ShowTool(
                    "layout",
                    Strings.Ui_OverlayStudio_Title,
                    () => new SessionOverlayLayoutEditor(CurrentGameIcon.Source, SendTestNotification)
                );
                break;
            case SessionDock.HubKey:
                _sessionDock?.ShowTool(SessionDock.HubKey, Strings.Ui_Nav_News, () => new SessionHubPanel(_activityWatcher));
                break;
            case "reviews":
                _sessionDock?.ShowTool("reviews", Strings.Ui_Session_CommunityRating, () => new SessionReviewPanel(_activityWatcher));
                break;
            case "web":
#if !CROSSPLAT
                _sessionDock?.ShowTool("web", Strings.Ui_Session_Browser, () => new SessionWebBrowser());
#endif
                break;
            case "invite":
                InviteDeeplinkMenuItem_Click(this, new RoutedEventArgs());
                break;
        }
    }

    private void PrewarmJoinNotification()
    {
        if (
            _closed
            || _activityWatcher == null
            || !App.Settings.Prop.NotificationWindowShow
            || !App.Settings.Prop.VoidNotify
            || !App.Settings.Prop.NotifyGameJoins
        )
            return;

        try
        {
            NotificationWindow.Shared.Prewarm();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::PrewarmJoinNotification", "The join notification could not be prepared: " + ex.Message);
        }
    }

    private void UpdateCurrentGameInfo(string gameName, BitmapSource? gameIcon)
    {
        if (string.IsNullOrEmpty(gameName))
        {
            CurrentGameMenuItem.Visibility = Visibility.Collapsed;
            CurrentGameIcon.Source = null;
            CurrentGameNameTextBlock.Text = "";
            RequestTrayRefresh();
            return;
        }
        CurrentGameMenuItem.Visibility = Visibility.Visible;
        CurrentGameIcon.Source = gameIcon;
        CurrentGameNameTextBlock.Text = TrimWithThreeDots(gameName);
        RequestTrayRefresh();
    }

    private void RequestTrayRefresh()
    {
#if CROSSPLAT
        if (!_closed && Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.UI.Tray.LinuxTray.RequestMenuRefresh();
#endif
    }

    private static bool OverlayHelpAvailable()
    {
        if (!PlatformFeatureVisibility.IsSupported(Voidstrap.Platform.FeatureId.Overlay))
            return false;
        var prop = App.Settings.Prop;
        return OverlayWindow.SurfaceRequired || prop.Crosshair || Voidstrap.Integrations.Overlays.OverlaySettings.AnyEnabled;
    }

    private void SyncFrameGenItems()
    {
        bool enabled = Voidstrap.Integrations.FrameGeneration.FrameGenSettings.Enabled;
        _frameGenUsed |= enabled && PlatformFeatureVisibility.IsSupported(Voidstrap.Platform.FeatureId.FrameGeneration);
        FrameGenParentMenuItem.Visibility = _frameGenUsed ? Visibility.Visible : Visibility.Collapsed;
        FrameGenMenuItem.IsChecked = enabled;
        FrameGenUnlimitedMenuItem.IsChecked = Voidstrap.Integrations.FrameGeneration.FrameGenSettings.Unlimited;
        FrameGenOverlayMenuItem.IsChecked = App.Settings.Prop.FrameGenOverlayShow;
        bool warp = Voidstrap.Integrations.FrameWarp.FrameWarpSettings.Enabled;
        _frameWarpUsed |= warp;
        FrameWarpParentMenuItem.Visibility = _frameWarpUsed ? Visibility.Visible : Visibility.Collapsed;
        FrameWarpMenuItem.IsChecked = warp;
        FrameWarpOverlayMenuItem.IsChecked = App.Settings.Prop.FrameWarpOverlayShow;
    }

    private void SyncMenuState()
    {
        if (_closed)
            return;
        bool inGame = _activityWatcher?.InGame == true;
        bool transitioning = _activityWatcher?.IsTeleporting == true;
        DiscordRichPresence? richPresence = _watcher.RichPresence;
        RichPresenceMenuItem.Visibility = richPresence != null ? Visibility.Visible : Visibility.Collapsed;
        if (richPresence != null)
            RichPresenceMenuItem.IsChecked = richPresence.IsUserVisible;
        GameHistoryMenuItem.Visibility =
            _activityWatcher != null && !App.Settings.Prop.UseDisableAppPatch ? Visibility.Visible : Visibility.Collapsed;
        MusicMenuItem.Visibility = _activityWatcher != null ? Visibility.Visible : Visibility.Collapsed;
        SyncFrameGenItems();
        SyncSpotifyItems();
        CantSeeOverlaysMenuItem.Visibility = OverlayHelpAvailable() ? Visibility.Visible : Visibility.Collapsed;
        LogTracerMenuItem.Visibility = !string.IsNullOrEmpty(_activityWatcher?.LogLocation) ? Visibility.Visible : Visibility.Collapsed;
        OutputConsoleMenuItem.Visibility = inGame && ActivityWatcher.PlayerLoggingEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (inGame)
        {
            ColorsTrackerLog.Visibility = Voidstrap.Utility.Platform.IsWindows ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (!transitioning)
        {
            InviteDeeplinkMenuItem.Visibility = Visibility.Collapsed;
            ServerDetailsMenuItem.Visibility = Visibility.Collapsed;
            GamePassDetailsMenuItem.Visibility = Visibility.Collapsed;
            JoinClosestServerMenuItem.Visibility = Visibility.Collapsed;
            ColorsTrackerLog.Visibility = Visibility.Collapsed;
            CurrentGameMenuItem.Visibility = Visibility.Collapsed;
        }
        if (base.ContextMenu != null)
            UpdateSeparators(base.ContextMenu.Items);
    }

    private void SyncSpotifyItems()
    {
        bool active = SpotifyEngine.Shared.State != SpotifyEngineState.Stopped;
        SpotifyParentMenuItem.Visibility =
            SpotifyEngine.IsSupported && (active || App.Settings.Prop.SpotifySignedIn) ? Visibility.Visible : Visibility.Collapsed;
        SpotifyEngineMenuItem.IsChecked = active;
    }

    private void OnSpotifyEngineStateChanged(object? sender, EventArgs e)
    {
        if (_closed)
            return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(() => OnSpotifyEngineStateChanged(sender, e)));
            return;
        }
        if (base.ContextMenu?.IsOpen == true)
            SyncMenuState();
        RequestTrayRefresh();
    }

    private static void UpdateSeparators(ItemCollection items)
    {
        Separator? pending = null;
        bool anyVisible = false;
        foreach (object? entry in items)
        {
            if (entry is Separator separator)
            {
                separator.Visibility = Visibility.Collapsed;
                if (anyVisible && pending == null)
                    pending = separator;
                continue;
            }
            if (entry is UIElement element && element.Visibility == Visibility.Visible)
            {
                if (pending != null)
                {
                    pending.Visibility = Visibility.Visible;
                    pending = null;
                }
                anyVisible = true;
            }
        }
    }

    private CancellationToken StartSession()
    {
        lock (_sessionSync)
        {
            _sessionCts?.Cancel();
            _sessionCts?.Dispose();
            _sessionCts = new CancellationTokenSource();
            return _sessionCts.Token;
        }
    }

    private void CancelSession()
    {
        lock (_sessionSync)
        {
            _sessionCts?.Cancel();
            _sessionCts?.Dispose();
            _sessionCts = null;
        }
    }

    private bool IsCurrentSession(ActivityData data, CancellationToken token)
    {
        return !_closed
            && !token.IsCancellationRequested
            && _activityWatcher?.InGame == true
            && ReferenceEquals(_activityWatcher.Data, data);
    }

    private static async Task<(string Name, BitmapSource? Icon)> LoadGamePresentationAsync(ActivityData data, CancellationToken token)
    {
        string universeName = data.UniverseDetails?.Data.Name ?? "Roblox Experience";
        string? iconUrl = data.UniverseDetails?.Thumbnail.ImageUrl;
        if (data.UniverseDetails == null)
        {
            try
            {
                await UniverseDetails.FetchForEntriesAsync([data], token);
                iconUrl = data.UniverseDetails?.Thumbnail.ImageUrl;
                universeName = data.UniverseDetails?.Data.Name ?? universeName;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
        }
        token.ThrowIfCancellationRequested();
        BitmapSource? gameIcon = null;
        try
        {
            gameIcon = await Voidstrap.Utility.AppImage.LoadAsync(iconUrl ?? string.Empty, 128, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::LoadGamePresentationAsync", ex);
        }
        return (universeName, gameIcon);
    }

    private async Task UpdateCurrentGameIconAsync(
        ActivityData data,
        Task<(string Name, BitmapSource? Icon)> presentationTask,
        CancellationToken token
    )
    {
        try
        {
            (string name, BitmapSource? icon) = await presentationTask;
            if (!IsCurrentSession(data, token))
                return;
            await Dispatcher.InvokeAsync(
                delegate
                {
                    if (!IsCurrentSession(data, token))
                        return;
                    _currentGameIconPlaceId = data.PlaceId;
                    UpdateCurrentGameInfo(name, icon);
                    _sessionDock?.SetGame(data, name, icon);
                    PreloadSessionDock(data, name, icon);
                },
                DispatcherPriority.Background,
                token
            );
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
    }

    public void ShowServerInformationWindow()
    {
        ShowChildWindow(ref _serverInformationWindow, () => new ServerInformation(_watcher));
    }

    private void ShowChildWindow<T>(ref T? window, Func<T> factory, bool modal = true)
        where T : Window
    {
        if (_closed)
            return;
        try
        {
            if (window == null)
            {
                window = factory();
                window.Closed += ChildWindow_Closed;
            }
            if (window.IsVisible)
                window.Activate();
            else if (modal)
                window.ShowOwnedDialog();
            else
                window.Show();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::ShowChildWindow", ex);
            if (window != null)
                window.Closed -= ChildWindow_Closed;
            window = null;
        }
    }

    private void ShowMusicPlayerWindow()
    {
        if (_closed)
            return;
        if (_musicPlayerWindow == null)
        {
            _musicPlayerWindow = Application.Current?.Windows.OfType<MusicPlayer>().FirstOrDefault(window => window.IsVisible);
            if (_musicPlayerWindow != null)
                _musicPlayerWindow.Closed += ChildWindow_Closed;
        }
        if (_musicPlayerWindow is { IsVisible: true, WindowState: System.Windows.WindowState.Minimized })
            _musicPlayerWindow.WindowState = System.Windows.WindowState.Normal;
        ShowChildWindow(ref _musicPlayerWindow, () => new MusicPlayer(), modal: false);
    }

    private async Task<ServerInfo?> FetchClosestServerAsync(long placeId, CancellationToken token)
    {
        if (ActivityWatcher.ServerListRateLimited)
        {
            _closestServerBackoffUntilUtc = DateTime.UtcNow + TimeSpan.FromMinutes(1);
            return null;
        }
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        using HttpResponseMessage response = await App.HttpClient.GetAsync(
            $"https://games.roblox.com/v1/games/{placeId}/servers/Public?limit=100",
            HttpCompletionOption.ResponseHeadersRead,
            timeoutCts.Token
        );
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            _closestServerBackoffUntilUtc = DateTime.UtcNow + TimeSpan.FromMinutes(2);
            ActivityWatcher.NoteServerListRateLimited(TimeSpan.FromMinutes(2));
            return null;
        }
        response.EnsureSuccessStatusCode();
        ServerListResponse? servers = JsonSerializer.Deserialize<ServerListResponse>(
            await Voidstrap.Utility.Http.ReadStringBoundedAsync(response.Content, 4 * 1024 * 1024, timeoutCts.Token),
            JsonOptions.Tolerant
        );
        return servers?.Data?.OrderBy(server => server.Ping).FirstOrDefault();
    }

    private async void MemoryTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            await UpdateRobloxMemoryAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::MemoryTimer_Tick", ex);
        }
    }

    private async Task UpdateRobloxMemoryAsync()
    {
        if (
            _closed
            || DateTime.UtcNow - _lastMemoryRefreshUtc < TimeSpan.FromSeconds(10)
            || Interlocked.Exchange(ref _memoryUpdateActive, 1) != 0
        )
            return;
        try
        {
            _lastMemoryRefreshUtc = DateTime.UtcNow;
#if CROSSPLAT
            _trayInfoRefreshedUtc = DateTime.UtcNow;
#endif
            long? robloxMemory = Voidstrap.Utility.Platform.UsesLinuxHost
                ? await Voidstrap.Platform.Linux.LinuxSoberMemory.ReadAsync(new Voidstrap.Core.SystemProcessService(), _lifetime)
                : await Task.Run(ReadRobloxMemory, _lifetime);
            if (!_closed && (Voidstrap.Utility.Platform.UsesLinuxHost || _activityWatcher?.InGame == true))
            {
                string text = "Roblox: " + (robloxMemory.HasValue ? FormatBytes(robloxMemory.Value) : "N/A");
                if (MemoryTextBlock.Text != text)
                    MemoryTextBlock.Text = text;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::UpdateRobloxMemoryAsync", "Roblox memory could not be read: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _memoryUpdateActive, 0);
        }
    }

    private static long ReadRobloxMemory()
    {
        long total = 0;
        foreach (Process process in Process.GetProcessesByName(Voidstrap.Utility.Platform.RobloxPlayerProcessName))
        {
            using (process)
            {
                try
                {
                    total += process.WorkingSet64;
                }
                catch { }
            }
        }
        return total;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024d * 1024 * 1024):0.##} GB";
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024d * 1024):0.##} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024d:0.##} KB";
        return $"{Math.Max(0, bytes)} B";
    }

    private async void JoinClosestServerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ActivityData? data = _activityWatcher?.Data;
        if (data == null || data.PlaceId == 0)
        {
            Frontend.ShowMessageBox("No active game detected.");
            return;
        }
        if (Interlocked.Exchange(ref _joinClosestActive, 1) != 0)
            return;
        JoinClosestServerMenuItem.IsEnabled = false;
        try
        {
            ServerInfo? server = await FetchClosestServerAsync(data.PlaceId, _lifetime);
            if (server != null)
            {
                _lastClosestServer = server;
                _lastClosestPlaceId = data.PlaceId;
            }
            if (_lastClosestServer == null || _lastClosestPlaceId != data.PlaceId)
                Frontend.ShowMessageBox(
                    DateTime.UtcNow < _closestServerBackoffUntilUtc
                        ? "Rate limited and no cached server available."
                        : "No servers available."
                );
            else
                JoinServer(_lastClosestServer.Id, data.PlaceId);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::JoinClosestServer", ex);
            Frontend.ShowMessageBox("Failed to join server:\n" + ex.Message);
        }
        finally
        {
            JoinClosestServerMenuItem.IsEnabled = true;
            Interlocked.Exchange(ref _joinClosestActive, 0);
        }
    }

    private void JoinServer(string serverId, long placeId)
    {
        try
        {
            string processPath = Paths.LaunchExecutable;
            var startInfo = new ProcessStartInfo
            {
                FileName = processPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(processPath) ?? string.Empty,
            };
            startInfo.ArgumentList.Add("-player");
            startInfo.ArgumentList.Add($"roblox://experiences/start?placeId={placeId}&gameInstanceId={Uri.EscapeDataString(serverId)}");
            using Process? successor = Process.Start(startInfo);
            if (successor == null)
                throw new InvalidOperationException("Voidstrap did not start.");
            _watcher.KillRobloxProcess();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Frontend.ShowMessageBox("Failed to join server:\n" + ex.Message);
        }
    }

    public void ActivityWatcher_OnLogOpen(object? sender, EventArgs e)
    {
        if (_closed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        try
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(
                    delegate
                    {
                        if (!_closed)
                        {
                            LogTracerMenuItem.Visibility = Visibility.Visible;
                            RequestTrayRefresh();
                        }
                    }
                )
            );
        }
        catch (InvalidOperationException) { }
    }

    private static readonly TimeSpan NotificationEnrichTimeout = TimeSpan.FromSeconds(8);

    private static async Task<(bool Ready, T? Value)> TryWaitAsync<T>(Task<T> task, TimeSpan timeout, CancellationToken token)
    {
        using CancellationTokenSource delay = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task finished = await Task.WhenAny(task, Task.Delay(timeout, delay.Token));
        delay.Cancel();
        if (finished != task)
        {
            token.ThrowIfCancellationRequested();
            return (false, default);
        }
        return (true, await task);
    }

    private static readonly TimeSpan JoinLocationTimeout = TimeSpan.FromSeconds(30);

    private static string CompactServerLocation(string location)
    {
        string[] parts = location.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 3 ? parts[0] + ", " + parts[^1] : location;
    }

    private async Task RunJoinNotificationAsync(ActivityData data, Task<(string Name, BitmapSource? Icon)> presentationTask, CancellationToken token)
    {
        try
        {
            await ShowJoinNotification(data, presentationTask, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::RunJoinNotificationAsync", ex);
        }
    }

    private async Task ShowJoinNotification(
        ActivityData data,
        Task<(string Name, BitmapSource? Icon)> presentationTask,
        CancellationToken token
    )
    {
        if (
            !App.Settings.Prop.VoidNotify
            || !App.Settings.Prop.NotifyGameJoins
            || !App.Settings.Prop.NotificationWindowShow
            || _activityWatcher == null
        )
        {
            return;
        }
        Task<string?> locationTask = data.QueryServerLocationWithRetry(token);
        Task<string> uptimeTask = LoadJoinUptimeAsync(data, token);
        Task delayTask = Task.Delay(2500, token);
        string universeName;
        BitmapSource? notificationIcon;
        try
        {
            var (presentationReady, presentation) = await TryWaitAsync(presentationTask, NotificationEnrichTimeout, token);
            (universeName, notificationIcon) = presentationReady ? presentation : (data.GameName ?? "Roblox", null);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::ShowJoinNotification", ex);
            universeName = data.GameName ?? "Roblox";
            notificationIcon = null;
        }
        try
        {
            await delayTask;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (
            !App.Settings.Prop.VoidNotify
            || !App.Settings.Prop.NotifyGameJoins
            || !App.Settings.Prop.NotificationWindowShow
            || !IsCurrentSession(data, token)
        )
            return;
        Task<(int Current, int Max, int GameTotal, bool ServerFound)> statsTask = _activityWatcher.GetServerPlayerStatsAsync();
        string serverLocation = "Server location unavailable";
        try
        {
            (_, string? location) = await TryWaitAsync(locationTask, JoinLocationTimeout, token);
            if (!string.IsNullOrWhiteSpace(location))
                serverLocation = location;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch { }
        (int, int, int, bool) tuple = (0, 0, 0, false);
        try
        {
            var (statsReady, stats) = await TryWaitAsync(statsTask, NotificationEnrichTimeout, token);
            if (statsReady)
                tuple = stats;
            else
                App.Logger.WriteWarning(
                    "MenuContainer::ShowJoinNotification",
                    "The player count was not ready in time, showing the join notification without it"
                );
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::ShowJoinNotification", ex);
        }
        if (
            !App.Settings.Prop.VoidNotify
            || !App.Settings.Prop.NotifyGameJoins
            || !App.Settings.Prop.NotificationWindowShow
            || !IsCurrentSession(data, token)
        )
            return;
        string text2 =
            tuple.Item1 > 0 && tuple.Item2 > 0 ? $" • {tuple.Item1}/{tuple.Item2} players"
            : tuple.Item1 == 1 ? " • 1 player"
            : tuple.Item1 > 1 ? $" • {tuple.Item1} players"
            : string.Empty;
        BitmapSource? flagImage = null;
        try
        {
            (_, flagImage) = await TryWaitAsync(
                Voidstrap.Utility.CountryFlag.GetImageAsync(data.ServerCountryCode, token),
                NotificationEnrichTimeout,
                token
            );
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::ShowJoinNotification", "Flag lookup failed: " + ex.Message);
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost && text2.Length > 0)
            serverLocation = CompactServerLocation(serverLocation);
        string uptime = string.Empty;
        try
        {
            uptime = await uptimeTask;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::ShowJoinNotification", ex);
        }
        // Uptime is left out when Roblox does not reveal it, the player count then gets the line to itself
        string lastLine =
            uptime.Length > 0 ? "Uptime: " + uptime + text2
            : text2.StartsWith(" • ", StringComparison.Ordinal) ? text2[3..]
            : text2.Trim();
        string details =
            "Location: "
            + (flagImage != null ? NotificationWindow.FlagPlaceholder.ToString() : string.Empty)
            + serverLocation
            + (lastLine.Length > 0 ? "\n" + lastLine : string.Empty);
        string status = data.ServerType.ToConnectedString();
        try
        {
            await Dispatcher.InvokeAsync(
                delegate
                {
                    if (
                        !App.Settings.Prop.VoidNotify
                        || !App.Settings.Prop.NotifyGameJoins
                        || !App.Settings.Prop.NotificationWindowShow
                        || !IsCurrentSession(data, token)
                    )
                        return;
                    if (!App.Settings.Prop.ServerDetailsInOverlay)
                    {
                        // Chosen in the notification settings: a Windows notification instead of the in game one
                        Frontend.ShowBalloonTip(
                            universeName,
                            status + "\n" + details.Replace(NotificationWindow.FlagPlaceholder.ToString(), string.Empty),
                            System.Windows.Forms.ToolTipIcon.None,
                            8
                        );
                        return;
                    }
                    try
                    {
                        NotificationWindow notificationWindow = NotificationWindow.Shared;
                        App.Logger.WriteLine(
                            "MenuContainer::ShowJoinNotification",
                            "Join notification icon: "
                                + (
                                    notificationIcon != null
                                        ? notificationIcon.PixelWidth
                                            + "x"
                                            + notificationIcon.PixelHeight
                                            + " frozen "
                                            + notificationIcon.IsFrozen
                                        : "none, thumbnail url was "
                                            + (
                                                string.IsNullOrEmpty(data.UniverseDetails?.Thumbnail?.ImageUrl)
                                                    ? "empty"
                                                    : data.UniverseDetails.Thumbnail.ImageUrl
                                            )
                                )
                        );
                        notificationWindow.ShowNotification(
                            universeName,
                            details,
                            notificationIcon,
                            8.0,
                            flagImage,
                            status,
                            token,
                            Voidstrap.UI.NotificationKind.Server
                        );
                        QueueSessionDockTip(notificationWindow);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteException("MenuContainer::ShowJoinNotification", ex);
                    }
                },
                DispatcherPriority.Background,
                token
            );
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
    }

    // Reminds about the dock shortcut after the join notification, the very first time or every game if chosen
    private void QueueSessionDockTip(NotificationWindow notificationWindow)
    {
        try
        {
            if (!App.Settings.Prop.SessionDockEnabled || !_sessionDockHotkeyRegistered)
                return;
            if (App.State.Prop.SessionDockTipShown && !App.Settings.Prop.NotifyShortcutEveryGame)
                return;
            string shortcut = ShortcutText;
            if (shortcut.Length == 0)
                return;
            if (!App.State.Prop.SessionDockTipShown)
            {
                App.State.Prop.SessionDockTipShown = true;
                App.State.SaveDeferred();
            }
            notificationWindow.ShowNotification(
                "Voidstrap overlay is ready",
                "Press " + shortcut + " to open it.",
                null,
                7.0,
                null,
                string.Empty,
                default,
                Voidstrap.UI.NotificationKind.Server
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::SessionDockTip", "The session dock tip could not be shown: " + ex.Message);
        }
    }

    private static bool OverlayNotificationsOn => App.Settings.Prop.VoidNotify && App.Settings.Prop.NotificationWindowShow;

    // From the notification settings: shows a notification with the saved look right now
    public void SendTestNotification()
    {
        if (_closed)
            return;
        try
        {
            NotificationWindow
                .Shared.ReplaceNotification(
                    "Test notification",
                    "This is how Voidstrap notifications look.",
                    CurrentGameIcon.Source as BitmapSource,
                    Voidstrap.UI.NotificationKind.Server
                );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::TestNotification", "The test notification could not be shown: " + ex.Message);
        }
    }

    private void StartSessionNotifier()
    {
        if (_sessionNotifier != null || _activityWatcher == null)
            return;
        ActivityWatcher watcher = _activityWatcher;
        _sessionNotifier = new SessionNotifier(
            () => watcher.InGame ? watcher.Data : null,
            note =>
            {
                try
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = ShowSessionNoteAsync(note)));
                }
                catch (InvalidOperationException) { }
            }
        );
        _sessionNotifier.Start();
    }

    private void StartScreenshotWatcher()
    {
        if (_screenshotWatcher != null || !Voidstrap.Utility.Platform.IsWindows)
            return;
        _screenshotWatcher = new RobloxScreenshotWatcher(Dispatcher, OnRobloxScreenshot);
        _screenshotWatcher.Start();
    }

    private void StopScreenshotWatcher()
    {
        _screenshotWatcher?.Dispose();
        _screenshotWatcher = null;
        NotificationWindow? notification = _screenshotNotification;
        _screenshotNotification = null;
        if (notification == null || notification.Dispatcher.HasShutdownStarted)
            return;
        if (notification.Dispatcher.CheckAccess())
        {
            if (notification.IsUsable)
                notification.Close();
            return;
        }
        notification.Dispatcher.BeginInvoke(() =>
        {
            if (notification.IsUsable)
                notification.Close();
        });
    }

    private void OnRobloxScreenshot(string? path)
    {
        const string LOG_IDENT = "MenuContainer::OnRobloxScreenshot";
        if (_closed || !OverlayNotificationsOn || !App.Settings.Prop.ScreenshotNotifications)
            return;
        try
        {
            if (_screenshotNotification == null || !_screenshotNotification.IsUsable)
                _screenshotNotification = new NotificationWindow { PinTopRight = true };
            _screenshotNotification.ShowNotification(
                Strings.Ui_SessionNotify_ScreenshotTaken,
                Strings.Ui_SessionNotify_ScreenshotTakenText,
                CurrentGameIcon.Source as BitmapSource,
                4.0,
                null,
                string.Empty,
                default,
                Voidstrap.UI.NotificationKind.Server
            );
            App.Logger.WriteLine(LOG_IDENT, path == null ? "Clipboard screenshot" : "Screenshot saved");
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The screenshot notification could not be shown: " + ex.Message);
        }
    }

    private void StopSessionNotifier()
    {
        _sessionNotifier?.Dispose();
        _sessionNotifier = null;
    }

    private async Task ShowSessionNoteAsync(SessionNote note)
    {
        if (_closed || !OverlayNotificationsOn || _activityWatcher?.InGame != true)
            return;
        BitmapSource? image = await NotificationWindow.LoadPictureAsync(note.ImageUrl);
        if (_closed || !OverlayNotificationsOn)
            return;
        NotificationWindow.Shared.ShowNotification(note.Title, note.Text, image, 6.0, null, string.Empty, default, note.Kind);
    }

    // Right after joining, Roblox often does not answer the start time lookup yet and the start time from the
    // game log arrives a few seconds later, so both are retried briefly before giving up
    private static async Task<string> LoadJoinUptimeAsync(ActivityData data, CancellationToken token)
    {
        const int attempts = 4;
        try
        {
            using CancellationTokenSource lookupCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            lookupCts.CancelAfter(NotificationEnrichTimeout);
            bool canAsk = true;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                if (data.ServerStartedUtc is DateTimeOffset fromLog)
                    return FormatJoinUptime(fromLog);
                if (canAsk)
                {
                    ServerStartLookup lookup = await VoidstrapMatchmaker.GetServerStartAsync(data.PlaceId, data.JobId, lookupCts.Token);
                    if (lookup.Status == ServerStartStatus.Found)
                    {
                        data.ServerStartedUtc ??= lookup.StartedUtc;
                        return FormatJoinUptime(lookup.StartedUtc);
                    }
                    canAsk = lookup.Status is not (ServerStartStatus.NotSignedIn or ServerStartStatus.Refused);
                }
                if (attempt < attempts - 1)
                    await Task.Delay(TimeSpan.FromMilliseconds(1200), lookupCts.Token);
            }
            return data.ServerStartedUtc is DateTimeOffset late ? FormatJoinUptime(late) : string.Empty;
        }
        catch (OperationCanceledException)
        {
            return data.ServerStartedUtc is DateTimeOffset late ? FormatJoinUptime(late) : string.Empty;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::JoinUptime", "Server uptime could not be loaded: " + ex.Message);
            return string.Empty;
        }
    }

    private static string FormatJoinUptime(DateTimeOffset started) =>
        Voidstrap.UI.ViewModels.ContextMenu.ServerInformationViewModel.FormatUptime(DateTimeOffset.UtcNow - started);

    private Task UpdateSessionMenuAsync(ActivityData data, CancellationToken token)
    {
        try
        {
            if (!IsCurrentSession(data, token))
                return Task.CompletedTask;
            InviteDeeplinkMenuItem.Visibility = data.ServerType == ServerType.Public ? Visibility.Visible : Visibility.Collapsed;
            ServerDetailsMenuItem.Visibility = Visibility.Visible;
            GamePassDetailsMenuItem.Visibility = Visibility.Visible;
            JoinClosestServerMenuItem.Visibility = data.ServerType == ServerType.Public ? Visibility.Visible : Visibility.Collapsed;
            JoinClosestServerTextBlock.Text = "Join Closest Server";
            if (!IsCurrentSession(data, token))
                return Task.CompletedTask;
            bool trace = ActivityWatcher.PlayerLoggingEnabled;
            OutputConsoleMenuItem.Visibility = trace ? Visibility.Visible : Visibility.Collapsed;
            ColorsTrackerLog.Visibility = Voidstrap.Utility.Platform.IsWindows ? Visibility.Visible : Visibility.Collapsed;
            RequestTrayRefresh();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::UpdateSessionMenu", ex);
        }
        return Task.CompletedTask;
    }

    private void ResetSessionMenu()
    {
        if (_activityWatcher?.InGame == true)
            return;
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            _memoryTimer.Stop();
        _playTimer.Stop();
        InviteDeeplinkMenuItem.Visibility = Visibility.Collapsed;
        ServerDetailsMenuItem.Visibility = Visibility.Collapsed;
        GamePassDetailsMenuItem.Visibility = Visibility.Collapsed;
        JoinClosestServerMenuItem.Visibility = Visibility.Collapsed;
        OutputConsoleMenuItem.Visibility = Visibility.Collapsed;
        ColorsTrackerLog.Visibility = Visibility.Collapsed;
        _outputConsole?.Close();
        _serverInformationWindow?.Close();
        UpdateCurrentGameInfo(string.Empty, null);
        UpdatePlayTime(TimeSpan.Zero);
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            MemoryTextBlock.Text = "Roblox: 0 MB";
        RequestTrayRefresh();
    }

    public void ActivityWatcher_OnGameJoin(object? sender, EventArgs e)
    {
        if (_closed || _activityWatcher?.InGame != true)
            return;
        ActivityData data = _activityWatcher.Data;
        if (_lastClosestPlaceId != data.PlaceId)
        {
            _lastClosestServer = null;
            _lastClosestPlaceId = data.PlaceId;
            _closestServerBackoffUntilUtc = DateTime.MinValue;
        }
        CancellationToken token = StartSession();
        Task<(string Name, BitmapSource? Icon)> presentationTask = LoadGamePresentationAsync(data, token);
        try
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(
                    delegate
                    {
                        _ = UpdateSessionMenuAsync(data, token);
                    }
                )
            );
        }
        catch (InvalidOperationException) { }
        _ = UpdateCurrentGameIconAsync(data, presentationTask, token);
        _ = RunJoinNotificationAsync(data, presentationTask, token);
        StartSessionNotifier();
        StartScreenshotWatcher();
        ClipperService.EnterGame(data);
    }

    public void ActivityWatcher_OnGameLeave(object? sender, EventArgs e)
    {
        bool transitioning = _activityWatcher?.IsTeleporting == true;
        _sessionDock?.HideDock();
        CancelSession();
        if (transitioning || _closed)
            return;
        _ = FinishGameClipsAsync();
        StopSessionNotifier();
        StopScreenshotWatcher();
        _sessionDock?.EndSession();
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ResetSessionMenu));
        }
        catch (InvalidOperationException) { }
    }

    private void PlayTimer_Tick(object? sender, EventArgs e)
    {
        if (_activityWatcher?.InGame != true || _activityWatcher.Data.TimeJoined == default)
            return;
        UpdatePlayTime(DateTime.Now - _activityWatcher.Data.TimeJoined);
    }

    private void UpdatePlayTime(TimeSpan value)
    {
        PlayTimeTextBlock.Text = $"PlayTime: {(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    private void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            HWND hWnd = (HWND)new WindowInteropHelper(this).Handle;
            int windowLong = Windows.Win32.PInvoke.GetWindowLong(hWnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            windowLong |= 0x80;
            _ = Windows.Win32.PInvoke.SetWindowLong(hWnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, windowLong);
        }
        LoadFlags();
    }

#if CROSSPLAT
    private Func<Task<List<Voidstrap.UI.Tray.LinuxTrayMenuItem>>>? _trayMenuProvider;

    private DateTime _trayInfoRefreshedUtc = DateTime.MinValue;

    private DateTime _trayFlagsRefreshedUtc = DateTime.MinValue;

    internal void AttachTrayMenuProvider()
    {
        if (_closed)
            return;
        try
        {
            bool first = _trayMenuProvider == null;
            _trayMenuProvider ??= BuildTrayMenuAsync;
            Voidstrap.UI.Tray.LinuxTray.SetMenuProvider(_trayMenuProvider);
            if (first)
                App.Logger.WriteLine("MenuContainer::AttachTrayMenuProvider", "Tray menu is now served over D-Bus");
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::AttachTrayMenuProvider", "The tray menu could not be published: " + ex.Message);
        }
    }

    private void DetachTrayMenuProvider()
    {
        Func<Task<List<Voidstrap.UI.Tray.LinuxTrayMenuItem>>>? provider = _trayMenuProvider;
        if (provider == null)
            return;
        try
        {
            Voidstrap.UI.Tray.LinuxTray.ClearMenuProvider(provider);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("MenuContainer::DetachTrayMenuProvider", "The tray menu could not be released: " + ex.Message);
        }
    }

    private Task<List<Voidstrap.UI.Tray.LinuxTrayMenuItem>> BuildTrayMenuAsync()
    {
        if (_closed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return Task.FromResult(new List<Voidstrap.UI.Tray.LinuxTrayMenuItem>());
        return Dispatcher.InvokeAsync(BuildTrayMenuOnDispatcherAsync, DispatcherPriority.Normal).Task.Unwrap();
    }

    private async Task<List<Voidstrap.UI.Tray.LinuxTrayMenuItem>> BuildTrayMenuOnDispatcherAsync()
    {
        List<Voidstrap.UI.Tray.LinuxTrayMenuItem> items = [];
        if (_closed || base.ContextMenu is null)
            return items;

        await RefreshTrayInfoAsync();
        if (_closed)
            return items;
        SyncMenuState();
        AppendTrayItems(base.ContextMenu.Items, items);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            for (int index = 0; index < items.Count; index++)
            {
                List<Voidstrap.UI.Tray.LinuxTrayMenuItem> children = items[index].Children;
                for (int childIndex = 0; childIndex < children.Count; childIndex++)
                {
                    Voidstrap.UI.Tray.LinuxTrayMenuItem child = children[childIndex];
                    if (child.Label != PlayTimeTextBlock.Text)
                        continue;
                    children.RemoveAt(childIndex);
                    items.Insert(index + 1, child);
                    return items;
                }
            }
        }
        return items;
    }

    private async Task RefreshTrayInfoAsync()
    {
        if (DateTime.UtcNow - _trayFlagsRefreshedUtc > TimeSpan.FromSeconds(5))
        {
            _trayFlagsRefreshedUtc = DateTime.UtcNow;
            LoadFlags();
        }
        if (_activityWatcher?.InGame != true)
        {
            UpdatePlayTime(TimeSpan.Zero);
            if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                MemoryTextBlock.Text = "Roblox: 0 MB";
                return;
            }
        }
        else
        {
            PlayTimer_Tick(null, EventArgs.Empty);
        }
        if (DateTime.UtcNow - _trayInfoRefreshedUtc < TimeSpan.FromSeconds(2))
            return;
        await UpdateRobloxMemoryAsync();
    }

    private void AppendTrayItems(ItemCollection source, List<Voidstrap.UI.Tray.LinuxTrayMenuItem> target)
    {
        foreach (object? entry in source)
        {
            if (entry is Separator separator)
            {
                if (separator.Visibility == Visibility.Visible)
                    target.Add(new Voidstrap.UI.Tray.LinuxTrayMenuItem { IsSeparator = true });
                continue;
            }

            if (entry is not MenuItem menuItem)
            {
                if (entry is DependencyObject content)
                    AppendInfoLines(content, target);
                continue;
            }

            if (menuItem.Visibility != Visibility.Visible)
            {
                continue;
            }

            Voidstrap.UI.Tray.LinuxTrayMenuItem item = new()
            {
                Label = GetTrayLabel(menuItem),
                Enabled = menuItem.IsEnabled,
                IsCheckable = menuItem.IsCheckable,
                IsChecked = menuItem.IsChecked,
            };

            if (menuItem.Items.Count > 0)
            {
                AppendTrayItems(menuItem.Items, item.Children);
                if (item.Children.Count == 0)
                    continue;
            }
            else
            {
                MenuItem target2 = menuItem;
                item.Activated = () => RaiseTrayClick(target2);
            }

            target.Add(item);
        }
    }

    private static void AppendInfoLines(DependencyObject node, List<Voidstrap.UI.Tray.LinuxTrayMenuItem> target)
    {
        if (node is UIElement element && element.Visibility != Visibility.Visible)
            return;

        if (node is TextBlock textBlock)
        {
            string text = textBlock.Text?.Trim() ?? string.Empty;
            if (text.Length > 0)
                target.Add(new Voidstrap.UI.Tray.LinuxTrayMenuItem { Label = text, Enabled = false });
            return;
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dependencyObject)
                AppendInfoLines(dependencyObject, target);
        }
    }
#endif

    private void RaiseTrayClick(MenuItem menuItem)
    {
        Dispatcher.BeginInvoke(
            new Action(
                delegate
                {
                    if (_closed || !menuItem.IsEnabled || menuItem.Visibility != Visibility.Visible)
                        return;
                    try
                    {
                        if (menuItem.IsCheckable)
                            menuItem.IsChecked = !menuItem.IsChecked;
                        menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning("MenuContainer::RaiseTrayClick", "The tray menu action failed: " + ex.Message);
                    }
                }
            )
        );
    }

    private static string GetTrayLabel(MenuItem menuItem)
    {
        if (menuItem.Header is string header && !string.IsNullOrWhiteSpace(header))
        {
            return header;
        }

        string extracted = ExtractText(menuItem.Header);
        return string.IsNullOrWhiteSpace(extracted) ? menuItem.Name ?? string.Empty : extracted;
    }

    private static string ExtractText(object? content)
    {
        switch (content)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case TextBlock textBlock:
                return textBlock.Text;
            case ContentControl contentControl:
                return ExtractText(contentControl.Content);
            case Panel panel:
                {
                    foreach (UIElement child in panel.Children)
                    {
                        string value = ExtractText(child);
                        if (!string.IsNullOrWhiteSpace(value))
                            return value;
                    }

                    return string.Empty;
                }
            case Decorator decorator:
                return ExtractText(decorator.Child);
            default:
                return string.Empty;
        }
    }

    public void ApplyBackdrop()
    {
        if (base.ContextMenu?.IsOpen == true)
            Voidstrap.UI.WindowBackdrop.ApplyContextMenu(base.ContextMenu);
    }

    internal void OpenTrayMenu()
    {
        const string LOG_IDENT = "MenuContainer::OpenTrayMenu";
        const uint MenuKey = 0x12;
        const uint KeyUp = 0x2;
        System.Windows.Controls.ContextMenu? menu = base.ContextMenu;
        if (menu == null || !Voidstrap.Utility.Platform.IsWindows || _handle == IntPtr.Zero)
        {
            App.Logger.WriteLine(LOG_IDENT, "Tray menu host is not ready");
            return;
        }
        Activate();
        if (!PInvoke.SetForegroundWindow(new HWND(_handle)))
        {
            keybd_event(MenuKey, 0, 0, 0);
            PInvoke.SetForegroundWindow(new HWND(_handle));
            keybd_event(MenuKey, 0, KeyUp, 0);
        }
        if (menu.IsOpen)
            return;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
        App.Logger.WriteLine(LOG_IDENT, "Opened the tray menu");
    }

    [LibraryImport("user32.dll", EntryPoint = "keybd_event")]
    private static partial void keybd_event(uint key, byte scan, uint flags, UIntPtr extraInfo);

    private void ContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        SyncMenuState();
        if (_activityWatcher?.InGame == true)
        {
            _memoryTimer.Start();
            _playTimer.Start();
            MemoryTimer_Tick(null, EventArgs.Empty);
            PlayTimer_Tick(sender, EventArgs.Empty);
        }
        ApplyBackdrop();
        bool enabled = _activityWatcher?.InGame == true && ActivityWatcher.PlayerLoggingEnabled;
        OutputConsoleMenuItem.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled)
        {
            _outputConsole?.Close();
        }
    }

    private void ContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _memoryTimer.Stop();
        _playTimer.Stop();
    }

    private void Window_Closed(object sender, EventArgs e)
    {
        if (_closed)
            return;
        _closed = true;
        SpotifyEngine.Shared.EngineStateChanged -= OnSpotifyEngineStateChanged;
#if CROSSPLAT
        DetachTrayMenuProvider();
#endif
        _lifetimeCts.Cancel();
        CancelSession();
        _memoryTimer.Stop();
        _memoryTimer.Tick -= MemoryTimer_Tick;
        _playTimer.Stop();
        _playTimer.Tick -= PlayTimer_Tick;
        try
        {
            if (_activityWatcher != null)
            {
                _activityWatcher.OnLogOpen -= ActivityWatcher_OnLogOpen;
                _activityWatcher.OnGameJoin -= ActivityWatcher_OnGameJoin;
                _activityWatcher.OnGameLeave -= ActivityWatcher_OnGameLeave;
            }
        }
        catch { }
        CloseSessionDock();
        StopSessionNotifier();
        StopScreenshotWatcher();
        _clipperIndicator?.Dispose();
        ClipperService.ClipSaved -= OnClipSaved;
        ClipperService.Failed -= OnClipperFailed;
        ClipperService.EndSession();
        if (_sessionDockHotkeyRegistered && Voidstrap.Utility.Platform.IsWindows)
            UnregisterHotKey(_handle, SessionDockHotkeyId);
        ReleaseClipperHotkeys();
        if (_crosshairHotkeyRegistered && Voidstrap.Utility.Platform.IsWindows)
            UnregisterHotKey(_handle, CrosshairHotkeyId);
        _crosshairHotkeyRegistered = false;
        _portableCrosshairHotkey?.Dispose();
        _portableCrosshairHotkey = null;
        _riShadeHotkeyRegistered = false;
        _portableRiShadeHome?.Dispose();
        _portableRiShadeHome = null;
        _portableRiShadeInsert?.Dispose();
        _portableRiShadeInsert = null;
        _portableHotkey?.Dispose();
        _portableHotkey = null;
        _source?.RemoveHook(WindowMessage);
        if (ReferenceEquals(_currentInstance, this))
            _currentInstance = null;
        CloseChildWindows();
        if (Application.Current.Resources["NotificationWindow"] is NotificationWindow notificationWindow)
        {
            try
            {
                notificationWindow.Close();
            }
            catch { }
            Application.Current.Resources.Remove("NotificationWindow");
        }
        CurrentGameIcon.Source = null;
        base.DataContext = null;
        if (base.ContextMenu != null)
        {
            base.ContextMenu.Opened -= ContextMenu_Opened;
            base.ContextMenu.Closed -= ContextMenu_Closed;
            base.ContextMenu.DataContext = null;
        }
        _lifetimeCts.Dispose();
        App.Logger.WriteLine("MenuContainer::Window_Closed", "Context menu container closed");
    }

    private void CloseChildWindows()
    {
        Window[] windows = new Window?[]
        {
            _serverInformationWindow,
            _gameHistoryWindow,
            _musicPlayerWindow,
            _gamePassWindow,
            _diagnosticsWindow,
            _outputConsole,
        }
            .OfType<Window>()
            .ToArray();
        foreach (Window window in windows)
        {
            window.Closed -= ChildWindow_Closed;
            try
            {
                window.Close();
            }
            catch { }
        }
        _serverInformationWindow = null;
        _gameHistoryWindow = null;
        _musicPlayerWindow = null;
        _gamePassWindow = null;
        _outputConsole = null;
        _diagnosticsWindow = null;
    }

    private void ChildWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Closed -= ChildWindow_Closed;
            Voidstrap.UI.LinuxWindowMemory.ReleaseAfterClose(window, compact: false);
        }
        if (ReferenceEquals(sender, _serverInformationWindow))
            _serverInformationWindow = null;
        else if (ReferenceEquals(sender, _gameHistoryWindow))
            _gameHistoryWindow = null;
        else if (ReferenceEquals(sender, _musicPlayerWindow))
            _musicPlayerWindow = null;
        else if (ReferenceEquals(sender, _gamePassWindow))
            _gamePassWindow = null;
        else if (ReferenceEquals(sender, _outputConsole))
            _outputConsole = null;
        else if (ReferenceEquals(sender, _diagnosticsWindow))
            _diagnosticsWindow = null;
    }

    private void RichPresenceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _watcher.RichPresence?.SetVisibility(((MenuItem)sender).IsChecked);
    }

    private void FrameGenMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Voidstrap.Integrations.FrameGeneration.FrameGenManager.SetEnabled(FrameGenMenuItem.IsChecked);
        SyncFrameGenItems();
    }

    private void FrameGenUnlimitedMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Voidstrap.Integrations.FrameGeneration.FrameGenManager.SetMode(FrameGenUnlimitedMenuItem.IsChecked ? 2 : 1);
        SyncFrameGenItems();
    }

    private void FrameGenOverlayMenuItem_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Prop.FrameGenOverlayShow = FrameGenOverlayMenuItem.IsChecked;
        App.Settings.SaveDeferred();
    }

    private void FrameWarpMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Voidstrap.Integrations.FrameWarp.FrameWarpManager.SetEnabled(FrameWarpMenuItem.IsChecked);
    }

    private void FrameWarpOverlayMenuItem_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Prop.FrameWarpOverlayShow = FrameWarpOverlayMenuItem.IsChecked;
        App.Settings.SaveDeferred();
    }

    private async void InviteDeeplinkMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activityWatcher?.Data is not { ServerType: ServerType.Public } data)
        {
            return;
        }
        string deeplink = data.GetInviteDeeplink();
        try
        {
            if (!await Voidstrap.Utility.ClipboardService.SetTextAsync(deeplink))
                App.Logger.WriteWarning("MenuContainer::InviteDeeplink", "The invite link could not be copied to the system clipboard");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MenuContainer::InviteDeeplink", ex);
        }
    }

    private void ServerDetailsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ShowServerInformationWindow();
    }

    private void CantSeeOverlaysMenuItem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_closed)
                return;
            if (_diagnosticsWindow == null)
            {
                _diagnosticsWindow = new DiagnosticsWindow(_activityWatcher);
                _diagnosticsWindow.Closed += ChildWindow_Closed;
            }
            _diagnosticsWindow.Show();
            _diagnosticsWindow.Activate();
        }
        catch (Exception ex)
        {
            Frontend.ShowMessageBox("Could not build the overlay diagnostics: " + ex.Message, MessageBoxImage.Error);
        }
    }

    private void SettingsMenuItem_Click(object sender, RoutedEventArgs e) => App.StartApplication(["-settings"]);

    private async void LogTracerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        string? text = _activityWatcher?.LogLocation;
        if (!string.IsNullOrEmpty(text))
        {
            await Utilities.OpenLogFileAsync(text);
        }
    }

    private void CloseRobloxMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (
            Frontend.ShowMessageBox(Strings.ContextMenu_CloseRobloxMessage, MessageBoxImage.Exclamation, MessageBoxButton.YesNo)
            == MessageBoxResult.Yes
        )
        {
            _watcher.KillRobloxProcess();
        }
    }

    private void JoinLastServerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activityWatcher == null)
            return;
        ShowChildWindow(ref _gameHistoryWindow, () => new ServerHistory(_activityWatcher));
    }

    private void GamePassDetailsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activityWatcher == null)
            return;
        long userId = _activityWatcher.Data.UserId;
        ShowChildWindow(ref _gamePassWindow, () => new GamePassConsole(userId));
    }

    private void MusicPlayerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activityWatcher == null)
            return;
        ShowMusicPlayerWindow();
    }

    private async void SpotifyEngineMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (!SpotifyEngineMenuItem.IsChecked)
        {
            SpotifyEngine.Shared.Stop();
            return;
        }
        await PortableOverlay.RunAsync(this, SpotifyEngine.Shared.StartExplicitAsync);
        SyncSpotifyItems();
    }

    private void OutputConsoleMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activityWatcher == null || !ActivityWatcher.PlayerLoggingEnabled)
            return;
        ShowChildWindow(ref _outputConsole, () => new OutputConsole(_activityWatcher));
    }
}
