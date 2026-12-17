using System.Windows;
using System.Windows.Threading;

namespace Voidstrap.Integrations.FastFlagPreview
{
    internal static class PreviewWarmup
    {
        private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(6);

        private static int _scheduled;

        private static DispatcherTimer? _timer;

        public static void Schedule()
        {
            const string LOG_IDENT = "PreviewWarmup::Schedule";
            if (!VoidRenderPreview.IsSupported || !VoidRenderPreview.Ready)
                return;
            try
            {
                Dispatcher? dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null || dispatcher.HasShutdownStarted)
                    return;
                if (Interlocked.Exchange(ref _scheduled, 1) != 0)
                    return;
                DispatcherTimer timer = new(DispatcherPriority.ApplicationIdle, dispatcher)
                {
                    Interval = StartDelay,
                };
                timer.Tick += OnStartTick;
                _timer = timer;
                timer.Start();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.Logger.WriteLine(LOG_IDENT, "The preview warm up could not be scheduled: " + ex.Message);
            }
        }

        private static void OnStartTick(object? sender, EventArgs e)
        {
            const string LOG_IDENT = "PreviewWarmup::OnStartTick";
            if (_timer is DispatcherTimer timer)
            {
                timer.Stop();
                timer.Tick -= OnStartTick;
                _timer = null;
            }
            try
            {
                VoidRenderPreview.Warm();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.Logger.WriteLine(LOG_IDENT, "The preview warm up failed: " + ex.Message);
            }
        }

        public static void WarmFramesForPage()
        {
            const string LOG_IDENT = "PreviewWarmup::WarmFramesForPage";
            if (!VoidRenderPreview.IsSupported)
                return;
            try
            {
                VoidRenderPreview.Warm();
                FastFlagPreviewFrame[] frames =
                {
                    FastFlagPreviewFrame.Default,
                    FastFlagPreviewFrame.GrassDefault,
                    FastFlagPreviewFrame.Current(FastFlagPreviewAspect.Quality),
                    FastFlagPreviewFrame.Current(FastFlagPreviewAspect.TextureQuality),
                    FastFlagPreviewFrame.Current(FastFlagPreviewAspect.Grass),
                    FastFlagPreviewFrame.Current(FastFlagPreviewAspect.Msaa),
                    FastFlagPreviewFrame.Current(FastFlagPreviewAspect.GraySky),
                };
                VoidRenderPreview.Prewarm(frames, true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.Logger.WriteLine(LOG_IDENT, "The page preview warm up failed: " + ex.Message);
            }
        }
    }
}
