using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;
using Voidstrap.UI.Elements.Base;
using Wpf.Ui.Controls.Interfaces;
using Wpf.Ui.Mvvm.Contracts;

namespace Voidstrap.UI.Elements.About;

public partial class MainWindow : WpfUiWindow, INavigationWindow
{
    private static readonly Geometry SidebarOpenIcon = Geometry.Parse("M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2V5a2 2 0 0 1 2 -2z M9 3v18 M16 9l-3 3 3 3");

    private static readonly Geometry SidebarClosedIcon = Geometry.Parse("M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2V5a2 2 0 0 1 2 -2z M9 3v18 M13 9l3 3 -3 3");

    private readonly PageSidebar _sidebar;

    public MainWindow()
    {
        const string LOG_IDENT = "AboutWindow::Ctor";
        InitializeComponent();
        NavigationSoundSuppressor.Attach(RootFrame);
        App.Logger.WriteLine(LOG_IDENT, "Initializing about window");
        _sidebar = new PageSidebar(AboutSidebar, SidebarResizer, this, SetSidebarIconsOnly, SaveSidebarWidth);
        _sidebar.Apply(App.Settings.Prop.AboutSidebarWidth);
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

    private void SetSidebarIconsOnly(bool iconsOnly)
    {
        RootNavigation.Tag = iconsOnly ? "icons" : "full";
        SidebarToggleIcon.Data = iconsOnly ? SidebarClosedIcon : SidebarOpenIcon;
    }

    private static void SaveSidebarWidth(double width)
    {
        App.Settings.Prop.AboutSidebarWidth = width;
        App.Settings.SaveDeferred();
    }

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        _sidebar.Toggle();
    }

    private void SidebarResizer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _sidebar.ResizerDown(e);
    }

    private void SidebarResizer_MouseMove(object sender, MouseEventArgs e)
    {
        _sidebar.ResizerMove(e);
    }

    private void SidebarResizer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _sidebar.ResizerUp();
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
