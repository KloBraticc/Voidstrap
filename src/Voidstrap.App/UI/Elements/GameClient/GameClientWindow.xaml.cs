using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Settings;
using Voidstrap.UI.Elements.Settings.Pages;

namespace Voidstrap.UI.Elements.GameClient;

public partial class GameClientWindow : WpfUiWindow
{
    private const string PlayTabKey = nameof(Strings.Ui_Home_Play);

    private readonly Dictionary<Type, Page> _pages = new();
    private readonly List<Button> _tabButtons = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private bool _closed;
    private string? _headshotUrl;

    public GameClientWindow()
    {
        InitializeComponent();
        ApplyAccent();
        ApplyPalette();
        ApplyScale();
        ApplyTooltipFade();
        BuildTabs();
        NavigationSoundSuppressor.Attach(PageFrame);
        Loaded += GameClientWindow_Loaded;
        Closed += GameClientWindow_Closed;
        Activated += GameClientWindow_ActiveChanged;
        Deactivated += GameClientWindow_ActiveChanged;
        StateChanged += GameClientWindow_StateChanged;
        IsVisibleChanged += GameClientWindow_IsVisibleChanged;
        PreviewKeyDown += GameClientWindow_PreviewKeyDown;
        SavedAccounts.Changed += OnSavedAccountsChanged;
        AppNotifications.Changed += OnNotificationsChanged;
        LocalizedStrings.Instance.PropertyChanged += OnLocalizedStringsChanged;
    }

    private bool ReducedMotion =>
        App.Settings.Prop.GameClientReducedMotion || Wpf.Ui.Animations.RenderReady.ReducedMotion || LinuxUiPerformance.ReducedMotion;

    private CancellationToken LifetimeToken => _lifetimeCts.Token;

