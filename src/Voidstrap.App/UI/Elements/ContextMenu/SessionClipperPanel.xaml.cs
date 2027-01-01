using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.Elements.Settings;
using Voidstrap.UI.ViewModels.ContextMenu;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionClipperPanel : Window
{
    private readonly ClipperViewModel _settings = new();

    private readonly CancellationTokenSource _closing = new();

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    private bool _busy;

    private bool _saving;

    public SessionClipperPanel()
    {
        DataContext = _settings;
        InitializeComponent();
        InlineSettings.DataContext = ClipperSettingsViewModel.Instance;
        InlineSettings.KeybindRequested += KeybindButton_Click;
        _ = ClipperSettingsViewModel.Instance.ReloadAsync();
        _timer.Tick += OnTick;
        ClipperService.StateChanged += OnStateChanged;
        ClipperService.ClipSaved += OnClipSaved;
        Closed += OnPanelClosed;
        UpdateStatus();
    }

    private void OnPanelClosed(object? sender, EventArgs e)
    {
        Closed -= OnPanelClosed;
        InlineSettings.KeybindRequested -= KeybindButton_Click;
        ClipperService.StateChanged -= OnStateChanged;
        ClipperService.ClipSaved -= OnClipSaved;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _closing.Cancel();
        _closing.Dispose();
        CloseCutter();
    }

    private void OnTick(object? sender, EventArgs e) => UpdateStatus();

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _timer.IsEnabled = TitleScrollHost.IsVisible;
        if (!TitleScrollHost.IsVisible)
            return;
        _settings.Refresh();
        UpdateStatus();
        _ = RefreshClipsAsync();
        ShowCut();
    }

    private void OnStateChanged() =>
        WhenVisible(() =>
        {
            _settings.Refresh();
            UpdateStatus();
        });

    private void OnClipSaved(SavedClipInfo clip) =>
        WhenVisible(() =>
        {
            ShowFeedback(Describe(Strings.Ui_Clipper_ClipSaved, clip));
            _ = RefreshClipsAsync();
        });

    private void WhenVisible(Action update)
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            () =>
            {
                if (TitleScrollHost.IsVisible)
                    update();
            }
        );
    }

    private void UpdateStatus()
    {
        ClipperStatus status = ClipperService.Status;
        bool enabled = ClipperService.Enabled;
        bool replays = enabled && ClipperService.ClipMode;
        bool running = status.Phase == ClipperPhase.Running;
        int length = ClipperService.BufferSeconds;
        OverlayShortcut chosen = ClipperService.ClipMode ? ClipperService.SaveShortcut : ClipperService.RecordShortcut;
        string? shortcut = chosen is { IsSet: true } active ? active.Describe() : null;
        string picture = $"{status.Width}x{status.Height} @ {status.Fps} FPS";

        (Brush color, string headline, string details) =
            ClipperService.Preparing
                ? (ClipperColors.Waiting, Strings.Ui_Clipper_StatusStarting, Strings.Ui_Clipper_StatusPreparingEncoder)
            : status.Recording != 0
                ? (
                    ClipperColors.Recording,
                    Join(Strings.Ui_Clipper_StatusRecording, SavedClipInfo.FormatTime(status.RecordedMs)),
                    Join(picture, SavedClipInfo.FormatSize(status.RecordedBytes), shortcut)
                )
            : ClipperService.LastError is { } error ? (ClipperColors.Waiting, Strings.Ui_Clipper_Title, error)
            : replays && running ? (ClipperColors.Ready, Strings.Ui_Clipper_StatusClipReady, Join(picture, shortcut))
            : replays || ClipperService.Recording
                ? (ClipperColors.Waiting, Strings.Ui_Clipper_StatusStarting, Strings.Ui_Clipper_StatusStartingSub)
            : !enabled ? (ClipperColors.Idle, Strings.Ui_Clipper_StatusDisabled, Strings.Ui_Clipper_StatusDisabledSub)
            : shortcut == null ? (ClipperColors.Ready, Strings.Ui_Clipper_StatusReadyRecord, Strings.Ui_Clipper_NoShortcutDescription)
            : (ClipperColors.Ready, Strings.Ui_Clipper_StatusReadyRecord, string.Format(Strings.Ui_Clipper_StatusReadyRecordSub, shortcut));

        StatusDot.Fill = color;
        StatusHeadline.Text = headline;
        StatusSubline.Text = details;
        BufferRow.Visibility = replays && running ? Visibility.Visible : Visibility.Collapsed;
        BufferMeter.Maximum = length;
        BufferMeter.Value = status.BufferedMs / 1000.0;
        BufferReadout.Text = Join($"{Math.Min(status.BufferedMs / 1000, length)}s / {length}s", SavedClipInfo.FormatSize(status.BufferedBytes));
        RecordButton.IsEnabled = !_busy && !ClipperService.Preparing;
        RecordButtonText.Text = ClipperService.Recording ? Strings.Ui_Clipper_StopRecording : Strings.Ui_Clipper_StartRecording;
        SaveButton.IsEnabled = !_busy && status.BufferedMs >= ClipItemViewModel.ShortestClipMs;
        SaveButtonText.Text = _saving ? Strings.Ui_Clipper_Saving : Strings.Ui_Clipper_SaveClip;
        RewindButton.IsEnabled = SaveButton.IsEnabled;
        CutCard.IsEnabled = !_busy;
    }

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClipperEnabled = true;
        await RunAsync(static () => ClipperService.ToggleRecordingAsync(), Strings.Ui_Clipper_ErrorCapture);
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _saving = true;
        await RunAsync(static () => ClipperService.SaveClipAsync(), Strings.Ui_Clipper_SaveFailed);
        _saving = false;
        UpdateStatus();
    }

    private async Task<SavedClipInfo?> RunAsync(Func<Task<ClipperResult>> work, string failure)
    {
        const string LOG_IDENT = "SessionClipperPanel::RunAsync";
        _busy = true;
        ShowFeedback(null);
        UpdateStatus();
        ClipperResult result = default;
        try
        {
            result = await work();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowFeedback(failure);
        }
        finally
        {
            _busy = false;
            UpdateStatus();
        }
        if (result.Error != null)
            ShowFeedback(result.Error);
        return result.Clip;
    }

    private void KeybindButton_Click(object? sender, EventArgs e)
    {
        SessionDock.ActiveInstance?.OpenAction("keybindings");
    }

    private void ShowFeedback(string? message)
    {
        Feedback.Text = message ?? string.Empty;
        Feedback.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Describe(string result, SavedClipInfo clip) =>
        $"{result}: {clip.FileName} ({Join(clip.FormattedDuration, clip.FormattedSize)})";

    private static string Join(params string?[] parts) => string.Join(" • ", parts.Where(static part => part != null));
}
