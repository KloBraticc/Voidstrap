using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.Elements.Overlay;

public partial class RobloxSignInWindow
{
    private const string LoginUrl = "https://www.roblox.com/login";

    private const string SignUpUrl = "https://www.roblox.com/signup";

    private const int ProfileDeleteAttempts = 10;

    private static readonly TimeSpan ProfileDeleteRetryDelay = TimeSpan.FromSeconds(1);

    private readonly DispatcherTimer _pollTimer;

    private readonly string _dataFolder;

    private readonly WebViewHost _page;

    private string _url;

    private bool _checking;

    private bool _closed;

    public string? Cookie { get; private set; }

    private RobloxSignInWindow(bool signUp)
    {
        InitializeComponent();
        _url = signUp ? SignUpUrl : LoginUrl;
        string root = Path.Combine(Paths.Cache, "AccountSignIn");
        DeleteStaleProfiles(root);
        _dataFolder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        _page = new WebViewHost(_dataFolder, RenderAcceleration.ApplyToBrowserArguments(string.Empty), OpenPage, ReleasePage, ShowFailure);
        Host.Content = _page;
        _pollTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.0) };
        _pollTimer.Tick += OnPollTick;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    public static string? Prompt(bool signUp)
    {
        RobloxSignInWindow window = new RobloxSignInWindow(signUp);
        window.ShowOwnedDialog();
        return window.Cookie;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _ = _page.StartAsync();
    }

    private Task OpenPage(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.Navigate(_url);
        _pollTimer.Start();
        return Task.CompletedTask;
    }

    private void ReleasePage(CoreWebView2 core)
    {
        _pollTimer.Stop();
        _checking = false;
        core.NavigationStarting -= OnNavigationStarting;
        core.NavigationCompleted -= OnNavigationCompleted;
        core.NewWindowRequested -= OnNewWindowRequested;
    }

    private void ShowFailure() => StatusText.Text = Strings.Accounts_SignIn_BrowserFailed;

    private void LogIn_Click(object sender, RoutedEventArgs e) => Open(LoginUrl);

    private void SignUp_Click(object sender, RoutedEventArgs e) => Open(SignUpUrl);

    private void Open(string url)
    {
        _url = url;
        if (_page.Core is { } core)
            core.Navigate(url);
        else
            _ = _page.StartAsync();
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri? uri) && !RobloxCookie.IsRobloxUrl(uri))
        {
            e.Cancel = true;
            Utilities.OpenWebLink(e.Uri);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri? uri) && RobloxCookie.IsRobloxUrl(uri))
            _page.Core?.Navigate(e.Uri);
        else
            Utilities.OpenWebLink(e.Uri);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) => _ = CheckCookieAsync();

    private void OnPollTick(object? sender, EventArgs e) => _ = CheckCookieAsync();

    private async Task CheckCookieAsync()
    {
        const string LOG_IDENT = "RobloxSignInWindow::CheckCookieAsync";
        if (_checking || _closed || _page.Core is not { } core)
            return;
        _checking = true;
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync("https://www.roblox.com");
            string? value = cookies.FirstOrDefault(c => c.Name == ".ROBLOSECURITY")?.Value;
            if (string.IsNullOrEmpty(value) || _closed)
                return;
            StatusText.Text = Strings.Accounts_SignIn_Verifying;
            RobloxAccount? account = await RobloxCookie.GetAccountAsync(value);
            if (account == null || _closed)
                return;
            _pollTimer.Stop();
            Cookie = value;
            App.Logger?.WriteLine(LOG_IDENT, "Captured a Roblox sign in from the browser");
            Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The sign in cookie check failed: " + ex.Message);
        }
        finally
        {
            _checking = false;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        Closed -= OnClosed;
        _pollTimer.Stop();
        _pollTimer.Tick -= OnPollTick;
        try
        {
            _page.Core?.CookieManager.DeleteAllCookies();
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
        }
        _page.Dispose();
        _ = DeleteProfileAfterCloseAsync(_dataFolder);
    }

    private static async Task DeleteProfileAfterCloseAsync(string folder)
    {
        for (int attempt = 0; attempt < ProfileDeleteAttempts && !TryDeleteProfile(folder); attempt++)
            await Task.Delay(ProfileDeleteRetryDelay).ConfigureAwait(false);
    }

    private static void DeleteStaleProfiles(string root)
    {
        if (!Directory.Exists(root))
            return;
        foreach (string folder in Directory.EnumerateDirectories(root))
            TryDeleteProfile(folder);
    }

    private static bool TryDeleteProfile(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
