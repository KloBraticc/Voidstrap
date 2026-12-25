using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Voidstrap.Integrations;
using Voidstrap.UI.Converters;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class BehaviourPage : UiPage
{

    private int _settingsRevision;

    public BehaviourPage()
    {
        base.DataContext = new BehaviourViewModel();
        InitializeComponent();
        ShowOptionNames(DisplaySummary, DisplayOptions);
        ShowOptionNames(TitleAndIconSummary, TitleAndIconOptions);
        ShowOptionNames(ControlsSummary, ControlsOptions);
        _settingsRevision = App.Settings.Revision;
        base.Loaded += OnPageLoaded;
        base.Unloaded += OnPageUnloaded;
    }

    private static void ShowOptionNames(TextBlock summary, Panel options)
    {
        MultiBinding names = new() { Converter = new OptionNamesConverter(), Mode = BindingMode.OneWay };
        foreach (OptionControl option in EnumerateOptions(options))
        {
            names.Bindings.Add(new Binding(nameof(OptionControl.Header)) { Source = option });
            names.Bindings.Add(new Binding(nameof(Visibility)) { Source = option });
        }
        summary.SetBinding(TextBlock.TextProperty, names);
    }

    private static IEnumerable<OptionControl> EnumerateOptions(Panel panel)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is OptionControl option)
                yield return option;
            else if (child is Panel nested)
                foreach (OptionControl nestedOption in EnumerateOptions(nested))
                    yield return nestedOption;
        }
    }

    public void CustomIntegrationSelection(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is BehaviourViewModel { RobloxIntegrations: { } viewModel })
        {
            viewModel.SelectedCustomIntegration = (CustomIntegration)((ListBox)sender).SelectedItem;
            viewModel.OnPropertyChanged("SelectedCustomIntegration");
        }
    }

    private void OpenAdvancedGeneral_Click(object sender, RoutedEventArgs e) => OpenAdvancedGeneral();

    internal void OpenAdvancedGeneral() => OpenSubPage(typeof(AdvancedGeneralPage));

    internal void OpenSubPage(Type pageType)
    {
        SettingsSubPages.Pending = null;
        if (DataContext is not BehaviourViewModel viewModel)
            return;
        UiPage? page =
            pageType == typeof(AdvancedGeneralPage) ? new AdvancedGeneralPage(viewModel)
            : pageType == typeof(AdvancedMatchmakerPage) ? new AdvancedMatchmakerPage(viewModel)
            : pageType == typeof(DeploymentControllerPage) && Voidstrap.Utility.Platform.IsWindows ? new DeploymentControllerPage(viewModel)
            : null;
        if (page != null)
            NavigationService?.Navigate(page);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is BehaviourViewModel behaviourViewModel)
        {
            ActivityWatcher? watcher = Watcher.Current?.ActivityWatcher;
            behaviourViewModel.RobloxIntegrations = new IntegrationsViewModel(watcher ?? new ActivityWatcher(), watcher == null);
            if (App.Settings.Revision != _settingsRevision)
            {
                behaviourViewModel.OnPropertyChanged(string.Empty);
            }
            behaviourViewModel.RefreshExcludedGames();
            behaviourViewModel.RefreshWindowIconOverrides();
            if (behaviourViewModel.Mtu.RefreshCommand.CanExecute(null))
                behaviourViewModel.Mtu.RefreshCommand.Execute(null);
        }
        if (SettingsSubPages.Pending is Type pendingSubPage && SettingsSubPages.HostOf(pendingSubPage) == typeof(BehaviourPage))
            OpenSubPage(pendingSubPage);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _settingsRevision = App.Settings.Revision;
        WindowIconPlacesPopup.IsOpen = false;
        if (base.DataContext is BehaviourViewModel behaviourViewModel)
        {
            behaviourViewModel.RobloxIntegrations?.Dispose();
            behaviourViewModel.RobloxIntegrations = null;
            behaviourViewModel.Mtu.RefreshCommand.Cancel();
        }
    }

    private void BrowseWindowIconPlaces_Click(object sender, RoutedEventArgs e)
    {
        FrameworkElement button = (FrameworkElement)sender;
        WindowIconPlacesPopup.PlacementTarget = button;
        WindowIconPlacesPopup.HorizontalOffset = button.ActualWidth - WindowIconPlacesPopup.Width;
        WindowIconPlacesPopup.IsOpen = true;
    }

    private void WindowIconPlaces_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(WindowIconPlacesList, source) is ListBoxItem { DataContext: RobloxSubplaces.Place place })
            AddWindowIconPlace(place);
    }

    private void WindowIconPlaces_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            WindowIconPlacesPopup.IsOpen = false;
        else if (e.Key == Key.Enter && WindowIconPlacesList.SelectedItem is RobloxSubplaces.Place place)
            AddWindowIconPlace(place);
        else
            return;
        e.Handled = true;
    }

    private void AddWindowIconPlace(RobloxSubplaces.Place place)
    {
        if (DataContext is not BehaviourViewModel viewModel)
            return;
        viewModel.AddWindowIconPlace(place);
        if (viewModel.WindowIconPlaces.Count == 0)
            WindowIconPlacesPopup.IsOpen = false;
    }

    private void OpenAdvancedMatchmaker_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(AdvancedMatchmakerPage));

    private void OpenController_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(DeploymentControllerPage));
}
