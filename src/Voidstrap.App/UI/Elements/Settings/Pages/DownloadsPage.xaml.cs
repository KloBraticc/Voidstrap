using System.Windows;
using Voidstrap.UI.ViewModels.Settings;
using Voidstrap.UI.ViewModels.Settings.Clients;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class DownloadsPage : UiPage
{
    private readonly DownloadsViewModel _viewModel = DownloadsViewModel.Shared;

    public DownloadsPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.RefreshAndCheckForUpdates();
        _ = _viewModel.LoadPostersAsync();
    }

    private void Addon_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClientAddon addon })
            (Window.GetWindow(this) as MainWindow)?.OpenExtension(addon.ExtensionId);
    }
}
