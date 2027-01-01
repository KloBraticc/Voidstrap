#if CROSSPLAT
using System;
using System.Runtime.CompilerServices;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;

namespace Voidstrap.UI;

// The driver waits a full second for a frame the desktop has not handed back, and every change to a window asks for
// one. Closing the dock makes many changes at once, so the waits added up and froze the app.
internal static class LinuxFrameStall
{
    private const int StallMilliseconds = 900;

    private const int FirstPauseMilliseconds = 2000;

    private const int LongestPauseMilliseconds = 8000;

    private static readonly ConditionalWeakTable<ProGpuWpfWindowHost, HostState> States = new();

    private static HostState? _attempt;

    private static ProGpuWpfWindowHost? _attemptHost;

    private static long _attemptStarted;

    private static long _attemptPresented;

    private static long _attemptSkipped;

    private static bool _presentedSinceStall = true;

    private static volatile bool _frameExpected;

    private static bool _frameShown;

    internal static bool FrameShown => _frameShown || (_attemptHost is { } host && host.PresentedFrameCount > _attemptPresented && HasDevice(host));

    internal static bool StaysBlank => _frameExpected && !FrameShown;

    internal static void ExpectFrame() => _frameExpected = true;

    private static bool HasDevice(ProGpuWpfWindowHost host) => host.CompositionTarget?.Context is { IsDeviceLost: false };

    private static long _everyWindowResumesAt;

    internal static bool CanDraw(ProGpuWpfWindowHost host)
    {
        FinishAttempt();
        HostState state = States.GetOrCreateValue(host);
        long now = Environment.TickCount64;
        long resumeAt = Math.Max(state.ResumeAt, _everyWindowResumesAt);
        if (now < resumeAt)
        {
            LinuxSharedGpuDevice.HostConsumeRenderMethod?.Invoke(host, null);
            state.ResumeLater(host, resumeAt - now);
            return false;
        }
        _frameExpected = true;
        _attempt = state;
        _attemptHost = host;
        _attemptStarted = now;
        _attemptPresented = host.PresentedFrameCount;
        _attemptSkipped = host.SkippedFrameCount;
        return true;
    }

    internal static void FinishAttempt()
    {
        if (_attempt is not { } state || _attemptHost is not { } host)
            return;
        _attempt = null;
        _attemptHost = null;
        if (host.PresentedFrameCount != _attemptPresented)
        {
            state.Pause = 0;
            _presentedSinceStall = true;
            _frameShown |= host.PresentedFrameCount > _attemptPresented && HasDevice(host);
            return;
        }
        if (host.SkippedFrameCount != _attemptSkipped)
            return;
        long waited = Environment.TickCount64 - _attemptStarted;
        if (waited < StallMilliseconds)
            return;
        if (state.Pause == 0)
            App.Logger.WriteWarning(
                "LinuxFrameStall",
                "The desktop had no frame for '" + host.SilkWindow?.Title + "' after " + waited + " ms, pausing its drawing for a moment"
            );
        state.Pause = state.Pause == 0 ? FirstPauseMilliseconds : Math.Min(state.Pause * 2, LongestPauseMilliseconds);
        state.ResumeAt = Environment.TickCount64 + state.Pause;
        // Two windows in a row without a frame means the whole desktop is behind, not just one hidden window
        if (!_presentedSinceStall)
            _everyWindowResumesAt = state.ResumeAt;
        _presentedSinceStall = false;
        state.ResumeLater(host, state.Pause);
    }

    private sealed class HostState
    {
        private DispatcherTimer? _resume;

        internal int Pause;

        internal long ResumeAt;

        internal void ResumeLater(ProGpuWpfWindowHost host, long delay)
        {
            if (_resume is not null)
                return;
            WeakReference<ProGpuWpfWindowHost> target = new(host);
            _resume = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(delay + 1) };
            _resume.Tick += delegate
            {
                _resume?.Stop();
                _resume = null;
                if (target.TryGetTarget(out ProGpuWpfWindowHost? waiting))
                    LinuxSharedGpuDevice.ResumeDrawing(waiting);
            };
            _resume.Start();
        }
    }
}
#endif
