using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.ViewModels.ContextMenu;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionClipperPanel : Window
{
    private readonly ClipperViewModel _settings = new();

    private readonly CancellationTokenSource _closing = new();

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    private string? _shortcutProblem;

    private bool _busy;

    private bool _saving;

    internal bool IsRecordingShortcut { get; private set; }

    public SessionClipperPanel()
    {
        DataContext = _settings;
        InitializeComponent();
        _timer.Tick += OnTick;
        ClipperService.StateChanged += OnStateChanged;
        ClipperService.ClipSaved += OnClipSaved;
        Closed += OnPanelClosed;
        UpdateStatus();
    }

    private void OnPanelClosed(object? sender, EventArgs e)
    {
        Closed -= OnPanelClosed;
        ClipperService.StateChanged -= OnStateChanged;
        ClipperService.ClipSaved -= OnClipSaved;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _closing.Cancel();
        _closing.Dispose();
        CloseCutter();
        StopShortcut();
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
        string? shortcut = _settings.ClipperShortcut is { IsSet: true } chosen ? chosen.Describe() : null;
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
        ShortcutText.Text = IsRecordingShortcut ? Strings.Ui_Clipper_PressKeys : _settings.ClipperShortcut.Describe();
        ShortcutRow.Tag = _shortcutProblem ?? Strings.Ui_Clipper_ShortcutHint;
    }

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClipperEnabled = true;
        await RunAsync(ClipperService.ToggleRecordingAsync);
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _saving = true;
        await RunAsync(ClipperService.SaveClipAsync);
        _saving = false;
        UpdateStatus();
    }

    private async Task<SavedClipInfo?> RunAsync(Func<Task<ClipperResult>> work)
    {
        _busy = true;
        ShowFeedback(null);
        UpdateStatus();
        ClipperResult result = default;
        try
        {
            result = await work();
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

    private void ShortcutBox_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _shortcutProblem = null;
        IsRecordingShortcut = true;
        MenuContainer.SuspendClipperHotkey(true);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxGlobalHotkey.PausePlasmaShortcuts(true);
        Keyboard.Focus(ShortcutBox);
        UpdateStatus();
    }

    private void ShortcutBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (!IsRecordingShortcut)
            return;
        e.Handled = true;
        Key key = ShortcutInput.KeyOf(e);
        if (ShortcutInput.IsModifier(key))
            return;
        if (key != Key.Escape)
        {
            OverlayShortcut shortcut = ShortcutInput.Combine(key);
            _shortcutProblem = ShortcutInput.Problem(shortcut);
            if (
                _shortcutProblem == null
                && Voidstrap.Utility.Platform.UsesLinuxHost
                && Voidstrap.Platform.Linux.LinuxGlobalHotkey.FindPlasmaOwner(shortcut.Modifiers, shortcut.Key) is { } plasmaOwner
            )
                _shortcutProblem = string.Format(Strings.Ui_Keybindings_AssignedHint, shortcut.Describe(), plasmaOwner);
            if (_shortcutProblem == null && !MenuContainer.TryShortcut(shortcut))
                _shortcutProblem = string.Format(Strings.Ui_Keybindings_UnavailableHint, shortcut.Describe());
            if (_shortcutProblem != null)
            {
                UpdateStatus();
                return;
            }
            _settings.ClipperShortcut = shortcut;
        }
        StopShortcut();
    }

    private void ShortcutBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => StopShortcut();

    private void StopShortcut()
    {
        if (!IsRecordingShortcut)
            return;
        IsRecordingShortcut = false;
        _shortcutProblem = null;
        MenuContainer.SuspendClipperHotkey(false);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxGlobalHotkey.PausePlasmaShortcuts(false);
        UpdateStatus();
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
