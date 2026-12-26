using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class SpotifySignInDialog : WpfUiWindow
{
    private const string LoginUrl = "https://accounts.spotify.com/login?continue=https%3A%2F%2Fopen.spotify.com%2F";

    private const string LinuxLoginUrl = "https://accounts.spotify.com/en/login?continue=https%3A%2F%2Faccounts.spotify.com%2Fen%2Fstatus";

    private readonly DispatcherTimer _verifyTimer;

    private readonly WebViewHost _page;

    private bool _checking;

    private bool _completed;

    private bool _closed;

    public SpotifySignInDialog()
    {
        InitializeComponent();
        _page = new WebViewHost(SpotifyEngine.UserDataFolder, SpotifyEngine.Arguments, OpenLogin, ReleasePage, Close);
        Host.Content = _page;
        _verifyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _verifyTimer.Tick += VerifyTimer_Tick;
        Loaded += Dialog_Loaded;
        Closed += Dialog_Closed;
    }

    private void Dialog_Loaded(object sender, RoutedEventArgs e) => _ = _page.StartAsync();

    private Task OpenLogin(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.NewWindowRequested += Core_NewWindowRequested;
        core.SourceChanged += Core_SourceChanged;
        core.NavigationCompleted += Core_NavigationCompleted;
        core.Navigate(Voidstrap.Utility.Platform.UsesLinuxHost ? LinuxLoginUrl : LoginUrl);
        return Task.CompletedTask;
    }

    private void ReleasePage(CoreWebView2 core)
    {
        _verifyTimer.Stop();
        core.NewWindowRequested -= Core_NewWindowRequested;
        core.SourceChanged -= Core_SourceChanged;
        core.NavigationCompleted -= Core_NavigationCompleted;
    }

    private void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (sender is CoreWebView2 core && e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            core.Navigate(e.Uri);
    }

    private void Core_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        HandleSourceState(sender as CoreWebView2);
    }

    private void Core_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        HandleSourceState(sender as CoreWebView2);
    }

    private static bool IsSignedInLandingUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
            return false;
        if (string.Equals(parsed.Host, "open.spotify.com", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.Equals(parsed.Host, "accounts.spotify.com", StringComparison.OrdinalIgnoreCase))
            return false;
        string path = parsed.AbsolutePath.TrimEnd('/');
        return string.Equals(path, "/status", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/status", StringComparison.OrdinalIgnoreCase);
    }

    private void HandleSourceState(CoreWebView2? core)
    {
        if (_closed || _completed || core == null)
            return;

        if (IsSignedInLandingUri(core.Source))
        {
            if (!_verifyTimer.IsEnabled)
                _verifyTimer.Start();
            _ = PortableOverlay.RunAsync(this, CheckSignedInAsync);
        }
        else
        {
            _verifyTimer.Stop();
        }
    }

    private void VerifyTimer_Tick(object? sender, EventArgs e)
    {
        _ = PortableOverlay.RunAsync(this, CheckSignedInAsync);
    }

    private async Task CheckSignedInAsync()
    {
        const string LOG_IDENT = "SpotifySignInDialog::CheckSignedInAsync";
        if (_checking || _completed || _closed || _page.Core is not { } core)
            return;
        if (!IsSignedInLandingUri(core.Source))
            return;

        _checking = true;
        try
        {
            string result = await core.ExecuteScriptAsync(
                "(function(){if(location.hostname==='accounts.spotify.com'){return !!(document.querySelector('[data-testid=\"status-logged-in\"]')||document.querySelector('[data-testid=\"logout-btn-link\"]'));}var nav=!!document.querySelector('[data-testid=\"global-nav-bar\"]');var login=!!document.querySelector('[data-testid=\"login-button\"]');return nav&&!login;})()"
            );
            if (_closed || _completed || !string.Equals(result, "true", StringComparison.OrdinalIgnoreCase))
                return;

            _completed = true;
            _verifyTimer.Stop();
            await Task.Delay(400);
            App.Logger.WriteLine(LOG_IDENT, "Confirmed Spotify sign in");
            if (!_closed)
            {
                try
                {
                    DialogResult = true;
                }
                catch (InvalidOperationException)
                {
                    Close();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
        }
        finally
        {
            _checking = false;
        }
    }

    private void Dialog_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _verifyTimer.Stop();
        _verifyTimer.Tick -= VerifyTimer_Tick;
        Loaded -= Dialog_Loaded;
        Closed -= Dialog_Closed;
        _page.Dispose();
    }
}
