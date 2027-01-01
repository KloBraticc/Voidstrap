using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Clipper;
using Voidstrap.Integrations.Keystrokes;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock
{
    private static readonly TimeSpan PrewarmDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RebuildDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PrewarmSpacing = TimeSpan.FromMilliseconds(500);
    private static readonly string[] PrewarmActions =
    [
        SearchKey,
        "browser",
        "games",
        "chat",
        "layout",
        "adjustments",
        "details",
        "history",
        "clips",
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
    }

    private void WarmSurface()
    {
        if (_closed || _opened || IsVisible || _surfaceWarmed)
            return;
        _surfaceWarmed = true;
        FitWidth();
        DockSurface.Measure(new Size(Width, Height));
        DockSurface.Arrange(new Rect(0, 0, Width, Height));
    }

    private void StartPrewarm(TimeSpan delay)
    {
        if (_closed || _opened || IsVisible || LowEndPc.Memory || NextPrewarm() == null)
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

    private string? NextPrewarm() =>
        PrewarmActions.FirstOrDefault(action =>
            !_failedPrewarms.Contains(action)
            && !_panels.ContainsKey(PanelKeyFor(action))
            && (action != "clips" || ClipperService.Enabled)
        );

    private void OnPrewarmTick(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "SessionDock::OnPrewarmTick";
        if (_closed || _opened || IsVisible || !_activity.InGame || NextPrewarm() is not { } action)
        {
            _prewarmTimer?.Stop();
            return;
        }
        if (_prewarmTimer != null)
            _prewarmTimer.Interval = PrewarmSpacing;
        if (NotificationWindow.AnyPresenting)
            return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        _prewarming = true;
        try
        {
            _action(action);
            if (!_panels.ContainsKey(PanelKeyFor(action)))
                _failedPrewarms.Add(action);
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Built the {action} panel ahead of time in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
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