    private void GameClientWindow_Loaded(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "GameClientWindow::Loaded";
        Loaded -= GameClientWindow_Loaded;
        App.Logger.WriteLine(LOG_IDENT, "The Game Client window is open");
        ApplyAccount();
        _ = RefreshAccountAsync();
        UpdateNotificationsDot();
        StartPlayCard();
        StartNowPlaying();
        _ = InitializeSceneAsync();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(StartGuides));
    }

    private void ApplyAccent()
    {
        Color accent = SystemAccent.Get();
        if (accent.A == 0)
            accent = Color.FromRgb(0x2B, 0x4B, 0xFF);
        accent.A = 0xFF;
        SetBrush("GcAccentBrush", accent);
        SetBrush("GcAccentHoverBrush", Scale(accent, 0.87));
        SetBrush("GcAccentPressedBrush", Lighten(accent, 0.06));
        double luminance = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255.0;
        SetBrush("GcOnAccentBrush", luminance > 0.6 ? Color.FromRgb(0x11, 0x17, 0x1C) : Colors.White);
        GlowTopStop.Color = Color.FromArgb(0x55, accent.R, accent.G, accent.B);
        GlowBottomStop.Color = Color.FromArgb(0x44, accent.R, accent.G, accent.B);
        FallbackStopA.Color = Color.FromArgb(0xFF, (byte)(accent.R / 4), (byte)(accent.G / 4), (byte)(accent.B / 3));
    }

    private void ApplyPalette()
    {
        bool light = App.Settings.Prop.Theme2.GetFinal() == Theme.Light;
        byte cardAlpha = App.Settings.Prop.GameClientCardStyle == GameClientCardStyle.Solid ? (byte)0xFF : (byte)0xCC;
        if (light)
        {
            SetBrush("GcPageBrush", Color.FromRgb(0xEE, 0xF1, 0xF6));
            SetBrush("GcElevatedBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush("GcCardBrush", Color.FromArgb(cardAlpha, 0xFF, 0xFF, 0xFF));
            SetBrush("GcBorderBrush", Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            SetBrush("GcTextBrush", Color.FromRgb(0x1A, 0x1F, 0x2B));
            SetBrush("GcSecondaryBrush", Color.FromRgb(0x5D, 0x62, 0x70));
            SetBrush("GcHoverBrush", Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            PageSurface.Background = Frozen(Color.FromArgb(0xE6, 0xF7, 0xF8, 0xFA));
        }
        else
        {
            SetBrush("GcPageBrush", Color.FromRgb(0x11, 0x17, 0x1C));
            SetBrush("GcElevatedBrush", Color.FromRgb(0x15, 0x1C, 0x22));
            SetBrush("GcCardBrush", Color.FromArgb(cardAlpha, 0x1A, 0x22, 0x29));
            SetBrush("GcBorderBrush", Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            SetBrush("GcTextBrush", Color.FromRgb(0xD5, 0xDB, 0xFF));
            SetBrush("GcSecondaryBrush", Color.FromRgb(0x75, 0x78, 0x83));
            SetBrush("GcHoverBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            PageSurface.Background = Frozen(Color.FromArgb(0xE6, 0x11, 0x17, 0x1C));
        }
        Background = Frozen(light ? Color.FromRgb(0xEE, 0xF1, 0xF6) : Color.FromRgb(0x11, 0x17, 0x1C));
    }

    private void ApplyScale()
    {
        double scale = Math.Clamp(App.Settings.Prop.GameClientScale, 0.8, 1.25);
        OverlayScale.ScaleX = scale;
        OverlayScale.ScaleY = scale;
    }

    private void ApplyTooltipFade()
    {
        if (ReducedMotion)
        {
            Resources.Remove(typeof(System.Windows.Controls.ToolTip));
            return;
        }
        Style style = new(typeof(System.Windows.Controls.ToolTip), TryFindResource(typeof(System.Windows.Controls.ToolTip)) as Style);
        DoubleAnimation fade = new(0.0, 1.0, TimeSpan.FromMilliseconds(110));
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        Storyboard storyboard = new();
        storyboard.Children.Add(fade);
        EventTrigger trigger = new(System.Windows.Controls.ToolTip.OpenedEvent);
        trigger.Actions.Add(new BeginStoryboard { Storyboard = storyboard });
        style.Triggers.Add(trigger);
        Resources[typeof(System.Windows.Controls.ToolTip)] = style;
    }

    private void SetBrush(string key, Color color) => Resources[key] = Frozen(color);

    private static SolidColorBrush Frozen(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Color Scale(Color color, double factor) =>
        Color.FromRgb((byte)Math.Round(color.R * factor), (byte)Math.Round(color.G * factor), (byte)Math.Round(color.B * factor));

    private static Color Lighten(Color color, double amount) =>
        Color.FromRgb(
            (byte)Math.Round(color.R + (255 - color.R) * amount),
            (byte)Math.Round(color.G + (255 - color.G) * amount),
            (byte)Math.Round(color.B + (255 - color.B) * amount)
        );

    private void BuildTabs()
    {
        AddTab(PlayTabKey, null);
        foreach (SettingsPageEntry entry in SettingsPageCatalog.AllAvailablePages)
            AddTab(entry.NameKey, entry);
    }

    private void AddTab(string nameKey, SettingsPageEntry? entry)
    {
        TextBlock text = new();
        text.SetBinding(TextBlock.TextProperty, new Binding($"[{nameKey}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay });
        Button button = new()
        {
            Style = (Style)FindResource("GcTabButtonStyle"),
            Content = text,
            DataContext = entry,
            Tag = entry == null ? "Active" : null,
        };
        button.Click += TabButton_Click;
        _tabButtons.Add(button);
        TabsPanel.Children.Add(button);
    }

    private void TabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            ShowTab(button);
    }

    private void TabsScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabsScroll.ScrollToHorizontalOffset(TabsScroll.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    private void ShowTab(Button button)
    {
        const string LOG_IDENT = "GameClientWindow::ShowTab";
        CloseFlyouts();
        SettingsPageEntry? entry = button.DataContext as SettingsPageEntry;
        Page? page = null;
        if (entry != null)
        {
            page = GetPage(entry.PageType);
            if (page == null)
                return;
        }
        foreach (Button tab in _tabButtons)
            tab.Tag = ReferenceEquals(tab, button) ? "Active" : null;
        button.BringIntoView();
        if (page == null)
        {
            PagePanel.Visibility = Visibility.Collapsed;
            PlayLayer.Visibility = Visibility.Visible;
            return;
        }
        App.Logger.WriteLine(LOG_IDENT, "Showing " + entry!.Key);
        if (!ReferenceEquals(PageFrame.Content, page))
            PageFrame.Navigate(page);
        PlayLayer.Visibility = Visibility.Collapsed;
        bool wasVisible = PagePanel.Visibility == Visibility.Visible;
        PagePanel.Visibility = Visibility.Visible;
        if (!wasVisible && !ReducedMotion)
            PagePanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void ShowTabFor(Type pageType)
    {
        Button? button = _tabButtons.FirstOrDefault(tab => tab.DataContext is SettingsPageEntry entry && entry.PageType == pageType);
        if (button != null)
            ShowTab(button);
    }

    private Page? GetPage(Type pageType)
    {
        const string LOG_IDENT = "GameClientWindow::GetPage";
        if (_pages.TryGetValue(pageType, out Page? cached))
            return cached;
        try
        {
            Page page = (Page)Activator.CreateInstance(pageType)!;
            _pages[pageType] = page;
            return page;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return null;
        }
    }

    private void GameClientWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (SettingsFlyout.IsVisible || NotificationsFlyout.IsVisible))
        {
            CloseFlyouts();
            e.Handled = true;
        }
        else if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
    }

    private void CloseFlyouts()
    {
        SettingsFlyout.Visibility = Visibility.Collapsed;
        NotificationsFlyout.Visibility = Visibility.Collapsed;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        bool open = SettingsFlyout.Visibility != Visibility.Visible;
        CloseFlyouts();
        if (!open)
            return;
        FlyoutReducedMotion.IsChecked = App.Settings.Prop.GameClientReducedMotion;
        SettingsFlyout.Visibility = Visibility.Visible;
    }

    private void FlyoutNative_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyouts();
        LauncherUi.SwitchTo(LauncherUiMode.Native);
    }

    private void FlyoutReducedMotion_Changed(object sender, RoutedEventArgs e)
    {
        bool value = FlyoutReducedMotion.IsChecked == true;
        if (App.Settings.Prop.GameClientReducedMotion == value)
            return;
        SetReducedMotion(value);
    }

    private void SetReducedMotion(bool value)
    {
        App.Settings.Prop.GameClientReducedMotion = value;
        App.Settings.SaveDeferred();
        ApplyTooltipFade();
        UpdateRenderingHook();
    }

    private void FlyoutAllSettings_Click(object sender, RoutedEventArgs e) => ShowTabFor(typeof(ChannelPage));

    private void NotificationsButton_Click(object sender, RoutedEventArgs e)
    {
        bool open = NotificationsFlyout.Visibility != Visibility.Visible;
        CloseFlyouts();
        if (!open)
            return;
        LoadNotifications();
        NotificationsFlyout.Visibility = Visibility.Visible;
    }

    private void LoadNotifications()
    {
        AppNotifications.Reload();
        List<AppNotification> items = AppNotifications.Items.ToList();
        NotificationsList.ItemsSource = items;
        NotificationsEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateNotificationsDot();
    }

    private void NotificationsMarkAll_Click(object sender, RoutedEventArgs e)
    {
        AppNotifications.MarkAllRead();
        LoadNotifications();
    }

    private void NotificationsClear_Click(object sender, RoutedEventArgs e)
    {
        AppNotifications.Clear();
        LoadNotifications();
    }

    private void OnNotificationsChanged() => Dispatcher.BeginInvoke(new Action(UpdateNotificationsDot));

    private void UpdateNotificationsDot()
    {
        if (_closed)
            return;
        NotificationsDot.Visibility = AppNotifications.UnreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e) => ShowTabFor(typeof(AccountsPage));

    private void ProfileCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ShowTabFor(typeof(AccountsPage));

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            LinuxWindowMode.ToggleFullscreen(this);
            UpdateFullscreenIcon(LinuxWindowMode.IsFullscreen(this));
            return;
        }
        WindowState = WindowState == System.Windows.WindowState.Maximized ? System.Windows.WindowState.Normal : System.Windows.WindowState.Maximized;
    }

    private void UpdateFullscreenIcon(bool fullscreen) =>
        FullscreenIcon.Symbol = fullscreen ? Wpf.Ui.Common.SymbolRegular.FullScreenMinimize24 : Wpf.Ui.Common.SymbolRegular.FullScreenMaximize24;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void OnSavedAccountsChanged() => Dispatcher.BeginInvoke(new Action(ApplyAccount));

    private async Task RefreshAccountAsync()
    {
        const string LOG_IDENT = "GameClientWindow::RefreshAccountAsync";
        try
        {
            await SavedAccounts.RefreshCurrentAsync(LifetimeToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The signed in account could not be refreshed: " + ex.Message);
        }
        if (!_closed)
            ApplyAccount();
    }

    private void ApplyAccount()
    {
        if (_closed)
            return;
        CurrentAccountInfo? current = SavedAccounts.Current;
        if (current == null)
        {
            Binding notSignedIn = new($"[{nameof(Strings.Accounts_NotSignedIn)}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay };
            TopProfileName.SetBinding(TextBlock.TextProperty, notSignedIn);
            ProfileCardName.SetBinding(TextBlock.TextProperty, notSignedIn);
            ProfileCardUser.Text = string.Empty;
        }
        else
        {
            string name = string.IsNullOrWhiteSpace(current.DisplayName) ? current.Username : current.DisplayName;
            BindingOperations.ClearBinding(TopProfileName, TextBlock.TextProperty);
            BindingOperations.ClearBinding(ProfileCardName, TextBlock.TextProperty);
            TopProfileName.Text = name;
            ProfileCardName.Text = name;
            ProfileCardUser.Text = "@" + current.Username;
        }
        _ = LoadHeadshotAsync(current?.AvatarUrl);
        QueueAvatarLoad(current?.UserId ?? 0);
    }

    private async Task LoadHeadshotAsync(string? url)
    {
        const string LOG_IDENT = "GameClientWindow::LoadHeadshotAsync";
        if (string.Equals(url, _headshotUrl, StringComparison.Ordinal))
            return;
        _headshotUrl = url;
        BitmapSource? image = null;
        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                image = await AppImage.LoadAsync(url, 96, LifetimeToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "The headshot could not be loaded: " + ex.Message);
            }
        }
        if (_closed || !string.Equals(url, _headshotUrl, StringComparison.Ordinal))
            return;
        TopProfileImage.ImageSource = image;
        ProfileCardImage.ImageSource = image;
    }

    private void OnLocalizedStringsChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(RefreshDynamicText));

    private void RefreshDynamicText()
    {
        if (_closed)
            return;
        UpdateSelectedGameText();
        UpdateStatsText();
        RefreshTourText();
    }

    private void GameClientWindow_ActiveChanged(object? sender, EventArgs e) => UpdateRenderingHook();

    private void GameClientWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateRenderingHook();

    private void GameClientWindow_StateChanged(object? sender, EventArgs e)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            UpdateFullscreenIcon(WindowState == System.Windows.WindowState.Maximized);
        UpdateRenderingHook();
    }

    private void GameClientWindow_Closed(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "GameClientWindow::Closed";
        if (_closed)
            return;
        _closed = true;
        Loaded -= GameClientWindow_Loaded;
        Closed -= GameClientWindow_Closed;
        Activated -= GameClientWindow_ActiveChanged;
        Deactivated -= GameClientWindow_ActiveChanged;
        StateChanged -= GameClientWindow_StateChanged;
        IsVisibleChanged -= GameClientWindow_IsVisibleChanged;
        PreviewKeyDown -= GameClientWindow_PreviewKeyDown;
        SavedAccounts.Changed -= OnSavedAccountsChanged;
        AppNotifications.Changed -= OnNotificationsChanged;
        LocalizedStrings.Instance.PropertyChanged -= OnLocalizedStringsChanged;
        foreach (Button tab in _tabButtons)
            tab.Click -= TabButton_Click;
        _tabButtons.Clear();
        StopPlayCard();
        StopNowPlaying();
        StopGuides();
        DisposeScene();
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
        NavigationSoundSuppressor.Detach(PageFrame);
        foreach (Page page in _pages.Values)
        {
            if (page is NewsPage news)
                news.Release();
            else if (page is AccountsPage accounts)
                accounts.Release();
        }
        _pages.Clear();
        PageFrame.Content = null;
        App.Logger.WriteLine(LOG_IDENT, "The Game Client window closed");
        if (!LauncherUi.ReopenPending && !LaunchHandler.PortableSessionActive)
            App.SoftTerminate();
    }
}
