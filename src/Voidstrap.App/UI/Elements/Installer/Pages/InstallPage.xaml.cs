using System.Windows;
using Voidstrap.UI.ViewModels.Installer;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Installer.Pages;

public partial class InstallPage : UiPage
{
    private readonly InstallViewModel _viewModel = new InstallViewModel();

    public InstallPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
    }

    private void UiPage_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SetCanContinueEvent -= ViewModel_SetCanContinue;
        _viewModel.SetCanContinueEvent += ViewModel_SetCanContinue;
        if (Window.GetWindow(this) is MainWindow mainWindow && mainWindow.IsCurrentPage(this))
        {
            mainWindow.SetNextButtonText(Strings.Common_Navigation_Install);
            mainWindow.NextPageAsyncCallback = NextPageCallbackAsync;
            mainWindow.CancelCallback = _viewModel.CancelSoberInstall;
        }
    }

    private void UiPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SetCanContinueEvent -= ViewModel_SetCanContinue;
    }

    private void ViewModel_SetCanContinue(object? sender, bool state)
    {
        if (Window.GetWindow(this) is MainWindow mainWindow)
            mainWindow.SetButtonEnabled("next", state);
    }

    public Task<bool> NextPageCallbackAsync()
    {
        _viewModel.SetImport(ImportControl.PendingPlan);
        return _viewModel.DoInstallAsync(ReportSoberInstall);
    }

    private void ReportSoberInstall(string message)
    {
        Dispatcher.BeginInvoke(new Action<string>(_viewModel.SetSoberInstallStatus), message);
    }
}
