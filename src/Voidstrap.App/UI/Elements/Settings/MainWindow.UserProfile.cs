using System.Windows;
using System.Windows.Threading;
using Voidstrap.UI.Elements.Settings.Pages;

namespace Voidstrap.UI.Elements.Settings;

public partial class MainWindow
{
    private const int MaxProfilePages = 8;

    private readonly List<UserProfilePage> _profilePages = new();

    internal static bool TryShowProfileLink(string? url)
    {
        const string LOG_IDENT = "MainWindow::TryShowProfileLink";
        if (!RobloxProfileLink.TryRead(url, out long userId) || Application.Current is not { } application || application.Dispatcher.HasShutdownStarted)
            return false;
        try
        {
            return application.Dispatcher.CheckAccess() ? TryShowProfile(userId) : application.Dispatcher.Invoke(() => TryShowProfile(userId));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The profile opens in the browser instead: " + ex.Message);
            return false;
        }
    }

    private static bool TryShowProfile(long userId)
    {
        MainWindow? window = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(static open => open.CanShowProfile);
        if (window == null)
            return false;
        Window? top = LinuxDialogOwnership.TopDialog;
        if (top == null || ReferenceEquals(top, window))
        {
            window.ShowUserProfile(userId, null);
            return true;
        }
        if (top is not Voidstrap.UI.Elements.About.MainWindow about)
            return false;
        about.Close();
        window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => window.ShowUserProfile(userId, null));
        return true;
    }

    private bool CanShowProfile => !_isClosed && IsLoaded && IsVisible;

    internal void ShowUserProfile(long userId, string? name)
    {
        const string LOG_IDENT = "MainWindow::ShowUserProfile";
        if (_isClosed || userId <= 0)
            return;
        CloseActiveModal();
        CloseTopBarMenus();
        if (WindowState == System.Windows.WindowState.Minimized)
            WindowState = System.Windows.WindowState.Normal;
        if (!IsActive)
            Activate();
        object? current = RootFrame.Content;
        if (current is UserProfilePage shown && shown.UserId == userId)
        {
            shown.Reload();
            return;
        }
        UserProfilePage page = new(userId, name, current, PageBreadcrumb.HasSubPage ? PageBreadcrumb.SubPage : PageBreadcrumb.Current);
        _profilePages.Add(page);
        if (_profilePages.Count > MaxProfilePages)
            _profilePages.RemoveAt(0);
        if (!RootNavigation.NavigateExternal(page))
        {
            _profilePages.Remove(page);
            App.Logger.WriteWarning(LOG_IDENT, "The profile page could not be opened");
        }
    }

    internal void LeaveUserProfile(UserProfilePage page)
    {
        if (_isClosed)
            return;
        if (page.Origin?.TryGetTarget(out object? origin) == true && !IsDiscardedPage(origin))
            RootNavigation.NavigateExternal(origin);
        else if (page.OriginUserId > 0)
            ShowUserProfile(page.OriginUserId, null);
        else
            RootNavigation.Navigate(page.OriginType is { } type && GetSidebarPageNames().ContainsKey(type) ? type : typeof(HomePage));
    }

    internal void ShowFriendChat(long userId)
    {
        ShowFriendsPage().OpenChat(userId);
    }
}
