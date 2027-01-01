using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class ModsPage : UiPage, ISubPageHost
{
    private ModsViewModel ViewModel;

    private Point _managedModDragStart;

    private ManagedModItem? _managedModDragItem;

    private Border? _managedModDragCard;

    private Border? _managedModDropCard;

    public ModsPage()
    {
        ViewModel = new ModsViewModel();
        base.DataContext = ViewModel;
        InitializeComponent();
        base.Loaded += ModsPage_Loaded;
        base.Unloaded += ModsPage_Unloaded;
    }

    internal static bool PendingMyModsTab;

    public void OpenSubPage(Type pageType)
    {
        UiPage? page =
            pageType == typeof(OverlaysPage) ? new OverlaysPage(ViewModel)
            : pageType == typeof(ModGeneratorPage) ? new ModGeneratorPage(ViewModel)
            : pageType == typeof(ModExplorerPage) ? new ModExplorerPage()
            : pageType == typeof(EmoteManagerPage) ? new EmoteManagerPage(ViewModel)
            : null;
        if (page != null)
            NavigationService?.Navigate(page);
    }

    internal void ShowMyModsTab()
    {
        PendingMyModsTab = false;
        if (MyModsTab.Visibility == Visibility.Visible)
            ModsTabs.SelectedItem = MyModsTab;
        UpdateBreadcrumb();
        PublishPresence();
    }

    internal void ShowMod(string name)
    {
        ShowMyModsTab();
        ViewModel.ManagedModSearchText = name;
    }

    private async void ModsPage_Loaded(object sender, RoutedEventArgs e)
    {
        Voidstrap.Utility.LinuxRuntimeChoice.Changed -= OnLinuxRuntimeChanged;
        Voidstrap.Utility.LinuxRuntimeChoice.Changed += OnLinuxRuntimeChanged;
        ViewModel.RefreshShiftLockVisibility();
        try
        {
            if (PendingMyModsTab)
            {
                PendingMyModsTab = false;
                if (MyModsTab.Visibility == Visibility.Visible)
                    ModsTabs.SelectedItem = MyModsTab;
            }
            ViewModel.CommunityMods.ManagedModsChanged -= OnCommunityModInstalled;
            ViewModel.CommunityMods.ManagedModsChanged += OnCommunityModInstalled;
            Wpf.Ui.Controls.Breadcrumb.RemoveBackRequestedHandler(this, OnBreadcrumbBack);
            Wpf.Ui.Controls.Breadcrumb.AddBackRequestedHandler(this, OnBreadcrumbBack);
            StudioPluginsPane.DetailChanged -= OnStudioPluginDetailChanged;
            StudioPluginsPane.DetailChanged += OnStudioPluginDetailChanged;
            UpdateBreadcrumb();
            ModsTabs.SelectionChanged -= ModsTabs_SelectionChanged;
            ModsTabs.SelectionChanged += ModsTabs_SelectionChanged;
            PublishPresence();
            ViewModel.ModPackViewRequested -= OnModPackViewRequested;
            ViewModel.ModPackViewRequested += OnModPackViewRequested;
            await ViewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("ModsPage::Loaded", ex);
        }
    }

    private void OnLinuxRuntimeChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(ViewModel.RefreshShiftLockVisibility);
    }

    private void ModsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        Voidstrap.Utility.LinuxRuntimeChoice.Changed -= OnLinuxRuntimeChanged;
        ViewModel.CommunityMods.ManagedModsChanged -= OnCommunityModInstalled;
        Wpf.Ui.Controls.Breadcrumb.RemoveBackRequestedHandler(this, OnBreadcrumbBack);
        StudioPluginsPane.DetailChanged -= OnStudioPluginDetailChanged;
        ModsTabs.SelectionChanged -= ModsTabs_SelectionChanged;
        Voidstrap.Integrations.VoidstrapPresence.Clear(nameof(ModsPage));
        ViewModel.ModPackViewRequested -= OnModPackViewRequested;
        ViewModel.CancelTransientOperations();
        ResetManagedModDrag();
    }

    private void OpenOverlays_Click(object sender, RoutedEventArgs e)
    {
        OpenSubPage(typeof(OverlaysPage));
    }

    internal void RevealOverlaysCard()
    {
        CustomizeTab.IsSelected = true;
        for (DependencyObject? node = OverlaysCard; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is ScrollViewer scroller)
                scroller.ScrollToTop();
    }

    private void OpenModGenerator_Click(object sender, RoutedEventArgs e)
    {
        OpenSubPage(typeof(ModGeneratorPage));
    }

    private void OpenModExplorer_Click(object sender, RoutedEventArgs e)
    {
        OpenSubPage(typeof(ModExplorerPage));
    }

    private void OpenEmoteManager_Click(object sender, RoutedEventArgs e)
    {
        OpenSubPage(typeof(EmoteManagerPage));
    }

    private void ModsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ModsTabs))
        {
            return;
        }
        PublishPresence();
        UpdateBreadcrumb();
    }

    private void UpdateBreadcrumb()
    {
        if (ReferenceEquals(ModsTabs.SelectedItem, StudioPluginsTab) && StudioPluginsPane.DetailTitle is { } plugin)
            Voidstrap.UI.BreadcrumbHeader.Set(this, plugin);
        else
            Voidstrap.UI.BreadcrumbHeader.Clear(this);
    }

    private void OnBreadcrumbBack(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(ModsTabs.SelectedItem, StudioPluginsTab) && StudioPluginsPane.DetailTitle != null)
            StudioPluginsPane.CloseDetail();
    }

    private void OnStudioPluginDetailChanged(object? sender, EventArgs e) => UpdateBreadcrumb();

    private void PublishPresence()
    {
        string tab = ModsTabs.SelectedItem is TabItem { Header: StackPanel header }
            ? header.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? ""
            : "";
        Voidstrap.Integrations.VoidstrapPresence.Set(
            new Voidstrap.Integrations.VoidstrapPresenceContext(
                nameof(ModsPage),
                Voidstrap.Utility.RpcText.Mark("Mods"),
                Voidstrap.Utility.RpcText.Mark(tab)
            )
        );
    }

    private void OnModPackViewRequested(object? sender, EventArgs e)
    {
        if (Window.GetWindow(this) is Voidstrap.UI.Elements.Settings.MainWindow mainWindow)
            mainWindow.OpenModPacksPage();
    }

    private void OnCommunityModInstalled(object? sender, EventArgs e)
    {
        ViewModel.RefreshManagedModsCommand.Execute(null);
    }

    private void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button)
            return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ManagedModDragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ManagedModItem item })
            return;
        _managedModDragStart = e.GetPosition(this);
        _managedModDragItem = item;
        _managedModDragCard = FindAncestor<Border>((DependencyObject)sender);
    }

    private void ManagedModDragHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ResetManagedModDrag();
            return;
        }
        if (_managedModDragItem is null || sender is not FrameworkElement handle)
            return;
        Point current = e.GetPosition(this);
        if (
            Math.Abs(current.X - _managedModDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _managedModDragStart.Y) < SystemParameters.MinimumVerticalDragDistance
        )
            return;
        try
        {
            if (_managedModDragCard is not null)
                _managedModDragCard.Opacity = 0.55;
            DragDrop.DoDragDrop(handle, _managedModDragItem, DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("ModsPage::ManagedModDrag", "The mod could not be dragged: " + ex.Message);
        }
        finally
        {
            ResetManagedModDrag();
        }
    }

    private void ManagedModsList_DragOver(object sender, DragEventArgs e)
    {
        if (!TryGetDraggedManagedMod(e, out _))
            return;
        e.Effects = DragDropEffects.Move;
        AutoScrollManagedMods(e);
        e.Handled = true;
    }

    private async void ManagedModsList_Drop(object sender, DragEventArgs e)
    {
        if (!TryGetDraggedManagedMod(e, out ManagedModItem? source) || ViewModel.ManagedMods.Count == 0)
        {
            ResetManagedModDrag();
            return;
        }
        ManagedModItem last = ViewModel.ManagedMods[ViewModel.ManagedMods.Count - 1];
        ResetManagedModDrag();
        if (last.Id == source.Id)
            return;
        e.Handled = true;
        try
        {
            await ViewModel.ReorderManagedModAsync(source, last, insertAfter: true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("ModsPage::ManagedModsListDrop", ex);
        }
    }

    private void AutoScrollManagedMods(DragEventArgs e)
    {
        ScrollViewer? scrollViewer = FindAncestor<ScrollViewer>(ManagedModsList);
        if (scrollViewer is not null)
        {
            Point position = e.GetPosition(scrollViewer);
            if (position.Y < 48)
                scrollViewer.LineUp();
            else if (position.Y > scrollViewer.ViewportHeight - 48)
                scrollViewer.LineDown();
        }
    }

    private void ManagedModCard_DragEnter(object sender, DragEventArgs e)
    {
        UpdateManagedModDropVisual(sender, e);
    }

    private void ManagedModCard_DragOver(object sender, DragEventArgs e)
    {
        UpdateManagedModDropVisual(sender, e);
    }

    private void ManagedModCard_DragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, _managedModDropCard))
            ClearManagedModDropVisual();
    }

    private async void ManagedModCard_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (
                sender is not Border { DataContext: ManagedModItem target } card
                || !TryGetDraggedManagedMod(e, out ManagedModItem? source)
                || source.Id == target.Id
            )
            {
                ResetManagedModDrag();
                return;
            }
            bool insertAfter = e.GetPosition(card).Y >= card.ActualHeight / 2;
            ResetManagedModDrag();
            e.Handled = true;
            await ViewModel.ReorderManagedModAsync(source, target, insertAfter);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("ModsPage::ManagedModCard_Drop", ex);
        }
    }

    private void UpdateManagedModDropVisual(object sender, DragEventArgs e)
    {
        AutoScrollManagedMods(e);
        if (
            sender is not Border { DataContext: ManagedModItem target } card
            || !TryGetDraggedManagedMod(e, out ManagedModItem? source)
            || source.Id == target.Id
        )
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        if (!ReferenceEquals(_managedModDropCard, card))
        {
            ClearManagedModDropVisual();
            _managedModDropCard = card;
            card.SetResourceReference(Border.BorderBrushProperty, "SystemAccentColorPrimaryBrush");
        }
        bool insertAfter = e.GetPosition(card).Y >= card.ActualHeight / 2;
        card.BorderThickness = insertAfter ? new Thickness(1, 1, 1, 3) : new Thickness(1, 3, 1, 1);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private bool TryGetDraggedManagedMod(DragEventArgs e, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ManagedModItem? item)
    {
        item = e.Data.GetDataPresent(typeof(ManagedModItem)) ? e.Data.GetData(typeof(ManagedModItem)) as ManagedModItem : null;
        return item is not null && _managedModDragItem is not null && item.Id == _managedModDragItem.Id;
    }

    private void ResetManagedModDrag()
    {
        ClearManagedModDropVisual();
        if (_managedModDragCard is not null)
            _managedModDragCard.Opacity = 1;
        _managedModDragCard = null;
        _managedModDragItem = null;
    }

    private void ClearManagedModDropVisual()
    {
        if (_managedModDropCard is null)
            return;
        _managedModDropCard.ClearValue(Border.BorderBrushProperty);
        _managedModDropCard.ClearValue(Border.BorderThicknessProperty);
        _managedModDropCard = null;
    }

    private static T? FindAncestor<T>(DependencyObject element)
        where T : DependencyObject
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            current = VisualTreeHelper.GetParent(current);
            if (current is T match)
                return match;
        }
        return null;
    }
}
