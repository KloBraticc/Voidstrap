using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Voidstrap.Integrations.Plugins;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings;

public partial class MainWindow
{
    private static readonly TimeSpan PageOpenTimeout = TimeSpan.FromSeconds(10);

    private Page? _hostPage;

    private CancellationTokenSource? _openPageCts;

    public bool Navigate(Type pageType)
    {
        if (!Voidstrap.Utility.Platform.IsWindows && (pageType == typeof(DownloadsPage) || (pageType == typeof(ExtensionPage) && !Voidstrap.Utility.Platform.UsesLinuxHost)))
            return false;
        return ReturnToHostPage(pageType) || RootNavigation.Navigate(pageType);
    }

    internal bool OpenPage(AppPage page, Action<Page>? then = null) =>
        OpenPage(page, (shown, _) =>
        {
            then?.Invoke(shown);
            return Task.CompletedTask;
        });

    internal bool OpenPage(AppPage page, Func<Page, CancellationToken, Task> then)
    {
        if (_isClosed || !page.IsAvailable)
            return false;
        CancelPageOpening();
        _openPageCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.SafeToken());
        _ = OpenPageAsync(page, then, _openPageCts.Token);
        return true;
    }

    internal void ShowPrivateServersPage() => ShowPage(ref _privateServersPage);

    internal void ShowAccountsPage() => ShowPage(ref _accountsPage);

    internal LibraryPage ShowLibraryPage() => ShowPage(ref _libraryPage);

    internal VoidstrapModsPage ShowVoidstrapModsPage() => ShowPage(ref _voidstrapModsPage);

    public void ShowRobloxNews() => ShowPage(ref _robloxNewsPage);

    internal void OpenEffectsPage() => ShowPage(ref _effectsPage);

    internal void OpenThemeEditorPage() => ShowPage(ref _themeEditorPage);

    internal void OpenRecordingsPage()
    {
        PagesMenuPopup.IsOpen = false;
        ShowPage(ref _recordingsPage).ShowList();
    }

    internal void OpenModPacksPage()
    {
        PagesMenuPopup.IsOpen = false;
        ShowPage(ref _modPacksPage);
    }

    public void NavigateFromPlugin(string target, string? plugin = null)
    {
        string wanted = target.Trim();
        bool isModTarget = wanted.StartsWith("mod:", StringComparison.OrdinalIgnoreCase);
        if (isModTarget)
            wanted = wanted[4..];
        IEnumerable<PluginSidebar.ModPageInfo> modPages = PluginSidebar.GetModPages();
        if (isModTarget)
            modPages = modPages.Concat(PluginModPages.GetEntries().Select(ToPageInfo));
        PluginSidebar.ModPageInfo? modPage = modPages.FirstOrDefault(page =>
            string.Equals(page.Id, wanted, StringComparison.OrdinalIgnoreCase) && (isModTarget || string.Equals(page.Plugin, plugin, StringComparison.OrdinalIgnoreCase))
            || isModTarget && (string.Equals(page.Plugin + ":" + page.Id, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(page.Key, wanted, StringComparison.OrdinalIgnoreCase))
        );
        if (modPage != null)
            OpenModCustomPage(modPage);
        else if (AppPages.Find(wanted) is { } page)
            OpenPage(page);
    }

    private T ShowPage<T>(ref T? page)
        where T : Page, new()
    {
        page ??= new T();
        if (!ReferenceEquals(RootFrame.Content, page))
            RootNavigation.NavigateExternal(page);
        return page;
    }

    private void CancelPageOpening()
    {
        _openPageCts?.Cancel();
        _openPageCts?.Dispose();
        _openPageCts = null;
    }

    private async Task OpenPageAsync(AppPage page, Func<Page, CancellationToken, Task> then, CancellationToken token)
    {
        const string LOG_IDENT = "MainWindow::OpenPageAsync";
        try
        {
            if (await ShowPageAsync(page, token) is { } shown)
                await then(shown, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, page.Name + " could not be opened: " + ex.Message);
        }
    }

    private async Task<Page?> ShowPageAsync(AppPage page, CancellationToken token)
    {
        if (!typeof(Page).IsAssignableFrom(page.Type))
        {
            page.Open?.Invoke(this);
            return null;
        }
        if (page.Open != null)
            return await WaitForPageAsync(page.Type, () => page.Open(this), token);
        if (RootFrame.Content is Page { IsLoaded: true } current && current.GetType() == page.Type)
            return current;
        if (page.Host == null)
            return await WaitForPageAsync(page.Type, () => Navigate(page.Type), token);
        return AppPages.Find(page.Host) is { } host && await ShowPageAsync(host, token) is ISubPageHost shown
            ? await WaitForPageAsync(page.Type, () => shown.OpenSubPage(page.Type), token)
            : null;
    }

    private async Task<Page?> WaitForPageAsync(Type type, Action open, CancellationToken token)
    {
        TaskCompletionSource<Page?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Page? waiting = null;
        RootFrame.Navigated += Navigated;
        try
        {
            open();
            Check(RootFrame.Content);
            return await result.Task.WaitAsync(PageOpenTimeout, token);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            RootFrame.Navigated -= Navigated;
            if (waiting != null)
                waiting.Loaded -= PageLoaded;
        }

        void Navigated(object sender, NavigationEventArgs e)
        {
            if (!Check(e.Content))
                result.TrySetResult(null);
        }

        bool Check(object? content)
        {
            if (content is not Page page || page.GetType() != type)
                return false;
            if (page.IsLoaded)
            {
                result.TrySetResult(page);
                return true;
            }
            if (waiting != null)
                waiting.Loaded -= PageLoaded;
            waiting = page;
            page.Loaded += PageLoaded;
            return true;
        }

        void PageLoaded(object sender, RoutedEventArgs e) => result.TrySetResult(waiting);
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
