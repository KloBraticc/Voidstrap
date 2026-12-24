namespace Voidstrap.Integrations.Clipper;

internal static class ClipperErrorText
{
    public static string Describe(this ClipperError error, string fallback) =>
        error switch
        {
            ClipperError.DiskFull => Strings.Ui_Clipper_ErrorDiskFull,
            ClipperError.NoCapture => Strings.Ui_Clipper_ErrorCapture,
            ClipperError.NoEncoder => Strings.Ui_Clipper_ErrorEncoder,
            ClipperError.MissingMedia => Utility.Platform.IsWindows ? Strings.Ui_Clipper_ErrorMediaPack : Strings.Ui_Clipper_ErrorMediaTools,
            ClipperError.Empty or ClipperError.NotRunning => Strings.Ui_Clipper_ErrorEmpty,
            _ => fallback,
        };
}
