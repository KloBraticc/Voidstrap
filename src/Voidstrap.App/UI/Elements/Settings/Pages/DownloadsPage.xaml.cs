using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class DownloadsPage : UiPage
{
    private readonly DownloadsViewModel _viewModel = DownloadsViewModel.Shared;

    private const double DetailPanelWidth = 300.0;

    private string _search = "";

    private readonly System.Predicate<object> _searchFilter;

    private const double PosterMinWidth = 190.0;

    public static readonly DependencyProperty ClassicColumnsProperty = DependencyProperty.Register(
        nameof(ClassicColumns),
        typeof(int),
        typeof(DownloadsPage),
        new PropertyMetadata(3)
    );

    public int ClassicColumns
    {
        get => (int)GetValue(ClassicColumnsProperty);
        set => SetValue(ClassicColumnsProperty, value);
    }

    public DownloadsPage()
    {
        _searchFilter = MatchesSearch;
        base.DataContext = _viewModel;
        InitializeComponent();
        Loaded += DownloadsPage_Loaded;
        Unloaded += DownloadsPage_Unloaded;
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyLayout(e.NewSize.Width);
    }

    private void ApplyLayout(double width)
    {
        if (double.IsNaN(width) || width <= 0.0)
            return;

        bool showDetail = Window.GetWindow(this) is MainWindow;
        DetailPanel.Visibility = showDetail ? Visibility.Visible : Visibility.Collapsed;
        DetailColumn.Width = new GridLength(showDetail ? DetailPanelWidth : 0.0);

        double cards = (showDetail ? width - DetailPanelWidth : width) - 40.0;
        int columns = System.Math.Max(1, (int)(cards / PosterMinWidth));
        if (columns != ClassicColumns)
            ClassicColumns = columns;
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _search = SearchBox.Text?.Trim() ?? "";
        ApplyFilters();
    }

    private int _filter;

    private void FilterTab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out int filter))
        {
            _filter = filter;
            ApplyFilters();
        }
    }

    private bool MatchesSearch(object item)
    {
        if (_search.Length == 0)
            return true;
        string title = item switch
        {
            DownloadsViewModel.DownloadItem download => download.Title + " " + download.Subtitle,
            DownloadsViewModel.ClientItem client => client.Title + " " + client.Description,
            DownloadsViewModel.VrItem vr => vr.Title + " " + vr.Subtitle + " SteamVR",
            _ => "",
        };
        return title.Contains(_search, System.StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilters()
    {
        if (RobloxItems == null || ClassicItems == null)
            return;
        int filter = _filter;
        RobloxSection.Visibility = filter == 0 || filter == 1 ? Visibility.Visible : Visibility.Collapsed;
        ClassicSection.Visibility = filter == 0 || filter == 2 ? Visibility.Visible : Visibility.Collapsed;
        VrSection.Visibility = _viewModel.HasVr && (filter == 0 || filter == 3) ? Visibility.Visible : Visibility.Collapsed;
        System.Predicate<object>? searchFilter = _search.Length == 0 ? null : _searchFilter;
        SetFilter(System.Windows.Data.CollectionViewSource.GetDefaultView(_viewModel.Items), searchFilter);
        SetFilter(System.Windows.Data.CollectionViewSource.GetDefaultView(_viewModel.ClientItems), searchFilter);
        SetFilter(System.Windows.Data.CollectionViewSource.GetDefaultView(_viewModel.VrItems), searchFilter);
    }

    private static void SetFilter(System.ComponentModel.ICollectionView view, System.Predicate<object>? filter)
    {
        if (!ReferenceEquals(view.Filter, filter))
        {
            view.Filter = filter;
        }
        else if (filter != null)
        {
            view.Refresh();
        }
    }

    private void DownloadsPage_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyLayout(ActualWidth);
        _viewModel.RefreshAll();
        ApplyFilters();
        if (_viewModel.SelectedItem == null && _viewModel.Items.Count > 0)
            _viewModel.SelectedItem = _viewModel.Items[0];
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        UpdateClientBackdrop();
        Dispatcher.BeginInvoke(new System.Action(PlayIntro), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private const int IntroCardMs = 460;

    private const int IntroStaggerMs = 85;

    private const double IntroCardRise = 48.0;

    private const int IntroStaggerSlots = 6;

    private void PlayIntro()
    {
        if (_onVersions)
            return;
        RiseIn(HeroText, 0, 22.0, 430);
        HeroCards.Opacity = 1;
        int count = HeroCardList.Items.Count;
        for (int i = 0; i < count; i++)
        {
            if (HeroCardList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement card)
                RiseIn(card, System.Math.Min(i, IntroStaggerSlots - 1) * IntroStaggerMs, IntroCardRise, IntroCardMs);
        }
        RiseIn(HeroMoreTile, System.Math.Min(count, IntroStaggerSlots - 1) * IntroStaggerMs, IntroCardRise, IntroCardMs);
    }

    private void SlideDetailIn()
    {
        TranslateTransform shift = new TranslateTransform(-48.0, 0);
        DetailPanel.RenderTransform = shift;
        CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        System.TimeSpan duration = System.TimeSpan.FromMilliseconds(440);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-48.0, 0.0, duration) { EasingFunction = ease });
        DetailPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
    }

    private static void RiseIn(FrameworkElement element, int delayMs, double distance, int durationMs)
    {
        TranslateTransform shift = new TranslateTransform(0, distance);
        element.RenderTransform = shift;
        element.Opacity = 0;
        CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        System.TimeSpan delay = System.TimeSpan.FromMilliseconds(delayMs);
        System.TimeSpan duration = System.TimeSpan.FromMilliseconds(durationMs);
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(distance, 0.0, duration) { BeginTime = delay, EasingFunction = ease });
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { BeginTime = delay, EasingFunction = ease });
    }

    private void Addon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Window.GetWindow(this) is MainWindow mainWindow)
            {
                if (sender is FrameworkElement { Tag: "swifttunnel" })
                    ExtensionPage.RequestedExtension = "swifttunnel";
                mainWindow.RootNavigation?.Navigate(typeof(ExtensionPage));
            }
        }
        catch { }
    }

    public static readonly DependencyProperty PageOffsetProperty = DependencyProperty.Register(
        nameof(PageOffset),
        typeof(double),
        typeof(DownloadsPage),
        new PropertyMetadata(0.0, OnPageOffsetChanged)
    );

    public double PageOffset
    {
        get => (double)GetValue(PageOffsetProperty);
        set => SetValue(PageOffsetProperty, value);
    }

    private static void OnPageOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DownloadsPage page)
            page.PageScroll.ScrollToVerticalOffset((double)e.NewValue);
    }

    private bool _onVersions;

    private void SnapTo(bool versions)
    {
        _onVersions = versions;
        UpdateClientBackdrop();
        double target = versions ? Hero.ActualHeight : 0.0;
        CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();
        BeginAnimation(PageOffsetProperty, new DoubleAnimation(PageScroll.VerticalOffset, target, System.TimeSpan.FromMilliseconds(520)) { EasingFunction = ease });
    }

    private void PageScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_onVersions && ListScroll.IsMouseOver)
            return;
        e.Handled = true;
        if (e.Delta < 0 && !_onVersions)
            SnapTo(true);
        else if (e.Delta > 0 && _onVersions)
            SnapTo(false);
    }

    private void ListScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0 && ListScroll.VerticalOffset <= 0.0)
        {
            e.Handled = true;
            SnapTo(false);
        }
    }

    private void HeroMore_Click(object sender, RoutedEventArgs e) => SnapTo(true);

    private const double HeroShiftRange = 18.0;

    private void Hero_MouseMove(object sender, MouseEventArgs e)
    {
        if (Hero.ActualWidth <= 0 || Hero.ActualHeight <= 0)
            return;
        Point p = e.GetPosition(Hero);
        double x = (0.5 - p.X / Hero.ActualWidth) * 2.0 * HeroShiftRange;
        double y = (0.5 - p.Y / Hero.ActualHeight) * 2.0 * HeroShiftRange;
        ShiftHero(x, y, 600);
    }

    private void Hero_MouseLeave(object sender, MouseEventArgs e) => ShiftHero(0.0, 0.0, 900);

    private void ShiftHero(double x, double y, int ms) => (Window.GetWindow(this) as MainWindow)?.ShiftClientBackdrop(x, y, ms);

    private void Hero_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_onVersions)
            PageScroll.ScrollToVerticalOffset(Hero.ActualHeight);
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DownloadsViewModel.SelectedItem))
            return;
        UpdateClientBackdrop();
        if (_onVersions)
            SlideDetailIn();
    }

    private void UpdateClientBackdrop()
    {
        ImageSource? image = _onVersions ? null : _viewModel.SelectedItem switch
        {
            DownloadsViewModel.DownloadItem d => d.IconImage,
            DownloadsViewModel.ClientItem c => c.IconImage,
            DownloadsViewModel.VrItem v => v.IconImage,
            _ => null,
        };
        (Window.GetWindow(this) as MainWindow)?.SetClientBackdrop(image);
    }

    private void DownloadsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        (Window.GetWindow(this) as MainWindow)?.SetClientBackdrop(null);
        SetFilter(System.Windows.Data.CollectionViewSource.GetDefaultView(_viewModel.Items), null);
        SetFilter(System.Windows.Data.CollectionViewSource.GetDefaultView(_viewModel.ClientItems), null);
        SetFilter(System.Windows.Data.CollectionViewSource.GetDefaultView(_viewModel.VrItems), null);
    }
    private const double HeroCardStep = 264;

    private void HeroCardScroll_ScrollChanged(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        HeroScrollLeft.Visibility = HeroCardScroll.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        HeroScrollRight.Visibility = HeroCardScroll.HorizontalOffset < HeroCardScroll.ScrollableWidth - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HeroScrollLeft_Click(object sender, RoutedEventArgs e) =>
        HeroCardScroll.ScrollToHorizontalOffset(System.Math.Max(0, HeroCardScroll.HorizontalOffset - HeroCardStep));

    private void HeroScrollRight_Click(object sender, RoutedEventArgs e) =>
        HeroCardScroll.ScrollToHorizontalOffset(System.Math.Min(HeroCardScroll.ScrollableWidth, HeroCardScroll.HorizontalOffset + HeroCardStep));

}
