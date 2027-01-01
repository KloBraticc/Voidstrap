using System.Windows;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.Keystrokes;

public partial class KeystrokeOverlayWindow : Window
{
    public const string ResetStatisticsCommand = "Reset keystroke statistics";

    private const int ThemeReloadMilliseconds = 500;
    private const string SpeedName = "Keystrokes";

    private static KeystrokeOverlayWindow? _active;
    private static bool _screenDragHidden;
    private static int _reconcilePending;

    private readonly RobloxOverlayAnchor _anchor;
    private readonly KeystrokeXmlView _themeView = new(liveInput: true);
    private readonly DispatcherTimer _themeReload = new() { Interval = TimeSpan.FromMilliseconds(ThemeReloadMilliseconds) };
    private FileSystemWatcher? _themeFiles;
    private string? _themeFailure;
    private bool _closed;

    private KeystrokeOverlayWindow()
    {
        Opacity = _screenDragHidden ? 0 : 1;
        Voidstrap.UI.CornerStyle.SetKeep(this, true);
        InitializeComponent();
        LinuxOverlaySurface.ReleaseMainWindowClaim(this);
        ThemeHost.Content = _themeView;

        _themeView.ThemeStateChanged += OnThemeStateChanged;
        _themeReload.Tick += OnThemeReload;
        _anchor = new RobloxOverlayAnchor(this, placement: RobloxOverlayPlacement.Center, customPosition: ComputePosition, clickThrough: true);
        IsVisibleChanged += OnOverlayVisibleChanged;
        KeystrokeInputService.KeyChanged += OnKeyChanged;
        KeystrokeThemeManager.ActiveThemeChanged += OnActiveThemeChanged;
        WatchThemeFiles();
        RefreshConfiguration();
        _anchor.Open();
    }

    private static bool InGame => Watcher.Current?.ActivityWatcher is { } activity && (activity.InGame || activity.Data.PlaceId > 0);

    internal static bool Wanted => App.Settings.Prop.KeystrokesOverlayEnabled || SoundsWanted;

    private static bool SoundsWanted => App.Settings.Prop.KeystrokesKeyboardSound || App.Settings.Prop.KeystrokesMouseSound;

    internal static void SetScreenDragHidden(bool hidden)
    {
        _screenDragHidden = hidden;
        if (_active != null)
            _active.Opacity = hidden ? 0 : 1;
    }

    public static void Reconcile()
    {
        if (Interlocked.Exchange(ref _reconcilePending, 1) == 0 && !RunOnUi(ReconcileCore))
            Interlocked.Exchange(ref _reconcilePending, 0);
    }

    public static void CloseAll() => RunOnUi(CloseCore);

    public static void ResetStatistics()
    {
        App.Settings.Prop.KeystrokesStatisticsReset++;
        App.Settings.SaveDeferred();
        Reconcile();
    }

    private static bool RunOnUi(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return false;
        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
        return true;
    }

    private static void ReconcileCore()
    {
        Interlocked.Exchange(ref _reconcilePending, 0);
        if (!InGame || !Wanted)
        {
            CloseCore();
            return;
        }

        KeystrokeInputService.Start();
        KeystrokeAudioService.PrepareKeySounds();
        if (!App.Settings.Prop.KeystrokesOverlayEnabled)
            _active?.Close();
        else if (_active == null)
            _active = new KeystrokeOverlayWindow();
        else
            _active.RefreshConfiguration();
    }

    private static void CloseCore()
    {
        KeystrokeInputService.Stop();
        _active?.Close();
    }

    private static (int Left, int Top) ComputePosition(RobloxWindowRect rect, double scaleX, double scaleY, int width, int height)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new();
        return (
            Place(rect.Left, rect.Width, width, layout.SafeKeystrokesEdgeSpacing * scaleX, layout.SafeKeystrokesHorizontal),
            Place(rect.Top, rect.Height, height, layout.SafeKeystrokesEdgeSpacing * scaleY, layout.SafeKeystrokesVertical)
        );
    }

    private static int Place(int start, int available, int size, double margin, double percent)
    {
        double room = Math.Max(0, available - size - margin * 2);
        return start + (int)Math.Round(margin + room * percent / 100.0);
    }

    private void RefreshConfiguration()
    {
        if (_closed)
            return;
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new();
        OverlayScaleTransform.ScaleX = OverlayScaleTransform.ScaleY = layout.SafeKeystrokesScale;
        RootLayout.Opacity = layout.SafeKeystrokesOpacity;
        _themeView.LoadConfigured();
        _anchor.Refresh();
    }

    private void WatchThemeFiles()
    {
        const string LOG_IDENT = "KeystrokeOverlayWindow::WatchThemeFiles";

        try
        {
            _themeFiles = new FileSystemWatcher(Paths.CustomKeystrokeThemes) { IncludeSubdirectories = true };
            _themeFiles.Changed += OnThemeFileChanged;
            _themeFiles.Created += OnThemeFileChanged;
            _themeFiles.Renamed += OnThemeFileChanged;
            _themeFiles.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Theme edits will show after the next game join: " + ex.Message);
        }
    }

    private void OnThemeFileChanged(object sender, FileSystemEventArgs e) => Dispatcher.BeginInvoke(RestartThemeReload);

    private void RestartThemeReload()
    {
        if (_closed)
            return;
        _themeReload.Stop();
        _themeReload.Start();
    }

    private void OnThemeReload(object? sender, EventArgs e)
    {
        _themeReload.Stop();
        KeystrokeThemeManager.NotifyThemeChanged();
        _themeView.LoadConfigured(force: true);
    }

    private void OnActiveThemeChanged() => Dispatcher.BeginInvoke(RefreshConfiguration);

    private void OnThemeStateChanged(string? error)
    {
        const string LOG_IDENT = "KeystrokeOverlayWindow::OnThemeStateChanged";

        if (error == null || error == _themeFailure)
            return;
        _themeFailure = error;
        App.Logger.WriteWarning(LOG_IDENT, "Keystroke theme error: " + error);
    }

    private void OnKeyChanged(string name, bool isDown) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _themeView.SetKey(name, isDown));

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e) => _anchor?.Refresh();

    private void OnOverlayLoaded(object? sender, RoutedEventArgs e)
    {
        LinuxOverlaySurface.MakeClickThrough(this);
    }

    private void OnOverlayVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => MemoryManager.SetOverlayActive(SpeedName, IsVisible);

    private void OnOverlayClosed(object? sender, EventArgs e)
    {
        _closed = true;
        if (ReferenceEquals(_active, this))
            _active = null;
        KeystrokeInputService.KeyChanged -= OnKeyChanged;
        KeystrokeThemeManager.ActiveThemeChanged -= OnActiveThemeChanged;
        if (_themeFiles != null)
        {
            _themeFiles.Changed -= OnThemeFileChanged;
            _themeFiles.Created -= OnThemeFileChanged;
            _themeFiles.Renamed -= OnThemeFileChanged;
            _themeFiles.Dispose();
        }
        _themeReload.Stop();
        _themeReload.Tick -= OnThemeReload;
        _themeView.ThemeStateChanged -= OnThemeStateChanged;
        _themeView.Dispose();
        _anchor.Dispose();
        IsVisibleChanged -= OnOverlayVisibleChanged;
        MemoryManager.SetOverlayActive(SpeedName, false);
    }
}
