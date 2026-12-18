using System.Windows;
using Voidstrap.UI.ViewModels.Installer;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Installer.Pages;

public partial class CompletionPage : UiPage
{
    private readonly CompletionViewModel _viewModel = new CompletionViewModel();

    public CompletionPage()
    {
        _viewModel.CloseWindowRequest += OnCloseWindowRequest;
        DataContext = _viewModel;
        InitializeComponent();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow mainWindow && mainWindow.IsCurrentPage(this))
            mainWindow.SetNextButtonText(Strings.Common_Close);
    }

    private void OnCloseWindowRequest(object? sender, NextAction closeAction)
    {
        if (Window.GetWindow(this) is MainWindow mainWindow)
        {
            mainWindow.CloseAction = closeAction;
            mainWindow.Close();
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        _viewModel.CloseWindowRequest -= OnCloseWindowRequest;
        _viewModel.Dispose();
        DataContext = null;
    }
}
