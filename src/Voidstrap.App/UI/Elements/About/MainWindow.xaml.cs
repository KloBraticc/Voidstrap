using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Wpf.Ui.Common;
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

    private void RootNavigation_Navigated(INavigation sender, RoutedNavigationEventArgs e)
    {
        if (e.CurrentPage is not Wpf.Ui.Controls.NavigationItem item)
            return;
        PageIcon.Symbol = item.Icon;
        PageTitleButton.SetBinding(Wpf.Ui.Controls.DropDownTitleButton.TextProperty, new Binding(nameof(item.Content)) { Source = item, Mode = BindingMode.OneWay });
    }

    private void PageMenu_Click(object sender, RoutedEventArgs e)
    {
        PageTitleButton.IsDropDownOpen = false;
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out int index) && index < RootNavigation.Items.Count && RootNavigation.Items[index] is Wpf.Ui.Controls.NavigationItem item && item.PageType is not null)
            RootNavigation.Navigate(item.PageType);
    }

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
