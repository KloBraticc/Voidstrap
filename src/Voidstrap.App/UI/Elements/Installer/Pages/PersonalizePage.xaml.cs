using System.Windows;
using Voidstrap.UI.ViewModels.Installer;
using Wpf.Ui.Controls;
using AppearanceViewModel = Voidstrap.UI.ViewModels.Settings.AppearanceViewModel;

namespace Voidstrap.UI.Elements.Installer.Pages;

public partial class PersonalizePage : UiPage
{
    private readonly AppearanceViewModel _appearanceViewModel = new AppearanceViewModel();

    private readonly ModsViewModel _modsViewModel = new ModsViewModel();

    public PersonalizePage()
    {
        DataContext = null;
        InitializeComponent();
        ThemePanel.DataContext = _appearanceViewModel;
        ModsPanel.DataContext = _modsViewModel;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow mainWindow && mainWindow.IsCurrentPage(this))
        {
            mainWindow.SetNextButtonText(Strings.Common_Navigation_Next);
            mainWindow.NextPageCallback = NextPageCallback;
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        _modsViewModel.Apply();
    }

    private bool NextPageCallback()
    {
        _modsViewModel.Apply();
        App.Settings.SaveDeferred();
        return true;
    }
}
