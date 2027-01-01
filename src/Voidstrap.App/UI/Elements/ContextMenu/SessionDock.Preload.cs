using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Clipper;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock
{
    private static readonly TimeSpan PrewarmDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RebuildDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PrewarmSpacing = TimeSpan.FromMilliseconds(100);
    private static readonly string[] PrewarmActions =
    [
        "browser",
        "chat",
        "reviews",
        SearchKey,
        "games",
        "layout",
        "adjustments",
        "music",
        HubKey,
        "details",
        "history",
        "keybindings",
        "clips",
        "web",
    ];
    private readonly HashSet<string> _failedPrewarms = new(StringComparer.Ordinal);
    private DispatcherTimer? _prewarmTimer;
    private bool _prewarming;
    private bool _surfaceWarmed;

    private static bool UsesGlassSurface => Voidstrap.Utility.Platform.IsWindows && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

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
                if (!_surfaceWarmed)
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(WarmSurface));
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

    private void WarmSurface()
    {
        if (_closed || _opened || IsVisible || _surfaceWarmed)
            return;
        _surfaceWarmed = true;
        FitWidth();
        DockSurface.Measure(new Size(Width, Height));
        DockSurface.Arrange(new Rect(0, 0, Width, Height));
        new WindowInteropHelper(EnsurePopout()).EnsureHandle();
    }

    private void StartPrewarm(TimeSpan delay)
    {
        if (_closed || LowEndPc.Memory || (NextUnfinished() == null && NextPrewarm() == null))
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
        _panels.Values.FirstOrDefault(static panel => panel.NeedsLayout) ?? _panels.Values.FirstOrDefault(static panel => panel.NeedsDrawing);

    private bool IsPrewarmBlocked =>
        NotificationWindow.AnyMoving
        || _dockTransition != null
        || (_opened ? _deckOpening || _panels.Values.Any(static panel => panel.IsRequested) : IsVisible);

    private string? NextPrewarm() =>
        PrewarmActions.FirstOrDefault(action =>
            !_failedPrewarms.Contains(action)
            && !_panels.ContainsKey(PanelKeyFor(action))
            && (action != "clips" || ClipperService.Enabled)
        );

    private void OnPrewarmTick(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "SessionDock::OnPrewarmTick";
        SessionPanelWindow? unfinished = NextUnfinished();
        string? action = unfinished == null ? NextPrewarm() : null;
        if (_closed || !_activity.InGame || (unfinished == null && action == null))
        {
            _prewarmTimer?.Stop();
            return;
        }
        if (_prewarmTimer != null)
            _prewarmTimer.Interval = PrewarmSpacing;
        if (IsPrewarmBlocked)
            return;
        long started = Stopwatch.GetTimestamp();
        if (unfinished != null)
        {
            FinishAhead(unfinished, started);
            return;
        }
        if (action == null)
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
            else
                panel.DrawAhead();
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

    private void CloakGlassSurface(bool hidden)
    {
        if (!UsesGlassSurface)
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
