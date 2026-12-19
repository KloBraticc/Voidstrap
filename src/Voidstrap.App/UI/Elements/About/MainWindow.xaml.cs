using System.Windows;
using System.Windows.Controls;
using Voidstrap.UI.Elements.Base;
using Wpf.Ui.Controls.Interfaces;
using Wpf.Ui.Mvvm.Contracts;

namespace Voidstrap.UI.Elements.About;

public partial class MainWindow : WpfUiWindow, INavigationWindow
{
    public MainWindow()
    {
        const string LOG_IDENT = "AboutWindow::Ctor";
        InitializeComponent();
        NavigationSoundSuppressor.Attach(RootFrame);
        App.Logger.WriteLine(LOG_IDENT, "Initializing about window");
        if (Locale.CurrentCulture.Name.StartsWith("tr", StringComparison.Ordinal))
            TranslatorsText.FontSize = 9.0;
    }

    protected override void OnClosed(EventArgs e)
    {
        LinksPopup.IsOpen = false;
        NavigationSoundSuppressor.Detach(RootFrame);
        base.OnClosed(e);
    }

    public Frame GetFrame() => RootFrame;

    public INavigation GetNavigation() => RootNavigation;

    public bool Navigate(Type pageType) => RootNavigation.Navigate(pageType);

    public void SetPageService(IPageService pageService) => RootNavigation.PageService = pageService;

    public void ShowWindow() => Show();

    public void CloseWindow() => Close();

    private void LinksNavItem_Click(object sender, RoutedEventArgs e)
    {
        LinksPopup.IsOpen = !LinksPopup.IsOpen;
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
        {
            LinksPopup.IsOpen = false;
            Utilities.OpenWebLink(url);
        }
    }
}
