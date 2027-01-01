using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls;

public partial class NotificationSettingsPanel : UserControl
{
    private static readonly string[] MotionNames = { "Slide in from the edge", "Fade in and out", "Pop", "None" };
    private Action? _sendTest;
    private NotificationAppearance _appearance = new();

    private bool _ready;
    private bool _loading;
    private bool _closed;
    private bool _presentingRefreshQueued;

    public event EventHandler? AppearanceChanged;

    public NotificationSettingsPanel()
    {
        InitializeComponent();
        foreach (string name in MotionNames)
        {
            MotionBox.Items.Add(name);
            IntroBox.Items.Add(name);
            OutroBox.Items.Add(name);
        }
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void Initialize(Action? sendTest)
    {
        _sendTest = sendTest;
        SendTestButton.IsEnabled = sendTest != null;
        _ready = true;
        RefreshFromSettings();
    }

    public void RefreshFromSettings()
    {
        if (!_ready || _closed)
            return;
        _appearance = NotificationStyle.Current.Copy();
        LoadControls();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_closed)
            return;
        _closed = false;
        RefreshFromSettings();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => _closed = true;

    private void LoadControls()
    {
        if (!_ready)
            return;
        _loading = true;
        AppNotificationsToggle.IsChecked = App.Settings.Prop.VoidNotify;
        UpdatesToggle.IsChecked = App.Settings.Prop.NotifyUpdates;
        RobloxToggle.IsChecked = App.Settings.Prop.NotifyRoblox;
        RecoveryToggle.IsChecked = App.Settings.Prop.NotifyRecovery;
        ErrorsToggle.IsChecked = App.Settings.Prop.NotifyErrors;
        GameJoinsToggle.IsChecked = App.Settings.Prop.NotifyGameJoins;
        ScreenshotToggle.IsChecked = App.Settings.Prop.ScreenshotNotifications;
        NotificationCategoriesPanel.IsEnabled = App.Settings.Prop.VoidNotify;
        CornerLayout.IsChecked = _appearance.Layout == NotificationLayout.Corner;
        FloatingLayout.IsChecked = _appearance.Layout == NotificationLayout.Floating;
        HorizontalSlider.Value = _appearance.SafeHorizontal;
        VerticalSlider.Value = _appearance.SafeVertical;
        CornerSlider.Value = _appearance.SafeCornerRadius;
        SpacingSlider.Value =
            double.IsFinite(_appearance.EdgeSpacing) && _appearance.EdgeSpacing > 0
                ? Math.Clamp(_appearance.EdgeSpacing, 4, 48)
                : NotificationAppearance.FloatingGap;
        WidthSlider.Value = _appearance.SafeCardWidth;
        IntroSpeed.Value = _appearance.SafeIntroMilliseconds;
        OutroSpeed.Value = _appearance.SafeOutroMilliseconds;
        IntroBox.SelectedIndex = (int)_appearance.Intro;
        OutroBox.SelectedIndex = (int)_appearance.Outro;
        SizeSlider.Value = Math.Round(_appearance.SafeScale * 100);
        TextSizeSlider.Value = Math.Round(_appearance.SafeTextScale * 100);
        OpacitySlider.Value = Math.Round(_appearance.SafeBackgroundOpacity * 100);
        SecondsSlider.Value = _appearance.SafeSecondsOnScreen;
        MotionBox.SelectedIndex = _appearance.Intro == _appearance.Outro ? (int)_appearance.Intro : -1;
        HeaderOff.IsChecked = _appearance.Header == NotificationHeader.Off;
        HeaderServer.IsChecked = _appearance.Header == NotificationHeader.Server;
        HeaderFriends.IsChecked = _appearance.Header == NotificationHeader.Friends;
        HeaderBoth.IsChecked = _appearance.Header == NotificationHeader.Both;
        PauseToggle.IsChecked = _appearance.PauseWhileHovered;
        CloseToggle.IsChecked = _appearance.CloseButtonOnHover;
        ServerToggle.IsChecked = App.Settings.Prop.ServerDetailsInOverlay;
        FriendsToggle.IsChecked = App.Settings.Prop.NotifyFriends;
        BadgesToggle.IsChecked = App.Settings.Prop.NotifyBadges;
        ShortcutToggle.IsChecked = App.Settings.Prop.NotifyShortcutEveryGame;
        _loading = false;
        UpdateValueTexts();
    }

    private void Commit(bool updateAllValues = true)
    {
        if (!_ready || _loading || _closed)
            return;
        _appearance.PositionMigrated = true;
        App.Settings.Prop.NotificationAppearance = _appearance.Copy();
        App.Settings.SaveDeferred();
        if (updateAllValues)
            UpdateValueTexts();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
        QueuePresentingRefresh();
    }

    private void QueuePresentingRefresh()
    {
        if (_presentingRefreshQueued)
            return;
        _presentingRefreshQueued = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                _presentingRefreshQueued = false;
                if (!_closed)
                    Voidstrap.UI.Elements.Overlay.NotificationWindow.RefreshPresenting();
            })
        );
    }

    private void Layout_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        _appearance.Layout = FloatingLayout.IsChecked == true ? NotificationLayout.Floating : NotificationLayout.Corner;
        Commit();
    }

    private void Header_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading || sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse(tag, out NotificationHeader header))
            return;
        _appearance.Header = header;
        Commit();
    }

    private void Motion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        _loading = true;
        if (ReferenceEquals(sender, MotionBox))
        {
            if (MotionBox.SelectedIndex < 0)
            {
                _loading = false;
                return;
            }
            _appearance.Intro = _appearance.Outro = (NotificationMotion)MotionBox.SelectedIndex;
            IntroBox.SelectedIndex = OutroBox.SelectedIndex = MotionBox.SelectedIndex;
        }
        else
        {
            if (IntroBox.SelectedIndex >= 0)
                _appearance.Intro = (NotificationMotion)IntroBox.SelectedIndex;
            if (OutroBox.SelectedIndex >= 0)
                _appearance.Outro = (NotificationMotion)OutroBox.SelectedIndex;
            MotionBox.SelectedIndex = _appearance.Intro == _appearance.Outro ? (int)_appearance.Intro : -1;
        }
        _loading = false;
        Commit();
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _loading)
            return;
        if (ReferenceEquals(sender, HorizontalSlider))
            _appearance.Horizontal = HorizontalSlider.Value;
        else if (ReferenceEquals(sender, VerticalSlider))
            _appearance.Vertical = VerticalSlider.Value;
        else if (ReferenceEquals(sender, CornerSlider))
            _appearance.CornerRadius = CornerSlider.Value;
        else if (ReferenceEquals(sender, SpacingSlider))
            _appearance.EdgeSpacing = SpacingSlider.Value;
        else if (ReferenceEquals(sender, WidthSlider))
            _appearance.Width = WidthSlider.Value;
        else if (ReferenceEquals(sender, IntroSpeed))
            _appearance.IntroMilliseconds = (int)IntroSpeed.Value;
        else if (ReferenceEquals(sender, OutroSpeed))
            _appearance.OutroMilliseconds = (int)OutroSpeed.Value;
        else if (ReferenceEquals(sender, SizeSlider))
            _appearance.Size = SizeSlider.Value;
        else if (ReferenceEquals(sender, TextSizeSlider))
            _appearance.TextSize = TextSizeSlider.Value;
        else if (ReferenceEquals(sender, OpacitySlider))
            _appearance.BackgroundOpacity = OpacitySlider.Value / 100;
        else if (ReferenceEquals(sender, SecondsSlider))
            _appearance.SecondsOnScreen = SecondsSlider.Value;
        else
            return;
        Commit(false);
        UpdateSliderValueText(sender);
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading)
            return;
        _appearance.PauseWhileHovered = PauseToggle.IsChecked == true;
        _appearance.CloseButtonOnHover = CloseToggle.IsChecked == true;
        App.Settings.Prop.ServerDetailsInOverlay = ServerToggle.IsChecked == true;
        App.Settings.Prop.NotifyFriends = FriendsToggle.IsChecked == true;
        App.Settings.Prop.NotifyBadges = BadgesToggle.IsChecked == true;
        App.Settings.Prop.NotifyShortcutEveryGame = ShortcutToggle.IsChecked == true;
        Commit();
    }

    private void DeliveryToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading || sender is not ToggleButton toggle)
            return;
        bool enabled = toggle.IsChecked == true;
        if (ReferenceEquals(toggle, AppNotificationsToggle))
            App.Settings.Prop.VoidNotify = NotificationCategoriesPanel.IsEnabled = enabled;
        else if (ReferenceEquals(toggle, UpdatesToggle))
            App.Settings.Prop.NotifyUpdates = enabled;
        else if (ReferenceEquals(toggle, RobloxToggle))
            App.Settings.Prop.NotifyRoblox = enabled;
        else if (ReferenceEquals(toggle, RecoveryToggle))
            App.Settings.Prop.NotifyRecovery = enabled;
        else if (ReferenceEquals(toggle, ErrorsToggle))
            App.Settings.Prop.NotifyErrors = enabled;
        else if (ReferenceEquals(toggle, GameJoinsToggle))
            App.Settings.Prop.NotifyGameJoins = enabled;
        else if (ReferenceEquals(toggle, ScreenshotToggle))
            App.Settings.Prop.ScreenshotNotifications = enabled;
        else
            return;
        App.Settings.SaveDeferred();
    }

    private void SendTest_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "NotificationSettingsPanel::SendTest";
        try
        {
            _sendTest?.Invoke();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The test notification could not be sent: " + ex.Message);
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        _appearance = new NotificationAppearance { PositionMigrated = true };
        App.Settings.Prop.ServerDetailsInOverlay = true;
        App.Settings.Prop.NotifyFriends = false;
        App.Settings.Prop.NotifyBadges = true;
        App.Settings.Prop.NotifyShortcutEveryGame = false;
        LoadControls();
        Commit(false);
    }

    private void UpdateValueTexts()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        HorizontalText.Text = _appearance.SafeHorizontal.ToString("0", culture) + "%";
        VerticalText.Text = _appearance.SafeVertical.ToString("0", culture) + "%";
        CornerText.Text = _appearance.SafeCornerRadius.ToString("0", culture) + " px";
        SizeText.Text = (_appearance.SafeScale * 100).ToString("0", culture) + "%";
        TextSizeText.Text = (_appearance.SafeTextScale * 100).ToString("0", culture) + "%";
        OpacityText.Text = Math.Round(_appearance.SafeBackgroundOpacity * 100).ToString(culture) + "%";
        SecondsText.Text = _appearance.SafeSecondsOnScreen.ToString("0", culture) + " s";
        SpacingText.Text = SpacingSlider.Value.ToString("0", culture) + " px";
        WidthText.Text = _appearance.SafeCardWidth.ToString("0", culture) + " px";
        IntroSpeedText.Text = _appearance.SafeIntroMilliseconds.ToString(culture) + " ms";
        OutroSpeedText.Text = _appearance.SafeOutroMilliseconds.ToString(culture) + " ms";
        SpacingSlider.IsEnabled = _appearance.Layout == NotificationLayout.Floating;
        IntroSpeed.IsEnabled = _appearance.Intro != NotificationMotion.None;
        OutroSpeed.IsEnabled = _appearance.Outro != NotificationMotion.None;
    }

    private void UpdateSliderValueText(object sender)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (ReferenceEquals(sender, HorizontalSlider))
            HorizontalText.Text = _appearance.SafeHorizontal.ToString("0", culture) + "%";
        else if (ReferenceEquals(sender, VerticalSlider))
            VerticalText.Text = _appearance.SafeVertical.ToString("0", culture) + "%";
        else if (ReferenceEquals(sender, CornerSlider))
            CornerText.Text = _appearance.SafeCornerRadius.ToString("0", culture) + " px";
        else if (ReferenceEquals(sender, SizeSlider))
            SizeText.Text = (_appearance.SafeScale * 100).ToString("0", culture) + "%";
        else if (ReferenceEquals(sender, TextSizeSlider))
            TextSizeText.Text = (_appearance.SafeTextScale * 100).ToString("0", culture) + "%";
        else if (ReferenceEquals(sender, OpacitySlider))
            OpacityText.Text = Math.Round(_appearance.SafeBackgroundOpacity * 100).ToString(culture) + "%";
        else if (ReferenceEquals(sender, SecondsSlider))
            SecondsText.Text = _appearance.SafeSecondsOnScreen.ToString("0", culture) + " s";
        else if (ReferenceEquals(sender, SpacingSlider))
            SpacingText.Text = SpacingSlider.Value.ToString("0", culture) + " px";
        else if (ReferenceEquals(sender, WidthSlider))
            WidthText.Text = _appearance.SafeCardWidth.ToString("0", culture) + " px";
        else if (ReferenceEquals(sender, IntroSpeed))
            IntroSpeedText.Text = _appearance.SafeIntroMilliseconds.ToString(culture) + " ms";
        else if (ReferenceEquals(sender, OutroSpeed))
            OutroSpeedText.Text = _appearance.SafeOutroMilliseconds.ToString(culture) + " ms";
    }
}
