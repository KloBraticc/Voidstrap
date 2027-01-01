using System.Windows;
using System.Windows.Media;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionClipperPanel
{
    private const long ReplayLengthMs = 10000;

    private List<ClipItemViewModel> _items = [];

    private int _listVersion;

    private SavedClipInfo? _cut;

    private bool _cutsReplay;

    private long _cutStartMs;

    private long _cutEndMs;

    private bool _loadingFrames;

    private async Task RefreshClipsAsync()
    {
        const string LOG_IDENT = "SessionClipperPanel::RefreshClipsAsync";
        try
        {
            await LoadClipsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private async Task LoadClipsAsync()
    {
        int version = ++_listVersion;
        List<SavedClipInfo> clips = await ClipLibrary.ListAsync();
        if (version != _listVersion || _closing.IsCancellationRequested)
            return;
        Dictionary<string, ClipItemViewModel> known = _items.ToDictionary(static item => item.Clip.FullPath);
        _items = clips.ConvertAll(clip =>
            known.TryGetValue(clip.FullPath, out ClipItemViewModel? item) && item.Clip.SizeBytes == clip.SizeBytes
                ? item
                : new ClipItemViewModel(clip)
        );
        Clips.ItemsSource = _items;
        NoClips.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (ClipItemViewModel item in _items.Where(static item => item.Thumbnail == null).ToList())
        {
            if (version != _listVersion || !TitleScrollHost.IsVisible)
                return;
            item.Thumbnail = await ClipLibrary.ThumbnailAsync(item.Clip, _closing.SafeToken());
        }
    }

    private void RefreshClips_Click(object sender, RoutedEventArgs e) => _ = RefreshClipsAsync();

    private void PlayClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipOf(sender) is { } clip)
            Utilities.ShellExecute(clip.FullPath);
    }

    private async void DeleteClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipOf(sender) is not { } clip)
            return;
        if (_cut?.FullPath == clip.FullPath)
            CloseCutter();
        ShowFeedback(await ClipLibrary.DeleteAsync(clip.FullPath) ? null : Strings.Ui_Clipper_DeleteFailed);
        await RefreshClipsAsync();
    }

    private void TrimClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipOf(sender) is { } clip)
            OpenCutter(clip, false);
    }

    private async void RewindButton_Click(object sender, RoutedEventArgs e)
    {
        CloseCutter();
        if (await RunAsync(ClipperService.CaptureRewindAsync, Strings.Ui_Clipper_RewindFailed) is { } replay && !_closing.IsCancellationRequested)
            OpenCutter(replay, true);
    }

    private void OpenCutter(SavedClipInfo clip, bool replay)
    {
        CloseCutter();
        _cut = clip;
        _cutsReplay = replay;
        _cutStartMs = replay ? Math.Max(0, clip.DurationMs - ReplayLengthMs) : 0;
        _cutEndMs = clip.DurationMs;
        CutTitle.Text = replay ? Strings.Ui_Clipper_Rewind : $"{Strings.Ui_Clipper_Trim}: {clip.Title}";
        SaveReplayButton.Visibility = replay ? Visibility.Visible : Visibility.Collapsed;
        SaveCopyButton.Visibility = replay ? Visibility.Collapsed : Visibility.Visible;
        ReplaceButton.Visibility = SaveCopyButton.Visibility;
        CutCard.Visibility = Visibility.Visible;
        CutCard.BringIntoView();
        CutTimeline.Configure(
            clip.DurationMs,
            _cutStartMs,
            _cutEndMs,
            replay ? clip.DurationMs : 0,
            ClipItemViewModel.ShortestClipMs
        );
        ShowFrame(null, true);
        ShowCut();
    }

    private void CloseCutter()
    {
        if (_cut == null)
            return;
        _cut = null;
        CutCard.Visibility = Visibility.Collapsed;
        CutPicture.Source = null;
        if (_cutsReplay)
            ClipLibrary.DiscardRewind();
        _cutsReplay = false;
    }

    private void CloseCutter_Click(object sender, RoutedEventArgs e) => CloseCutter();

    private void CutTimeline_Changed(object? sender, EventArgs e)
    {
        if (_cut == null)
            return;
        _cutStartMs = CutTimeline.SelectionStartMs;
        _cutEndMs = CutTimeline.SelectionEndMs;
        ShowCut();
    }

    private void ShowCut()
    {
        if (_cut is not { } clip)
            return;
        long position = CutTimeline.PreviewPositionMs;
        CutStartTime.Text = Moment(_cutStartMs);
        CutEndTime.Text = Moment(_cutEndMs);
        CutLength.Text = string.Format(Strings.Ui_Clipper_Seconds, Seconds(_cutEndMs - _cutStartMs));
        CutTime.Text = _cutsReplay
            ? string.Format(Strings.Ui_Clipper_SecondsAgo, Seconds(clip.DurationMs - position))
            : Moment(position);
        if (!_loadingFrames)
            _ = LoadFramesAsync();
    }

    private async Task LoadFramesAsync()
    {
        const string LOG_IDENT = "SessionClipperPanel::LoadFramesAsync";
        _loadingFrames = true;
        try
        {
            SavedClipInfo? shown = null;
            long shownMs = 0;
            while (TitleScrollHost.IsVisible && _cut is { } clip && (clip != shown || shownMs != CutTimeline.PreviewPositionMs))
            {
                (shown, shownMs) = (clip, CutTimeline.PreviewPositionMs);
                ImageSource? picture = await ClipLibrary.FrameAsync(clip, shownMs, _closing.SafeToken());
                if (clip == _cut)
                    ShowFrame(picture, false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowFrame(null, false);
        }
        finally
        {
            _loadingFrames = false;
        }
    }

    private void ShowFrame(ImageSource? picture, bool loading)
    {
        CutPicture.Source = picture;
        CutPictureLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        CutPictureMissing.Visibility = picture == null && !loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SaveReplay_Click(object sender, RoutedEventArgs e)
    {
        if (_cut is { } replay)
            await RunAsync(() => ClipperService.SaveRewindAsync(replay.FullPath, _cutStartMs, _cutEndMs), Strings.Ui_Clipper_SaveFailed);
    }

    private void SaveCopy_Click(object sender, RoutedEventArgs e) => TrimAsync(false);

    private void Replace_Click(object sender, RoutedEventArgs e) => TrimAsync(true);

    private async void TrimAsync(bool replace)
    {
        if (_cut is not { } clip || await RunAsync(() => ClipLibrary.TrimAsync(clip.FullPath, _cutStartMs, _cutEndMs, replace), Strings.Ui_Clipper_TrimFailed) is not { } trimmed)
            return;
        if (clip == _cut)
            CloseCutter();
        ShowFeedback(Describe(Strings.Ui_Clipper_TrimSaved, trimmed));
        await RefreshClipsAsync();
    }

    private static SavedClipInfo? ClipOf(object sender) => ((sender as FrameworkElement)?.DataContext as ClipItemViewModel)?.Clip;

    private static string Moment(long milliseconds) => $"{SavedClipInfo.FormatTime(milliseconds)}.{milliseconds / 100 % 10}";

    private static string Seconds(long milliseconds) => (milliseconds / 1000.0).ToString("0.0", Locale.CurrentCulture);
}
