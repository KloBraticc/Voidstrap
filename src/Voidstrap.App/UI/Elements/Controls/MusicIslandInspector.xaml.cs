using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Voidstrap.Enums;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Persistable;
using Voidstrap.Resources;

namespace Voidstrap.UI.Elements.Controls;

public partial class MusicIslandInspector : UserControl
{
    private const int PersistDelayMilliseconds = 300;

    private readonly DispatcherTimer _persistTimer;

    private DispatcherOperation? _applyOperation;
    private bool _pendingVisualApply;
    private bool _pendingStructuralApply;
    private bool _persistPending;
    private bool _ready;
    private bool _loading;

    public event EventHandler? SettingsChanged;

    public MusicIslandInspector()
    {
        InitializeComponent();
        _persistTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(PersistDelayMilliseconds),
        };
        _persistTimer.Tick += OnPersistTimerTick;
        Unloaded += OnUnloaded;
        ButtonSideCombo.ItemsSource = new[] { Strings.Ui_MusicIsland_ButtonRight, Strings.Ui_MusicIsland_ButtonLeft };
        TimeDisplayCombo.ItemsSource = new[]
        {
            Strings.Ui_MusicIsland_TimeOff,
            Strings.Ui_MusicIsland_TimeElapsed,
            Strings.Ui_MusicIsland_TimeRemaining,
            Strings.Ui_MusicIsland_TimeBoth,
        };
        SeekStepCombo.ItemsSource = MusicIslandSettings.SeekSteps;
        VolumeStepCombo.ItemsSource = MusicIslandSettings.VolumeSteps;
    }

    public void Initialize()
    {
        _ready = true;
        RefreshFromSettings();
    }

    public void RefreshFromSettings()
    {
        if (!_ready)
            return;
        _loading = true;
        try
        {
            AppSettings prop = App.Settings.Prop;
            MusicIslandSettings music = prop.MusicIsland;
            MusicEnabledToggle.IsChecked = prop.MusicIslandOverlay;
            InteractiveToggle.IsChecked = prop.MusicIslandInteractive;
            OutsideShortcutsToggle.IsChecked = prop.AllowMusicIslandShortcutsOutsideGame;
            BorderToggle.IsChecked = music.Border;
            CapsuleStyle.IsChecked = music.Style == MusicIslandStyle.Capsule;
            NotchStyle.IsChecked = music.Style == MusicIslandStyle.Notch;
            ScaleSlider.Value = music.Scale;
            WidthSlider.Value = music.Width;
            OpacitySlider.Value = music.Opacity;
            ButtonSideCombo.SelectedIndex = (int)music.ButtonSide;
            HorizontalSlider.Value = music.Horizontal;
            VerticalSlider.Value = music.Vertical;
            EdgeSpacingSlider.Value = music.EdgeSpacing;
            ArtworkToggle.IsChecked = music.ShowArtwork;
            ArtistToggle.IsChecked = music.ShowArtist;
            MeterToggle.IsChecked = music.ShowMeter;
            TimeDisplayCombo.SelectedIndex = (int)music.TimeDisplay;
            ProgressToggle.IsChecked = music.ShowProgress;
            VolumeToggle.IsChecked = music.ShowVolume;
            MusicButtonToggle.IsChecked = music.ShowMusicButton;
            ShowWhenPausedToggle.IsChecked = music.ShowWhenPaused;
            HoverExpandToggle.IsChecked = music.HoverExpand;
            AnimationsToggle.IsChecked = music.Animations;
            CollapseDelaySlider.Value = music.CollapseDelay;
            ReturnOnTrackChangeToggle.IsChecked = music.ReturnOnTrackChange;
            SeekStepCombo.SelectedItem = music.SeekStep;
            VolumeStepCombo.SelectedItem = music.VolumeStep;
            ShowFeedbackToggle.IsChecked = music.ShowFeedback;
            FeedbackSecondsSlider.Value = music.FeedbackSeconds;
            FeedbackVolumeToggle.IsChecked = music.FeedbackVolume;
            FeedbackTransportToggle.IsChecked = music.FeedbackTransport;
            FeedbackSeekToggle.IsChecked = music.FeedbackSeek;
            UpdateStyleFields();
            UpdateValueLabels();
        }
        finally
        {
            _loading = false;
        }
    }

    public void CompletePendingChanges()
    {
        if (_applyOperation is { Status: DispatcherOperationStatus.Pending } operation)
            operation.Abort();
        if (_pendingVisualApply || _pendingStructuralApply)
            FlushApply();
        PersistNow();
    }

    private void Control_Changed(object sender, RoutedEventArgs e)
    {
        if (!ApplyFromControls())
            return;
        if (ReferenceEquals(sender, MusicEnabledToggle) || ReferenceEquals(sender, InteractiveToggle))
            QueueApply(visual: false, structural: true);
        else if (ReferenceEquals(sender, OutsideShortcutsToggle))
            QueuePersistence();
        else
            QueueApply(visual: true, structural: false);
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ApplyFromControls())
            QueueApply(visual: true, structural: false);
    }

    private void Combo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ApplyFromControls())
            QueueApply(visual: true, structural: false);
    }

    private void Style_Checked(object sender, RoutedEventArgs e)
    {
        UpdateStyleFields();
        if (ApplyFromControls())
            QueueApply(visual: true, structural: false);
    }

    private void UpdateStyleFields()
    {
        Visibility visibility = NotchStyle.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        VerticalRow.Visibility = visibility;
        EdgeSpacingRow.Visibility = visibility;
    }

    private void ResetPosition_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        try
        {
            HorizontalSlider.Value = 50;
            VerticalSlider.Value = 0;
            EdgeSpacingSlider.Value = 8;
        }
        finally
        {
            _loading = false;
        }
        if (ApplyFromControls())
            QueueApply(visual: true, structural: false);
    }

    private bool ApplyFromControls()
    {
        if (!_ready || _loading)
            return false;

        AppSettings prop = App.Settings.Prop;
        MusicIslandSettings music = prop.MusicIsland;
        prop.MusicIslandOverlay = MusicEnabledToggle.IsChecked == true;
        prop.MusicIslandInteractive = InteractiveToggle.IsChecked == true;
        prop.AllowMusicIslandShortcutsOutsideGame = OutsideShortcutsToggle.IsChecked == true;
        music.Border = BorderToggle.IsChecked == true;
        music.Style = NotchStyle.IsChecked == true ? MusicIslandStyle.Notch : MusicIslandStyle.Capsule;
        music.Scale = (int)Math.Round(ScaleSlider.Value);
        music.Width = (int)Math.Round(WidthSlider.Value);
        music.Opacity = (int)Math.Round(OpacitySlider.Value);
        if (ButtonSideCombo.SelectedIndex is >= 0 and <= 1)
            music.ButtonSide = (MusicIslandButtonSide)ButtonSideCombo.SelectedIndex;
        music.Horizontal = (int)Math.Round(HorizontalSlider.Value);
        music.Vertical = (int)Math.Round(VerticalSlider.Value);
        music.EdgeSpacing = (int)Math.Round(EdgeSpacingSlider.Value);
        music.ShowArtwork = ArtworkToggle.IsChecked == true;
        music.ShowArtist = ArtistToggle.IsChecked == true;
        music.ShowMeter = MeterToggle.IsChecked == true;
        if (TimeDisplayCombo.SelectedIndex is >= 0 and <= 3)
            music.TimeDisplay = (MusicIslandTimeDisplay)TimeDisplayCombo.SelectedIndex;
        music.ShowProgress = ProgressToggle.IsChecked == true;
        music.ShowVolume = VolumeToggle.IsChecked == true;
        music.ShowMusicButton = MusicButtonToggle.IsChecked == true;
        music.ShowWhenPaused = ShowWhenPausedToggle.IsChecked == true;
        music.HoverExpand = HoverExpandToggle.IsChecked == true;
        music.Animations = AnimationsToggle.IsChecked == true;
        music.CollapseDelay = (int)Math.Round(CollapseDelaySlider.Value);
        music.ReturnOnTrackChange = ReturnOnTrackChangeToggle.IsChecked == true;
        if (SeekStepCombo.SelectedItem is int seekStep)
            music.SeekStep = seekStep;
        if (VolumeStepCombo.SelectedItem is int volumeStep)
            music.VolumeStep = volumeStep;
        music.ShowFeedback = ShowFeedbackToggle.IsChecked == true;
        music.FeedbackSeconds = (int)Math.Round(FeedbackSecondsSlider.Value);
        music.FeedbackVolume = FeedbackVolumeToggle.IsChecked == true;
        music.FeedbackTransport = FeedbackTransportToggle.IsChecked == true;
        music.FeedbackSeek = FeedbackSeekToggle.IsChecked == true;
        music.Normalize();

        _loading = true;
        try
        {
            ScaleSlider.Value = music.Scale;
            WidthSlider.Value = music.Width;
            OpacitySlider.Value = music.Opacity;
            HorizontalSlider.Value = music.Horizontal;
            VerticalSlider.Value = music.Vertical;
            EdgeSpacingSlider.Value = music.EdgeSpacing;
            FeedbackSecondsSlider.Value = music.FeedbackSeconds;
            UpdateValueLabels();
        }
        finally
        {
            _loading = false;
        }
        return true;
    }

    private void QueueApply(bool visual, bool structural)
    {
        _pendingVisualApply |= visual;
        _pendingStructuralApply |= structural;
        if (_applyOperation != null)
            return;
        _applyOperation = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(FlushApply));
    }

    private void FlushApply()
    {
        _applyOperation = null;
        if (!_ready)
            return;
        bool visual = _pendingVisualApply;
        bool structural = _pendingStructuralApply;
        _pendingVisualApply = false;
        _pendingStructuralApply = false;
        if (structural)
            MusicIslandOverlayWindow.Reconcile();
        else if (visual)
            MusicIslandOverlayWindow.ApplyVisualSettings();
        if (!visual && !structural)
            return;
        QueuePersistence();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void QueuePersistence()
    {
        _persistPending = true;
        _persistTimer.Stop();
        _persistTimer.Start();
    }

    private void OnPersistTimerTick(object? sender, EventArgs e) => PersistNow();

    private void PersistNow()
    {
        _persistTimer.Stop();
        if (!_persistPending)
            return;
        _persistPending = false;
        App.Settings.SaveDeferred();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _persistTimer.Stop();
        PersistNow();
    }

    private void UpdateValueLabels()
    {
        CultureInfo culture = CultureInfo.InvariantCulture;
        ScaleValueText.Text = Percent((int)Math.Round(ScaleSlider.Value));
        WidthValueText.Text = ((int)Math.Round(WidthSlider.Value)).ToString(culture);
        OpacityValueText.Text = Percent((int)Math.Round(OpacitySlider.Value));
        HorizontalValueText.Text = Percent((int)Math.Round(HorizontalSlider.Value));
        VerticalValueText.Text = Percent((int)Math.Round(VerticalSlider.Value));
        EdgeSpacingValueText.Text = ((int)Math.Round(EdgeSpacingSlider.Value)).ToString(culture);
        CollapseDelayValueText.Text = ((int)Math.Round(CollapseDelaySlider.Value)).ToString(culture) + " ms";
        FeedbackSecondsValueText.Text = ((int)Math.Round(FeedbackSecondsSlider.Value)).ToString(culture) + " s";
    }

    private static string Percent(int value) =>
        string.Format(CultureInfo.CurrentUICulture, Strings.Ui_MusicIsland_PercentFormat, value);
}
