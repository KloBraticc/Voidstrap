using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Settings;
using Voidstrap.Utility;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class LibraryPage : UiPage
{
    private readonly LibraryViewModel _viewModel = new LibraryViewModel();

    private LibraryGameEntry? _shownGame;

    private CancellationTokenSource? _openGameRequest;

    private readonly PageSidebar _sidebar;

    public bool IsSidebarCollapsed => _sidebar.IsCollapsed;

    public LibraryPage()
    {
        base.DataContext = _viewModel;
        InitializeComponent();
        ContextMenuOpening += LibraryPage_ContextMenuOpening;
        _ = LoadLibraryTabIconAsync();
        _sidebar = new PageSidebar(LibrarySidebar, SidebarResizer, this, SetSidebarIconsOnly, SaveSidebarWidth);
        _sidebar.Apply(App.Settings.Prop.LibrarySidebarWidth);
    }

    internal async Task OpenGameAsync(long placeId, long universeId, string name)
    {
        const string LOG_IDENT = "LibraryPage::OpenGameAsync";

        _openGameRequest?.Cancel();
        using CancellationTokenSource request = new();
        _openGameRequest = request;
        MyLibraryTab.IsSelected = true;
        long? previousUniverse = _viewModel.SelectedGame?.UniverseId;
        try
        {
            LibraryGameEntry? game = await _viewModel.ResolveGameAsync(placeId, universeId, name, request.Token);
            if (request.IsCancellationRequested || !MyLibraryTab.IsSelected || _viewModel.SelectedGame?.UniverseId != previousUniverse)
                return;
            if (game == null)
            {
                Frontend.ShowMessageBox(Strings.Library_PlaceNotFound, MessageBoxImage.Warning);
                return;
            }

            _viewModel.SelectGame(game);
            DetailScroll.ScrollToTop();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            if (!request.IsCancellationRequested && MyLibraryTab.IsSelected && _viewModel.SelectedGame?.UniverseId == previousUniverse)
                Frontend.ShowMessageBox(Strings.Library_PlaceNotFound, MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_openGameRequest, request))
                _openGameRequest = null;
        }
    }

    private void LibraryPage_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        object gameMenu = FindResource("GameContextMenu");
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node != null; node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { ContextMenu: { } menu } source && ReferenceEquals(menu, gameMenu))
            {
                PopulateGameContextMenu(menu, source);
                return;
            }
        }
    }

    private void PopulateGameContextMenu(System.Windows.Controls.ContextMenu menu, FrameworkElement? target)
    {
        MenuItem? addMenu = menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "CollectionAdd"));
        MenuItem? removeMenu = menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "CollectionRemove"));
        if (addMenu == null || removeMenu == null)
            return;
        foreach (MenuItem item in addMenu.Items.OfType<MenuItem>().Concat(removeMenu.Items.OfType<MenuItem>()))
            item.Click -= CollectionMenuItem_Click;
        addMenu.Items.Clear();
        removeMenu.Items.Clear();
        LibraryGameEntry? game = target?.DataContext as LibraryGameEntry;
        bool available = game != null && game.UniverseId > 0 && _viewModel.IsInLibrary(game);
        addMenu.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        removeMenu.Visibility = Visibility.Collapsed;
        if (!available || game == null)
            return;
        IReadOnlyList<LibraryGameCollection> member = LibraryCollectionStore.For(game.UniverseId);
        HashSet<string> memberIds = member.Select(collection => collection.Id).ToHashSet();
        List<LibraryGameCollection> addable = LibraryCollectionStore.All().Where(collection => !memberIds.Contains(collection.Id)).ToList();
        foreach (LibraryGameCollection collection in addable)
            addMenu.Items.Add(CreateCollectionMenuItem(collection.Name, new CollectionMenuAction(game, collection.Id, true)));
        if (addable.Count > 0)
            addMenu.Items.Add(new Separator());
        addMenu.Items.Add(CreateCollectionMenuItem(Strings.Library_NewCollection, new CollectionMenuAction(game, null, true)));
        foreach (LibraryGameCollection collection in member)
            removeMenu.Items.Add(CreateCollectionMenuItem(collection.Name, new CollectionMenuAction(game, collection.Id, false)));
        removeMenu.Visibility = member.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private MenuItem CreateCollectionMenuItem(string header, CollectionMenuAction action)
    {
        MenuItem item = new MenuItem { Header = header, Tag = action };
        item.Click += CollectionMenuItem_Click;
        return item;
    }

    private void CollectionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: CollectionMenuAction action })
            return;
        if (action.CollectionId == null)
            _viewModel.CreateCollection(action.Game);
        else if (action.Add)
            _viewModel.AddToCollection(action.Game, action.CollectionId);
        else
            _viewModel.RemoveFromCollection(action.Game, action.CollectionId);
    }

    private void GroupToggle_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: System.Windows.Data.CollectionViewGroup { Name: LibrarySidebarGroup { CollectionId: not null } } })
            e.Handled = true;
    }

    private static readonly HashSet<string> CollapsedGroups = new();

    private bool _restoringGroup;

    private static string? GroupKeyOf(object sender) =>
        (sender as FrameworkElement)?.DataContext is System.Windows.Data.CollectionViewGroup { Name: LibrarySidebarGroup group } ? group.Key : null;

    private void RestoreGroupExpansion(object sender)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton toggle || GroupKeyOf(sender) is not string key)
            return;
        _restoringGroup = true;
        toggle.IsChecked = !CollapsedGroups.Contains(key);
        _restoringGroup = false;
    }

    private void GroupToggle_Loaded(object sender, RoutedEventArgs e) => RestoreGroupExpansion(sender);

    private void GroupToggle_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => RestoreGroupExpansion(sender);

    private void GroupToggle_ExpandedChanged(object sender, RoutedEventArgs e)
    {
        if (_restoringGroup || sender is not System.Windows.Controls.Primitives.ToggleButton toggle || GroupKeyOf(sender) is not string key)
            return;
        if (toggle.IsChecked == true)
            CollapsedGroups.Remove(key);
        else
            CollapsedGroups.Add(key);
    }

    private const string CollectionDragFormat = "VoidstrapLibraryCollection";

    private Point? _groupDragStart;

    private static LibrarySidebarGroup? CollectionGroupOf(object sender) =>
        (sender as FrameworkElement)?.DataContext is System.Windows.Data.CollectionViewGroup { Name: LibrarySidebarGroup { CollectionId: not null } group }
            ? group
            : null;

    private void GroupToggle_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _groupDragStart = CollectionGroupOf(sender) != null ? e.GetPosition(null) : null;
    }

    private void GroupToggle_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_groupDragStart is not Point start || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            return;
        Vector moved = e.GetPosition(null) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _groupDragStart = null;
        if (sender is not DependencyObject source || CollectionGroupOf(sender) is not LibrarySidebarGroup group)
            return;
        DragDrop.DoDragDrop(source, new DataObject(CollectionDragFormat, group), DragDropEffects.Move);
    }

    private void GroupToggle_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(CollectionDragFormat) && CollectionGroupOf(sender) != null ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void GroupToggle_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(CollectionDragFormat) is not LibrarySidebarGroup moving || CollectionGroupOf(sender) is not LibrarySidebarGroup target)
            return;
        FrameworkElement element = (FrameworkElement)sender;
        bool after = e.GetPosition(element).Y > element.ActualHeight / 2;
        _viewModel.MoveCollection(moving, target, after);
    }

    private void RenameCollection_Click(object sender, RoutedEventArgs e)
    {
        if (GroupFromMenuItem(sender) is LibrarySidebarGroup group)
            _viewModel.RenameCollection(group);
    }

    private void DeleteCollection_Click(object sender, RoutedEventArgs e)
    {
        if (GroupFromMenuItem(sender) is LibrarySidebarGroup group)
            _viewModel.DeleteCollection(group);
    }

    private static LibrarySidebarGroup? GroupFromMenuItem(object sender)
    {
        return sender is MenuItem { Parent: System.Windows.Controls.ContextMenu menu } ? GroupFromMenu(menu) : null;
    }

    private static LibrarySidebarGroup? GroupFromMenu(System.Windows.Controls.ContextMenu menu)
    {
        return ((menu.PlacementTarget as FrameworkElement)?.DataContext as System.Windows.Data.CollectionViewGroup)?.Name as LibrarySidebarGroup;
    }

    private sealed record CollectionMenuAction(LibraryGameEntry Game, string? CollectionId, bool Add);

    private void GamePassGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement grid && e.NewSize.Width > 0)
            grid.Tag = Math.Max(2, (int)(e.NewSize.Width / 170));
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        Voidstrap.UI.Elements.Controls.LibraryGamesControl.Prefetch();
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        SavedAccounts.Changed += LibraryAccountChanged;
        GameVideo.VideoLoadingChanged += GameVideo_VideoLoadingChanged;
        UpdateGameBackdrop();
        try
        {
            _viewModel.SetSubplaceViewActive(true);
            _viewModel.Servers.SetViewActive(true);
            if (!_viewModel.HasLoaded)
                await _viewModel.LoadAsync();
            else
                await _viewModel.RefreshSessionCountsAsync();
            UpdateGameBackdrop();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("LibraryPage::Page_Loaded", ex);
        }
    }

    private void LibraryAccountChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(LibraryAccountChanged);
            return;
        }
        if (!IsLoaded)
            return;

        _viewModel.InvalidateSessionCounts();
        _ = _viewModel.RefreshSessionCountsAsync();
    }

    private void AllGames_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewModel.AllGamesColumns = Math.Max(1, (int)(e.NewSize.Width / AllGamesTileWidth));
    }

    private const double AllGamesTileWidth = 160;

    private bool _addGameOpen;

    private void AddGameToggle_Click(object sender, RoutedEventArgs e)
    {
        _addGameOpen = !_addGameOpen;
        TimeSpan duration = TimeSpan.FromMilliseconds(200);
        CubicEase ease = new() { EasingMode = EasingMode.EaseInOut };
        if (_addGameOpen)
            AddGamePanel.Visibility = Visibility.Visible;
        DoubleAnimation fade = new(_addGameOpen ? 1 : 0, duration) { EasingFunction = ease };
        fade.Completed += AddGameFade_Completed;
        AddGamePanel.BeginAnimation(OpacityProperty, fade);
        AddGamePanelScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(_addGameOpen ? 1 : 0, duration) { EasingFunction = ease });
        AddGameToggleRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, new DoubleAnimation(_addGameOpen ? 45 : 0, duration) { EasingFunction = ease });
    }

    private void AddGameFade_Completed(object? sender, EventArgs e)
    {
        if (!_addGameOpen)
            AddGamePanel.Visibility = Visibility.Collapsed;
    }

    private void GameVideo_VideoLoadingChanged(object? sender, EventArgs e)
    {
        _viewModel.SetPlayerLoading(GameVideo.IsVideoLoading);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LibraryViewModel.SelectedGame) || ReferenceEquals(_shownGame, _viewModel.SelectedGame))
            return;
        _shownGame = _viewModel.SelectedGame;
        DetailScroll.ScrollToTop();
        UpdateGameBackdrop();
    }

    private void UpdateGameBackdrop()
    {
        LibraryGameEntry? game = MyLibraryTab?.IsSelected == true && IsLoaded ? _viewModel.SelectedGame : null;
        string? url = game == null ? null : !string.IsNullOrEmpty(game.ThumbnailUrl) ? game.ThumbnailUrl : game.IconUrl;
        (Window.GetWindow(this) as MainWindow)?.SetGameBackdrop(url);
    }

    private async Task LoadLibraryTabIconAsync()
    {
        const string LOG_IDENT = "LibraryPage::LoadLibraryTabIconAsync";

        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
            (long universeId, long placeId)? latest = await TaskbarJumpList.ReadLatestGameAsync(timeout.Token);
            if (latest is not { universeId: > 0 } game)
                return;
            string? url = await TaskbarJumpList.ResolveIconUrlAsync(game.universeId, timeout.Token);
            if (string.IsNullOrWhiteSpace(url))
                return;
            var bitmap = await AppImage.LoadAsync(url, 64, timeout.Token);
            if (bitmap == null)
                return;
            LibraryTabIcon.Background = new System.Windows.Media.ImageBrush(bitmap) { Stretch = System.Windows.Media.Stretch.UniformToFill };
            LibraryTabIcon.Visibility = Visibility.Visible;
            LibraryTabSymbol.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, ex.Message);
        }
    }

    private void RootTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == RootTabs && MyLibraryTab?.IsSelected == false)
            _openGameRequest?.Cancel();
        if (e.OriginalSource == RootTabs && GamesView != null && GamesTab != null)
            GamesView.SetActive(GamesTab.IsSelected);
        if (e.OriginalSource == RootTabs && CommunityView != null && CommunityTab != null)
            CommunityView.SetActive(CommunityTab.IsSelected);
        if (e.OriginalSource == RootTabs)
        {
            PublishPresence();
            UpdateGameBackdrop();
        }
    }

    private void PublishPresence()
    {
        (string tab, string activity) = CommunityTab?.IsSelected == true
            ? ("Community", "Reading community game reviews")
            : GamesTab?.IsSelected == true
                ? ("Games", "Discovering new games")
                : (string.Empty, "Browsing the game library");
        VoidstrapPresence.Set(
            new VoidstrapPresenceContext(
                nameof(LibraryPage),
                tab.Length > 0 ? RpcText.Mark("Library") + ": " + RpcText.Mark(tab) : RpcText.Mark("Library"),
                RpcText.Mark(activity)
            )
        );
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _openGameRequest?.Cancel();
        GamesView.SetActive(false);
        CommunityView.SetActive(false);
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        SavedAccounts.Changed -= LibraryAccountChanged;
        GameVideo.VideoLoadingChanged -= GameVideo_VideoLoadingChanged;
        (Window.GetWindow(this) as MainWindow)?.SetGameBackdrop(null);
        _viewModel.InvalidateSessionCounts();
        _viewModel.SetSubplaceViewActive(false);
        _viewModel.Servers.SetViewActive(false);
    }

    private void SetSidebarIconsOnly(bool iconsOnly)
    {
        Visibility labels = iconsOnly ? Visibility.Collapsed : Visibility.Visible;
        SidebarHomeLabel.Visibility = labels;
        SidebarHomeIcon.Margin = iconsOnly ? new Thickness(0) : new Thickness(0, 0, 14, 0);
        SidebarHomeContent.HorizontalAlignment = iconsOnly ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        SidebarSearchBox.Visibility = labels;
        SidebarRefreshRow.Visibility = labels;
        SidebarAddRow.Visibility = labels;
        SidebarList.Tag = iconsOnly ? "icons" : "full";
    }

    private static void SaveSidebarWidth(double width)
    {
        App.Settings.Prop.LibrarySidebarWidth = width;
        App.Settings.SaveDeferred();
    }

    public void ToggleSidebar()
    {
        _sidebar.Toggle();
    }

    private void SidebarResizer_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _sidebar.ResizerDown(e);
    }

    private void SidebarResizer_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _sidebar.ResizerMove(e);
    }

    private void SidebarResizer_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _sidebar.ResizerUp();
    }

    private void DashboardScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, DashboardScroll))
            return;

        bool needsContentToScroll = (e.ExtentHeightChange > 0 || e.ViewportHeightChange > 0)
            && e.ExtentHeight > 0 && e.ExtentHeight <= e.ViewportHeight;
        if (e.VerticalChange <= 0 && !needsContentToScroll)
            return;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 480)
            _viewModel.LoadMoreGames();
    }
}
