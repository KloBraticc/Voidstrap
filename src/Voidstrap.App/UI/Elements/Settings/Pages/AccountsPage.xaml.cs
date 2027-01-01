using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class AccountsPage : UiPage, ISubPageHost
    {
        private const double StackedLinksWidth = 500;

        private const double StackedHeaderWidth = 540;

        private const double StackedStatsWidth = 300;

        private const double ContinueCardWidth = 270;

        private const double OutfitTileWidth = 124;

        private readonly AccountsViewModel _viewModel;

        private readonly PageSidebar _sidebar;

        private Task _loading = Task.CompletedTask;

        private StatisticsPage? _nextStatistics;

        private Point _dragStart;

        private AccountRow? _dragRow;

        private System.Windows.Controls.ListBoxItem? _dragContainer;

        public AccountsPage()
        {
            _viewModel = new AccountsViewModel();
            DataContext = _viewModel;
            InitializeComponent();
            _sidebar = new PageSidebar(AccountsSidebar, SidebarResizer, this, SetSidebarIconsOnly, SaveSidebarWidth);
            _sidebar.Apply(App.Settings.Prop.AccountsSidebarWidth);
            Loaded += OnPageLoaded;
            _viewModel.PropertyChanged += OnViewModelChanged;
        }

        internal async Task WarmAsync(Size size)
        {
            Task warming = _viewModel.WarmAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!IsLoaded && size.Width > 0 && size.Height > 0)
            {
                Measure(size);
                Arrange(new Rect(size));
            }
            await warming;
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            _loading = _viewModel.LoadAsync();
            _ = PrepareStatisticsAsync();
        }

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (IsLoaded && e.PropertyName == nameof(AccountsViewModel.DetailVisibility))
                _ = PrepareStatisticsAsync();
        }

        private async Task PrepareStatisticsAsync()
        {
            const string LOG_IDENT = "AccountsPage::PrepareStatisticsAsync";
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!IsLoaded || _viewModel.SelectedAccount is not { Model: { UserId: > 0 } account })
                    return;
                if (_nextStatistics?.UserId != account.UserId)
                {
                    _nextStatistics?.Release();
                    _nextStatistics = new StatisticsPage(account);
                }
                await _nextStatistics.PrepareAsync(new Size(ActualWidth, ActualHeight));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }

        private StatisticsPage TakeStatistics(SavedAccount account)
        {
            if (_nextStatistics is not { } page || page.UserId != account.UserId)
                return new StatisticsPage(account);
            _nextStatistics = null;
            return page;
        }

        public bool IsSidebarCollapsed => _sidebar.IsCollapsed;

        public void ToggleSidebar()
        {
            _sidebar.Toggle();
        }

        public void Release()
        {
            Loaded -= OnPageLoaded;
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _nextStatistics?.Release();
            _nextStatistics = null;
            _viewModel.Dispose();
        }

        public async void OpenSubPage(Type pageType)
        {
            if (_viewModel.SelectedAccount == null)
                await _loading;
            if (_viewModel.SelectedAccount is not { Model: { UserId: > 0 } account })
                return;
            UiPage? page =
                pageType == typeof(AvatarPage) ? new AvatarPage(account)
                : pageType == typeof(StatisticsPage) ? TakeStatistics(account)
                : pageType == typeof(TransactionsPage) ? new TransactionsPage(account)
                : null;
            if (page != null)
                NavigationService?.Navigate(page);
        }

        internal async Task ShowAccountAsync(long userId)
        {
            _viewModel.SearchText = "";
            if (_viewModel.Accounts.All(row => row.Model.UserId != userId))
                await _loading;
            if (_viewModel.Accounts.FirstOrDefault(row => row.Model.UserId == userId) is { } account)
                _viewModel.SelectedAccount = account;
        }

        private void OpenAvatar_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(AvatarPage));

        private void PrepareAvatar_MouseEnter(object sender, MouseEventArgs e)
        {
            if (_viewModel.SelectedAccount is AccountRow row && row.Model.UserId > 0)
                _ = Task.Run(() => RobloxAvatar.PrepareAsync(row.Model));
        }

        private void OpenStatistics_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(StatisticsPage));

        private void OpenTransactions_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(TransactionsPage));

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            AddMenu.PlacementTarget = AddButton;
            AddMenu.Placement = PlacementMode.Bottom;
            AddMenu.DataContext = _viewModel;
            AddMenu.IsOpen = true;
        }

        private void ActionsButton_Click(object sender, RoutedEventArgs e)
        {
            ActionsMenu.PlacementTarget = ActionsButton;
            ActionsMenu.Placement = PlacementMode.Bottom;
            ActionsMenu.DataContext = _viewModel;
            ActionsMenu.IsOpen = true;
        }

        private void LinksGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool stacked = e.NewSize.Width < StackedLinksWidth;
            LinksGrid.Rows = stacked ? 0 : 1;
            LinksGrid.Columns = stacked ? 1 : 0;
        }

        private void AccountHeader_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool stacked = e.NewSize.Width < StackedHeaderWidth;
            System.Windows.Controls.Grid.SetRow(ContinueCard, stacked ? 1 : 0);
            System.Windows.Controls.Grid.SetColumn(ContinueCard, stacked ? 0 : 1);
            ContinueCard.Width = stacked ? double.NaN : ContinueCardWidth;
            ContinueCard.Margin = stacked ? new Thickness(0, 10, 0, 0) : new Thickness(10, 0, 0, 0);
        }

        private void StatsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            StatsGrid.Rows = e.NewSize.Width < StackedStatsWidth ? 2 : 1;
        }

        private void Outfits_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            _viewModel.OutfitColumns = (int)(e.NewSize.Width / OutfitTileWidth);
        }

        private void SetSidebarIconsOnly(bool iconsOnly)
        {
            Visibility labels = iconsOnly ? Visibility.Collapsed : Visibility.Visible;
            AddButton.Content = iconsOnly ? null : Voidstrap.Resources.Strings.Accounts_AddAccount;
            SidebarSearchBox.Visibility = labels;
            SidebarStatusRow.Visibility = labels;
            SidebarFooter.Visibility = labels;
            SidebarList.Tag = iconsOnly ? "icons" : "full";
        }

        private static void SaveSidebarWidth(double width)
        {
            App.Settings.Prop.AccountsSidebarWidth = width;
            App.Settings.SaveDeferred();
        }

        private void SidebarResizer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _sidebar.ResizerDown(e);
        }

        private void SidebarResizer_MouseMove(object sender, MouseEventArgs e)
        {
            _sidebar.ResizerMove(e);
        }

        private void SidebarResizer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _sidebar.ResizerUp();
        }

        private void SidebarList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ResetDragState();
            if (System.Windows.Controls.ItemsControl.ContainerFromElement(SidebarList, e.OriginalSource as DependencyObject) is System.Windows.Controls.ListBoxItem container && container.DataContext is AccountRow row)
            {
                _dragRow = row;
                _dragContainer = container;
                _dragStart = e.GetPosition(SidebarList);
            }
        }

        private void SidebarList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragRow is not AccountRow row || _dragContainer is not System.Windows.Controls.ListBoxItem container)
                return;
            Point position = e.GetPosition(SidebarList);
            if (
                Math.Abs(position.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(position.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance
            )
                return;
            ResetDragState();
            container.Opacity = 0.55;
            try
            {
                DragDrop.DoDragDrop(SidebarList, row, DragDropEffects.Move);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("AccountsPage::SidebarList_PreviewMouseMove", "The account could not be dragged: " + ex.Message);
            }
            finally
            {
                container.Opacity = 1;
            }
        }

        private void SidebarList_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(AccountRow)))
                return;
            e.Effects = DragDropEffects.Move;
            AutoScrollList(e);
            e.Handled = true;
        }

        private async void SidebarList_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(typeof(AccountRow)) is not AccountRow source)
                return;
            e.Handled = true;
            try
            {
                await _viewModel.MoveToAsync(source, GetDropIndex(e));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("AccountsPage::SidebarList_Drop", ex);
            }
        }

        private int GetDropIndex(DragEventArgs e)
        {
            for (int i = 0; i < SidebarList.Items.Count; i++)
            {
                if (
                    SidebarList.ItemContainerGenerator.ContainerFromIndex(i) is System.Windows.Controls.ListBoxItem { ActualHeight: > 0 } container
                    && e.GetPosition(container).Y < container.ActualHeight / 2
                )
                    return i;
            }
            return SidebarList.Items.Count;
        }

        private void AutoScrollList(DragEventArgs e)
        {
            System.Windows.Controls.ScrollViewer? viewer = FindScrollViewer(SidebarList);
            if (viewer == null)
                return;
            Point position = e.GetPosition(viewer);
            if (position.Y < 36)
                viewer.LineUp();
            else if (position.Y > viewer.ViewportHeight - 36)
                viewer.LineDown();
        }

        private static System.Windows.Controls.ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is System.Windows.Controls.ScrollViewer viewer)
                    return viewer;
                System.Windows.Controls.ScrollViewer? nested = FindScrollViewer(child);
                if (nested != null)
                    return nested;
            }
            return null;
        }

        private void ResetDragState()
        {
            _dragRow = null;
            _dragContainer = null;
        }
    }
}
