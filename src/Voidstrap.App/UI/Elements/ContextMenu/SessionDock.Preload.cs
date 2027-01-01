using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Clipper;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.Integrations.Overlays;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock
{
    private static readonly TimeSpan PrewarmDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RebuildDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PrewarmSpacing = TimeSpan.FromMilliseconds(100);
    private const int PrewarmRest = 3;
    private static readonly string[] PrewarmActions =
    [
        "browser",
        "chat",
        "reviews",
        SearchKey,
        "games",
        "adjustments",
        "music",
        HubKey,
        "details",
        "history",
        "keybindings",
        "clips",
        "web",
        "layout",
    ];
    private readonly HashSet<string> _failedPrewarms = new(StringComparer.Ordinal);
    private DispatcherTimer? _prewarmTimer;
    private bool _prewarming;
    private bool _drawnAhead;
    private bool _drawingAhead;

    private static bool UsesGlassSurface => Voidstrap.Utility.Platform.IsWindows && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public void Preload()
    {
        if (_closed)
            return;
        KeystrokeAudioService.PrepareDockSounds();
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            CompositorPriority.LeaveEfficiencyMode();
            UpdateSpeed();
            try
            {
                new WindowInteropHelper(this).EnsureHandle();
            }
            catch (InvalidOperationException ex)
            {
                App.Logger.WriteWarning("SessionDock", "The dock window could not be built ahead of time: " + ex.Message);
            }
        }
        StartPrewarm(PrewarmDelay);
        if (_data is { } data)
            _ = PortableOverlay.RunAsync(this, () => PreloadDataAsync(data));
    }

    private async Task PreloadDataAsync(ActivityData data)
    {
        const string LOG_IDENT = "SessionDock::PreloadDataAsync";
        long started = Stopwatch.GetTimestamp();
        try
        {
            (long universeId, long placeId) = GameIds(data);
            CancellationToken token = _lifetimeToken;
            Task<IReadOnlyList<string>> servers = Prepare("server list", () => ServerListMemory.PrepareAsync(placeId, token));
            Task<IReadOnlyList<string>> reviews = Prepare("reviews", () => RoReviewControl.PrefetchAsync(universeId, placeId, token));
            RobloxChatResult<long> self = await RobloxChat.GetSelfAsync(token);
            if (_closed || !ReferenceEquals(_data, data))
                return;
            long userId = self.Status == RobloxChatStatus.Ready ? self.Value : 0;
            _ = LoadProfileAsync();
            Task<IReadOnlyList<string>> chats = userId > 0
                ? Prepare("chats", () => RobloxChatMemory.PrepareAsync(userId, token))
                : Task.FromResult<IReadOnlyList<string>>([]);
            Task<bool> purchases = RobloxPurchases.RefreshAsync(userId, universeId, placeId);
            await Task.WhenAll(servers, reviews, chats, purchases);
            if (_closed || !ReferenceEquals(_data, data))
                return;
            foreach (SessionPanelWindow panel in _panels.Values.Where(static panel => !panel.NeedsLayout).ToArray())
                panel.PreloadView();
            if (LowEndPc.Memory)
                return;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            foreach (string face in servers.Result)
                DynamicRenderSystem.PrefetchFor(face, 56, 56, scale);
            foreach (string face in reviews.Result.Concat(chats.Result))
                DynamicRenderSystem.PrefetchFor(face, 36, 36, scale);
            App.Logger.WriteLine(LOG_IDENT, $"The dock panels were filled ahead of time in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The dock panels could not be filled ahead of time: " + ex.Message);
        }
    }

    private static async Task<IReadOnlyList<string>> Prepare(string name, Func<Task<IReadOnlyList<string>>> load)
    {
        const string LOG_IDENT = "SessionDock::Prepare";
        try
        {
            return await Task.Run(load).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"The {name} could not be prepared: " + ex.Message);
            return [];
        }
    }

    private void OnMemoryTrimmed()
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(DrawAgain));
    }

    private void DrawAgain()
    {
        _drawnAhead = false;
        if (!_opened)
            StartPrewarm(PrewarmDelay);
    }

    private void DrawAhead()
    {
        const string LOG_IDENT = "SessionDock::DrawAhead";
        _drawnAhead = true;
        if (!Voidstrap.Utility.Platform.IsWindows || _opened || IsVisible)
            return;
        _drawingAhead = true;
        UpdateSpeed();
        try
        {
            new WindowInteropHelper(EnsurePopout()).EnsureHandle();
            FitWidth();
            CloakSurface(true);
            if (RobloxWindowTracker.Current is { Valid: true } game)
                SetWindowPos(new WindowInteropHelper(this).EnsureHandle(), HwndTopmost, game.Left, game.Top, 0, 0, 0x0001 | 0x0010);
            Show();
            Rehearse();
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The dock could not be drawn ahead of time: " + ex.Message);
            EndDrawAhead();
        }
    }

    private void Rehearse()
    {
        CheckRenderer();
        _surfaceAway.Jump(AlmostHidden);
        _surfaceAway.Move(0, OpenSpeed, Overshoot);
        PlaceSurface();
        if (App.Settings.Prop.SessionDockGameCards)
            DeckScroll.Visibility = Visibility.Visible;
        foreach (ExperienceCard card in _experienceCards)
            SendCard(card, true, 0);
        RunMotion();
    }

    private void EndDrawAhead()
    {
        if (!_drawingAhead)
            return;
        _drawingAhead = false;
        StopMotion();
        if (!_closed && IsVisible)
            Hide();
        _surfaceAway.Jump(1);
        PlaceSurface();
        foreach (ExperienceCard card in _experienceCards)
        {
            card.Away.Jump(1);
            PlaceCard(card);
        }
        DeckScroll.Visibility = Visibility.Collapsed;
        CloakSurface(false);
        UpdateSpeed();
        MemoryManager.KeepWorkingSet();
    }

    private bool HasPrewarmWork => !_drawnAhead || !LowEndPc.Memory && (NextUnfinished() != null || NextPrewarm() != null);

    private void StartPrewarm(TimeSpan delay)
    {
        if (_closed || !HasPrewarmWork)
            return;
        if (_prewarmTimer == null)
        {
            _prewarmTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            _prewarmTimer.Tick += OnPrewarmTick;
        }
        _prewarmTimer.Stop();
        _prewarmTimer.Interval = delay;
        _prewarmTimer.Start();
    }

    private void StopPrewarm()
    {
        if (_prewarmTimer == null)
            return;
        _prewarmTimer.Stop();
        _prewarmTimer.Tick -= OnPrewarmTick;
        _prewarmTimer = null;
    }

    private SessionPanelWindow? NextUnfinished() =>
        _panels.Values.FirstOrDefault(static panel => panel.NeedsLayout)
        ?? _panels.Values.FirstOrDefault(static panel => panel.NeedsDrawing)
        ?? _panels.Values.FirstOrDefault(static panel => panel.NeedsPreload);

    private bool IsPrewarmBlocked => NotificationWindow.AnyMoving || _motionRunning || _deckRequest != null || IsVisible;

    private string? NextPrewarm() =>
        PrewarmActions.FirstOrDefault(action =>
            !_failedPrewarms.Contains(action)
            && !_panels.ContainsKey(PanelKeyFor(action))
            && (action != "clips" || ClipperService.Enabled)
        );

    private void OnPrewarmTick(object? sender, EventArgs e)
    {
        if (_closed || _opened || !_activity.InGame || !HasPrewarmWork)
        {
            _prewarmTimer?.Stop();
            return;
        }
        TimeSpan rest = PrewarmSpacing;
        if (!IsPrewarmBlocked)
        {
            long started = Stopwatch.GetTimestamp();
            SetThreadAlert(false);
            try
            {
                RunPrewarmStep(started);
            }
            finally
            {
                UpdateSpeed();
            }
            rest = TimeSpan.FromTicks(Math.Max(rest.Ticks, Stopwatch.GetElapsedTime(started).Ticks * PrewarmRest));
        }
        if (_prewarmTimer != null)
            _prewarmTimer.Interval = rest;
    }

    private void RunPrewarmStep(long started)
    {
        const string LOG_IDENT = "SessionDock::RunPrewarmStep";
        if (!_drawnAhead)
        {
            DrawAhead();
            return;
        }
        if (NextUnfinished() is { } unfinished)
        {
            FinishAhead(unfinished, started);
            return;
        }
        if (NextPrewarm() is not { } action)
            return;
        _prewarming = true;
        try
        {
            _action(action);
            if (!_panels.ContainsKey(PanelKeyFor(action)))
                _failedPrewarms.Add(action);
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Built the {action} panel ahead of time in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
            );
        }
        catch (Exception ex)
        {
            _failedPrewarms.Add(action);
            App.Logger.WriteWarning(LOG_IDENT, $"The {action} panel could not be built ahead of time: " + ex.Message);
        }
        finally
        {
            _prewarming = false;
        }
    }

    private static void FinishAhead(SessionPanelWindow panel, long started)
    {
        const string LOG_IDENT = "SessionDock::FinishAhead";
        try
        {
            if (panel.NeedsLayout)
                panel.LayOutAhead();
            else if (panel.NeedsDrawing)
                panel.DrawAhead();
            else
                panel.PreloadNext();
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Prepared the {panel.PanelKey} panel ahead of time in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"The {panel.PanelKey} panel could not be finished ahead of time: " + ex.Message);
        }
    }

    private static void ApplyGlassSurface(IntPtr handle)
    {
        const string LOG_IDENT = "SessionDock::ApplyGlassSurface";
        if (HwndSource.FromHwnd(handle)?.CompositionTarget is not { } target)
            return;
        target.BackgroundColor = Colors.Transparent;
        GlassMargins margins = new() { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        int result = DwmExtendFrameIntoClientArea(handle, ref margins);
        int square = 1;
        _ = DwmSetWindowAttribute(handle, 33, ref square, sizeof(int));
        int noBorder = unchecked((int)0xFFFFFFFE);
        _ = DwmSetWindowAttribute(handle, 34, ref noBorder, sizeof(int));
        if (result != 0)
            App.Logger.WriteWarning(LOG_IDENT, $"Windows refused the transparent dock surface, error 0x{result:x}");
    }

    private void CloakSurface(bool hidden)
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        int value = hidden ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 13, ref value, sizeof(int));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlassMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref GlassMargins margins);
}
