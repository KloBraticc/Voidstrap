namespace Voidstrap.Integrations.FastFlagPreview
{
    internal static class PreviewWarmup
    {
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
                App.Logger.WriteWarning(LOG_IDENT, "The page preview warm up failed: " + ex.Message);
            }
        }
    }
}
