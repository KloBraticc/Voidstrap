using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Models.Persistable;

namespace Voidstrap.UI.Elements.Controls;

public partial class NotificationSettingsPanel : UserControl
{
    private const double PreviewScale = 0.5;
    private static readonly string[] MotionNames = { "Slide in from the edge", "Fade in and out", "Pop", "None" };
    private Action? _sendTest;
    private Func<ImageSource?>? _iconSource;
    private NotificationAppearance _appearance = new();

    private bool _ready;
    private bool _loading;
    private bool _closed;
    private bool _panelVisible;
    private bool _playedOnOpen;
    private bool _showPreview = true;
    private bool _showPositionPresets = true;
    private bool _presentingRefreshQueued;
    private int _playGeneration;
    private readonly DispatcherTimer _replay;
    private ImageSource? _shownIcon;

    public event EventHandler? AppearanceChanged;
    private static event Action<NotificationSettingsPanel>? SettingsChanged;

    public NotificationSettingsPanel()
    {
        InitializeComponent();
        Voidstrap.UI.CornerStyle.SetKeep(MockLayer, true);
        foreach (string name in MotionNames)
        {
            MotionBox.Items.Add(name);
            IntroBox.Items.Add(name);
            OutroBox.Items.Add(name);
        }
        _replay = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _replay.Tick += OnReplay;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibleChanged;
    }

    public void Initialize(
        Func<ImageSource?>? iconSource,
        ImageSource? gameIcon,
        Action? sendTest = null,
        bool showPreview = true,
        bool showPositionPresets = true
    )
    {
        _iconSource = iconSource;
        _sendTest = sendTest;
        SendTestButton.IsEnabled = sendTest != null;
        _showPreview = showPreview;
        _showPositionPresets = showPositionPresets;
        PreviewFrame.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
        PositionPresetsRow.Visibility = showPositionPresets ? Visibility.Visible : Visibility.Collapsed;
        _appearance = NotificationStyle.Current.Copy();
        if (showPreview)
            ApplyGameIcon(gameIcon);
        _ready = true;
        LoadControls();
    }

    public void RefreshFromSettings()
    {
        if (!_ready || _closed)
            return;
        _appearance = NotificationStyle.Current.Copy();
        LoadControls();
    }

