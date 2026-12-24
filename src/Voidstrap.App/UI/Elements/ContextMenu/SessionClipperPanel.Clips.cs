using System.Windows;
using System.Windows.Media;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionClipperPanel
{
    private const long ReplayLengthMs = 10000;

    private const long MarkedLengthMs = 5000;

    private List<ClipItemViewModel> _items = [];

    private int _listVersion;

    private SavedClipInfo? _cut;

    private bool _cutsReplay;

    private long _cutStartMs;

    private long _cutEndMs;

    private bool _loadingFrame;

    private async Task RefreshClipsAsync()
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
        try
        {
            foreach (ClipItemViewModel item in _items.Where(static item => item.Thumbnail == null).ToList())
            {
                if (version != _listVersion || !TitleScrollHost.IsVisible)
                    return;
                item.Thumbnail = await ClipLibrary.ThumbnailAsync(item.Clip, _closing.SafeToken());
            }
        }
        catch (OperationCanceledException) { }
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
        if (await RunAsync(ClipperService.CaptureRewindAsync) is { } replay && !_closing.IsCancellationRequested)
            OpenCutter(replay, true);
    }

    private void OpenCutter(SavedClipInfo clip, bool replay)
    {
        CloseCutter();
        CutPosition.Maximum = clip.DurationMs;
        CutPosition.Value = replay ? clip.DurationMs : 0;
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
        ShowCut();
    }

    private void CloseCutter()
    {
        if (_cut == null)
            return;
        _cut = null;
        CutPicture.Source = null;
        CutCard.Visibility = Visibility.Collapsed;
        if (_cutsReplay)
            ClipLibrary.DiscardRewind();
    }

    private void CloseCutter_Click(object sender, RoutedEventArgs e) => CloseCutter();

    private void CutPosition_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ShowCut();

    private void CutStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string step })
            CutPosition.Value += int.Parse(step, CultureInfo.InvariantCulture);
    }

    private void MarkStart_Click(object sender, RoutedEventArgs e)
    {
        if (_cut is not { } clip)
            return;
        _cutStartMs = Math.Min((long)CutPosition.Value, clip.DurationMs - ClipItemViewModel.ShortestClipMs);
        if (_cutEndMs < _cutStartMs + ClipItemViewModel.ShortestClipMs)
            _cutEndMs = Math.Min(clip.DurationMs, _cutStartMs + MarkedLengthMs);
        ShowCut();
    }

    private void MarkEnd_Click(object sender, RoutedEventArgs e)
    {
        _cutEndMs = Math.Max((long)CutPosition.Value, ClipItemViewModel.ShortestClipMs);
        if (_cutStartMs > _cutEndMs - ClipItemViewModel.ShortestClipMs)
            _cutStartMs = Math.Max(0, _cutEndMs - MarkedLengthMs);
        ShowCut();
    }

    private void ShowCut()
    {
        if (_cut is not { } clip)
            return;
        long position = (long)CutPosition.Value;
        CutRange.Text = Join($"{Moment(_cutStartMs)} : {Moment(_cutEndMs)}", Seconds(_cutEndMs - _cutStartMs) + "s");
        CutTime.Text = _cutsReplay
            ? string.Format(Strings.Ui_Clipper_SecondsAgo, Seconds(clip.DurationMs - position))
            : Moment(position);
        if (!_loadingFrame)
            _ = LoadFramesAsync();
    }

    private async Task LoadFramesAsync()
    {
        _loadingFrame = true;
        try
        {
            SavedClipInfo? shown = null;
            long shownMs = 0;
            while (_cut is { } clip && (clip != shown || shownMs != (long)CutPosition.Value))
            {
                (shown, shownMs) = (clip, (long)CutPosition.Value);
                ImageSource? picture = await ClipLibrary.FrameAsync(clip, shownMs, _closing.SafeToken());
                if (picture != null && clip == _cut)
                    CutPicture.Source = picture;
            }
        }
        catch (OperationCanceledException) { }
        _loadingFrame = false;
    }

    private async void SaveReplay_Click(object sender, RoutedEventArgs e)
    {
        if (_cut is { } replay)
            await RunAsync(() => ClipperService.SaveRewindAsync(replay.FullPath, _cutStartMs, _cutEndMs));
    }

    private void SaveCopy_Click(object sender, RoutedEventArgs e) => TrimAsync(false);

    private void Replace_Click(object sender, RoutedEventArgs e) => TrimAsync(true);

    private async void TrimAsync(bool replace)
    {
        if (_cut is not { } clip || await RunAsync(() => ClipLibrary.TrimAsync(clip.FullPath, _cutStartMs, _cutEndMs, replace)) is not { } trimmed)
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
