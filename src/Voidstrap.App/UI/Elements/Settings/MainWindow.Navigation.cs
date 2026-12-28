using System.Windows;
using System.Windows.Controls;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings;

public partial class MainWindow
{
    private Page? _hostPage;

    public bool Navigate(Type pageType)
    {
        if (!Voidstrap.Utility.Platform.IsWindows && (pageType == typeof(DownloadsPage) || (pageType == typeof(ExtensionPage) && !Voidstrap.Utility.Platform.UsesLinuxHost)))
            return false;
        return ReturnToHostPage(pageType) || RootNavigation.Navigate(pageType);
    }

    private void TrackHostPage(object? content, bool openedByPage)
    {
        if (!openedByPage || ReferenceEquals(content, _hostPage))
            _hostPage = null;
        else
            _hostPage ??= _navHistoryCurrent as Page;
    }

    private bool ReturnToHostPage(Type? pageType)
    {
        if (_hostPage is not { } host || host.GetType() != pageType)
            return false;
        _hostPage = null;
        return RootNavigation.NavigateExternal(host);
    }

    private void SidebarItem_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is NavigationItem item)
            ReturnToHostPage(item.PageType);
    }
}
