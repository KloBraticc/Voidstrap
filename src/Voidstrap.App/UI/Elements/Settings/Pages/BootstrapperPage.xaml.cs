using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Voidstrap.Integrations;
using Voidstrap.Models;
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
        _settingsRevision = App.Settings.Revision;
        base.Loaded += OnPageLoaded;
        base.Unloaded += OnPageUnloaded;
    }

    public void CustomIntegrationSelection(object sender, SelectionChangedEventArgs e)
    {
        if (RobloxIntegrations.DataContext is IntegrationsViewModel viewModel)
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
        ActivityWatcher? watcher = Watcher.Current?.ActivityWatcher;
        RobloxIntegrations.DataContext = new IntegrationsViewModel(watcher ?? new ActivityWatcher(), watcher == null);
        if (base.DataContext is BehaviourViewModel behaviourViewModel)
        {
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
        (RobloxIntegrations.DataContext as IDisposable)?.Dispose();
        RobloxIntegrations.DataContext = null;
        _settingsRevision = App.Settings.Revision;
        if (base.DataContext is BehaviourViewModel behaviourViewModel)
            behaviourViewModel.Mtu.RefreshCommand.Cancel();
    }

    private void OpenAdvancedMatchmaker_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(AdvancedMatchmakerPage));

    private void OpenController_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(DeploymentControllerPage));
}
