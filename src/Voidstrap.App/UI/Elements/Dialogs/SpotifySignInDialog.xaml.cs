using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Base;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class SpotifySignInDialog : WpfUiWindow
{
    private const string LoginUrl = "https://accounts.spotify.com/login?continue=https%3A%2F%2Fopen.spotify.com%2F";

    private const string LinuxLoginUrl = "https://accounts.spotify.com/en/login?continue=https%3A%2F%2Faccounts.spotify.com%2Fen%2Fstatus";

    private readonly DispatcherTimer _verifyTimer;

    private WebView2? _view;

    private bool _checking;

    private bool _completed;

    private bool _closed;

    public SpotifySignInDialog()
    {
        InitializeComponent();
        _verifyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _verifyTimer.Tick += VerifyTimer_Tick;
        Loaded += Dialog_Loaded;
        Closed += Dialog_Closed;
    }

    private async void Dialog_Loaded(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, InitializeViewAsync);

    private async Task InitializeViewAsync()
    {
        try
        {
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, SpotifyEngine.UserDataFolder, new CoreWebView2EnvironmentOptions(SpotifyEngine.Arguments));
            if (_closed)
                return;
            _view = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x12, 0x12, 0x12),
            };
            Host.Content = _view;
            await _view.EnsureCoreWebView2Async(environment);
            if (_closed || _view.CoreWebView2 == null)
                return;
            _view.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _view.CoreWebView2.NewWindowRequested += Core_NewWindowRequested;
            _view.CoreWebView2.SourceChanged += Core_SourceChanged;
            _view.CoreWebView2.NavigationCompleted += Core_NavigationCompleted;
            _view.CoreWebView2.Navigate(Voidstrap.Utility.Platform.UsesLinuxHost ? LinuxLoginUrl : LoginUrl);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SpotifySignInDialog::Dialog_Loaded", "The sign in window could not start: " + ex.GetType().Name);
            Close();
        }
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
        if (_checking || _completed || _closed || _view?.CoreWebView2 is not { } core)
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
        if (_view?.CoreWebView2 is { } core)
        {
            core.NewWindowRequested -= Core_NewWindowRequested;
            core.SourceChanged -= Core_SourceChanged;
            core.NavigationCompleted -= Core_NavigationCompleted;
        }
        _view?.Dispose();
    }
}