    private void ApplyGameIcon(ImageSource? icon)
    {
        _shownIcon = icon;
        PreviewBackground.ImageSource = icon;
        Voidstrap.Utility.DynamicRenderSystem.SetPortableBrushImage(PreviewImageHost, icon);
        MockIcon.Source = icon;
        MockIcon.Visibility = icon == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SettingsChanged -= OnSettingsChanged;
        SettingsChanged += OnSettingsChanged;
        if (_closed)
        {
            _closed = false;
            if (_ready)
            {
                _appearance = NotificationStyle.Current.Copy();
                LoadControls();
            }
        }
        if (!_showPreview || !_ready)
            return;
        if (_playedOnOpen)
        {
            if (IsVisible && !Voidstrap.Utility.Platform.UsesLinuxHost)
                _ = PortableOverlay.RunAsync(this, PlayAsync);
            return;
        }
        _playedOnOpen = true;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            PlaceMock();
            RestMock();
            return;
        }
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                PlaceMock();
                _ = PortableOverlay.RunAsync(this, PlayAsync);
            })
        );
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _closed = true;
        _replay.Stop();
        _playGeneration++;
        RestMock();
        SettingsChanged -= OnSettingsChanged;
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_showPreview || _closed || !_ready)
            return;
        if (!IsVisible)
        {
            _replay.Stop();
            _playGeneration++;
            RestMock();
            return;
        }
        if (!_playedOnOpen)
            return;
        _appearance = NotificationStyle.Current.Copy();
        LoadControls();
        if (_iconSource != null)
        {
            ImageSource? icon = _iconSource();
            if (!ReferenceEquals(icon, _shownIcon))
                ApplyGameIcon(icon);
        }
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            _ = PortableOverlay.RunAsync(this, PlayAsync);
    }

    internal void SetPanelVisible(bool visible)
    {
        if (!_showPreview || _closed || _panelVisible == visible)
            return;
        _panelVisible = visible;
        if (!visible)
        {
            _replay.Stop();
            _playGeneration++;
            RestMock();
            return;
        }
        if (_ready)
        {
            _appearance = NotificationStyle.Current.Copy();
            LoadControls();
        }
    }

    private void OnReplay(object? sender, EventArgs e)
    {
        _replay.Stop();
        if (_showPreview && !_closed && IsVisible)
            _ = PortableOverlay.RunAsync(this, PlayAsync);
    }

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
        if (_showPositionPresets)
            UpdateSpots();
        _loading = false;
        UpdateValueTexts();
        if (_showPreview)
            ApplyPreview();
    }

    private void UpdateSpots()
    {
        bool loading = _loading;
        _loading = true;
        foreach (object child in PositionGrid.Children)
        {
            if (child is RadioButton { Tag: string tag } spot && TryParseSpot(tag, out double horizontal, out double vertical))
                spot.IsChecked =
                    Math.Abs(horizontal - _appearance.SafeHorizontal) < 0.5 && Math.Abs(vertical - _appearance.SafeVertical) < 0.5;
        }
        _loading = loading;
    }

    private static bool TryParseSpot(string tag, out double horizontal, out double vertical)
    {
        horizontal = vertical = 0;
        string[] parts = tag.Split(',');
        return parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out horizontal)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out vertical);
    }

    private void Position_Checked(object sender, RoutedEventArgs e)
    {
        if (
            !_ready
            || _loading
            || sender is not FrameworkElement { Tag: string tag }
            || !TryParseSpot(tag, out double horizontal, out double vertical)
        )
            return;
        _appearance.Horizontal = horizontal;
        _appearance.Vertical = vertical;
        _loading = true;
        HorizontalSlider.Value = horizontal;
        VerticalSlider.Value = vertical;
        _loading = false;
        Commit();
        if (_showPreview)
            _ = PortableOverlay.RunAsync(this, PlayAsync);
    }

    private void Commit(bool updateAllValues = true)
    {
        if (!_ready || _loading || _closed)
            return;
        _appearance.PositionMigrated = true;
        App.Settings.Prop.NotificationAppearance = _appearance.Copy();
        App.Settings.SaveDeferred();
        SettingsChanged?.Invoke(this);
        if (updateAllValues)
            UpdateValueTexts();
        if (_showPreview)
            ApplyPreview();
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
        if (_showPreview)
            _ = PortableOverlay.RunAsync(this, PlayAsync);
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
        if (_showPreview)
            _ = PortableOverlay.RunAsync(this, PlayAsync);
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
        if (_showPositionPresets && (ReferenceEquals(sender, HorizontalSlider) || ReferenceEquals(sender, VerticalSlider)))
            UpdateSpots();
        if (
            _showPreview
            && (
                ReferenceEquals(sender, HorizontalSlider)
                || ReferenceEquals(sender, VerticalSlider)
                || ReferenceEquals(sender, SpacingSlider)
                || ReferenceEquals(sender, IntroSpeed)
                || ReferenceEquals(sender, OutroSpeed)
            )
        )
        {
            _replay.Stop();
            _replay.Start();
        }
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
        if (!_ready || _loading)
            return;
        App.Settings.Prop.VoidNotify = AppNotificationsToggle.IsChecked == true;
        App.Settings.Prop.NotifyUpdates = UpdatesToggle.IsChecked == true;
        App.Settings.Prop.NotifyRoblox = RobloxToggle.IsChecked == true;
        App.Settings.Prop.NotifyRecovery = RecoveryToggle.IsChecked == true;
        App.Settings.Prop.NotifyErrors = ErrorsToggle.IsChecked == true;
        App.Settings.Prop.NotifyGameJoins = GameJoinsToggle.IsChecked == true;
        App.Settings.Prop.ScreenshotNotifications = ScreenshotToggle.IsChecked == true;
        NotificationCategoriesPanel.IsEnabled = App.Settings.Prop.VoidNotify;
        App.Settings.SaveDeferred();
        SettingsChanged?.Invoke(this);
    }

    private void OnSettingsChanged(NotificationSettingsPanel source)
    {
        if (ReferenceEquals(source, this) || _closed || !_ready)
            return;
        _appearance = NotificationStyle.Current.Copy();
        LoadControls();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SendTest_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _sendTest?.Invoke();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("NotificationSettingsPanel", "The test notification could not be sent: " + ex.Message);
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
        if (_showPreview && IsVisible)
            _ = PortableOverlay.RunAsync(this, PlayAsync);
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

    private void ApplyPreview()
    {
        if (_closed)
            return;
        MockCard.Width = _appearance.SafeCardWidth;
        double scale = _appearance.SafeScale;
        if (Math.Abs(scale - 1) < 0.001)
        {
            if (!ReferenceEquals(MockCard.LayoutTransform, Transform.Identity))
                MockCard.LayoutTransform = Transform.Identity;
        }
        else if (MockCard.LayoutTransform is not ScaleTransform mockScale || Math.Abs(mockScale.ScaleX - scale) >= 0.001)
        {
            MockCard.LayoutTransform = new ScaleTransform(scale, scale);
        }
        MockCard.CornerRadius = NotificationStyle.Corners(_appearance);
        MockCard.BorderThickness = NotificationStyle.Borders(_appearance);
        MockCard.Background = NotificationStyle.Background(this, _appearance);
        NotificationStyle.FillShadow(MockShadow, MockCard.CornerRadius, _appearance);
        double text = _appearance.SafeTextScale;
        MockHeaderText.FontSize = 11 * text;
        MockTitle.FontSize = 14 * text;
        MockText.FontSize = 12 * text;
        MockText.MaxHeight = 64 * text;
        MockHeader.Visibility = _appearance.ShowsHeader(false) ? Visibility.Visible : Visibility.Collapsed;
        MockHost.Padding = NotificationStyle.ShadowMargins(_appearance);
        PlaceMock();
    }

    private void PlaceMock()
    {
        double stageWidth = PreviewStage.ActualWidth;
        double stageHeight = PreviewStage.ActualHeight;
        if (stageWidth <= 0 || stageHeight <= 0)
            return;
        MockCard.InvalidateMeasure();
        MockLayer.InvalidateMeasure();
        MockHost.InvalidateMeasure();
        MockHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = MockHost.DesiredSize;
        Thickness pad = MockHost.Padding;
        double cardWidth = size.Width - (pad.Left + pad.Right) * PreviewScale;
        double cardHeight = size.Height - (pad.Top + pad.Bottom) * PreviewScale;
        Point spot = NotificationStyle.Place(
            _appearance,
            stageWidth,
            stageHeight,
            cardWidth,
            cardHeight,
            _appearance.SafeEdgeSpacing * PreviewScale
        );
        Canvas.SetLeft(MockHost, Math.Round(spot.X - pad.Left * PreviewScale));
        Canvas.SetTop(MockHost, Math.Round(spot.Y - pad.Top * PreviewScale));
    }

    private void PreviewClipHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RectangleGeometry clip = new(new Rect(e.NewSize), 8, 8);
        clip.Freeze();
        PreviewClipHost.Clip = clip;
    }

    private void PreviewStage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_ready)
            PlaceMock();
    }

    private void Preview_Click(object sender, MouseButtonEventArgs e)
    {
        _replay.Stop();
        _ = PortableOverlay.RunAsync(this, PlayAsync);
    }

    private async Task PlayAsync()
    {
        if (!_ready || _closed || !IsVisible)
            return;
        int generation = ++_playGeneration;
        try
        {
            Size travel = default;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed || generation != _playGeneration)
                    return;
                PlaceMock();
                MockCard.UpdateLayout();
                travel = MockHost.RenderSize;
                if (!PortableOverlay.Active)
                    MockLayer.CacheMode ??= new BitmapCache { SnapsToDevicePixels = true };
                NotificationStyle.PrepareIntro(MockLayer, MockTranslate, MockScale, _appearance, travel);
                NotificationStyle.Play(MockLayer, MockTranslate, MockScale, _appearance, travel, true);
            });
            await Task.Delay(NotificationStyle.Length(_appearance, true) + 1100);
            if (_closed || generation != _playGeneration)
                return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_closed && generation == _playGeneration)
                    NotificationStyle.Play(MockLayer, MockTranslate, MockScale, _appearance, travel, false);
            });
            await Task.Delay(NotificationStyle.Length(_appearance, false) + 450);
            if (_closed || generation != _playGeneration)
                return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed || generation != _playGeneration)
                    return;
                NotificationStyle.PrepareIntro(MockLayer, MockTranslate, MockScale, _appearance, travel);
                NotificationStyle.Play(MockLayer, MockTranslate, MockScale, _appearance, travel, true);
            });
            await Task.Delay(NotificationStyle.Length(_appearance, true) + 50);
            if (_closed || generation != _playGeneration)
                return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_closed && generation == _playGeneration)
                    RestMock();
            });
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("NotificationSettingsPanel", "The preview could not play: " + ex.Message);
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!_closed)
                        RestMock();
                });
        }
    }

    private void RestMock()
    {
        NotificationStyle.Stop(MockLayer, MockTranslate, MockScale);
        MockLayer.Opacity = 1;
        MockTranslate.X = 0;
        MockTranslate.Y = 0;
        MockScale.ScaleX = MockScale.ScaleY = 1;
        MockLayer.CacheMode = null;
    }
}
