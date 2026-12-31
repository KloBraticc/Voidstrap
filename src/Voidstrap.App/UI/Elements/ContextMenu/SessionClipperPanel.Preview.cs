using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using Voidstrap.Integrations.Clipper;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionClipperPanel
{
    private TrimPreviewScheduler<SavedClipInfo, BitmapSource>? _preview;

    private void InitializePreview()
    {
        _preview = new TrimPreviewScheduler<SavedClipInfo, BitmapSource>(
            static (clip, positionMs, token) => ClipLibrary.FrameAsync(clip, positionMs, token),
            PresentPreview,
            LogPreviewError
        );
    }

    private static void LogPreviewError(Exception error) =>
        App.Logger.WriteException("SessionClipperPanel::Preview", error);

    private void PresentPreview(TrimPreviewUpdate<SavedClipInfo, BitmapSource> update)
    {
        switch (update.State)
        {
            case TrimPreviewState.Loading:
                CutPicture.Source = update.Picture;
                CutPicture.Opacity = update.Picture == null ? 1 : 0.55;
                CutPicture.Visibility = update.Picture == null ? Visibility.Collapsed : Visibility.Visible;
                CutPreviewShade.Visibility = update.Picture == null ? Visibility.Collapsed : Visibility.Visible;
                CutPreviewLoading.Visibility = Visibility.Visible;
                CutPreviewUnavailable.Visibility = Visibility.Collapsed;
                break;
            case TrimPreviewState.Ready:
                CutPicture.Source = update.Picture;
                CutPicture.Opacity = 1;
                CutPicture.Visibility = Visibility.Visible;
                CutPreviewShade.Visibility = Visibility.Collapsed;
                CutPreviewLoading.Visibility = Visibility.Collapsed;
                CutPreviewUnavailable.Visibility = Visibility.Collapsed;
                break;
            case TrimPreviewState.Unavailable:
                CutPicture.Source = null;
                CutPicture.Visibility = Visibility.Collapsed;
                CutPreviewShade.Visibility = Visibility.Collapsed;
                CutPreviewLoading.Visibility = Visibility.Collapsed;
                CutPreviewUnavailable.Visibility = Visibility.Visible;
                break;
            default:
                CutPicture.Source = null;
                CutPicture.Opacity = 1;
                CutPicture.Visibility = Visibility.Collapsed;
                CutPreviewShade.Visibility = Visibility.Collapsed;
                CutPreviewLoading.Visibility = Visibility.Collapsed;
                CutPreviewUnavailable.Visibility = Visibility.Collapsed;
                break;
        }
        string? previewName = update.State switch
        {
            TrimPreviewState.Loading => Strings.Ui_Clipper_PreviewLoading,
            TrimPreviewState.Unavailable => Strings.Ui_Clipper_PreviewUnavailable,
            TrimPreviewState.Ready => string.Format(Strings.Ui_Clipper_PreviewAt, CutTime.Text),
            _ => null,
        };
        AutomationProperties.SetName(CutPreviewSurface, previewName ?? string.Empty);
    }
}
