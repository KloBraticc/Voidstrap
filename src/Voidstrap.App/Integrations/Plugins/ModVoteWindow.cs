#if !CROSSPLAT
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
#endif

namespace Voidstrap.Integrations.Plugins;

internal static class ModVoteWindow
{
#if !CROSSPLAT
    private const double WindowWidth = 420;

    private const double WindowHeight = 460;

    private static string DataFolder => Path.Combine(Paths.Cache, "ModVoteWeb");
#endif

    public static void Show(string modId, int vote, Action<ModVotes.Tally?, int> done) =>
        Open(ModVotes.VoteUrl(modId, vote), (result, error) =>
        {
            ModVotes.Tally? tally = result != null ? ModVotes.ReadTally(result) : null;
            done(tally, result != null && tally == null ? 503 : error);
        });

    public static void Open(string url, Action<IReadOnlyDictionary<string, string>?, int> done)
    {
#if CROSSPLAT
        Utilities.OpenWebLink(url);
        done(null, -1);
#else
        new VoteWindow(url, done)
        {
            Title = App.ProjectName,
            Width = WindowWidth,
            Height = WindowHeight,
            ResizeMode = ResizeMode.NoResize,
            Owner = Application.Current?.MainWindow is { IsVisible: true } owner ? owner : null,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        }.Show();
#endif
    }

#if !CROSSPLAT
    private sealed class VoteWindow : Window
    {
        private readonly string _start;

        private readonly Action<IReadOnlyDictionary<string, string>?, int> _done;

        private readonly WebView2 _view = new();

        private CoreWebView2? _core;

        private bool _finished;

        public VoteWindow(string start, Action<IReadOnlyDictionary<string, string>?, int> done)
        {
            _start = start;
            _done = done;
            Content = _view;
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            const string LOG_IDENT = "ModVoteWindow::OnLoaded";
            try
            {
                Directory.CreateDirectory(DataFolder);
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, DataFolder, new CoreWebView2EnvironmentOptions("--disable-sync --disable-extensions --no-first-run --no-default-browser-check"));
                await _view.EnsureCoreWebView2Async(environment);
                if (_finished)
                    return;
                _core = _view.CoreWebView2;
                CoreWebView2Settings settings = _core.Settings;
                settings.AreDevToolsEnabled = false;
                settings.AreHostObjectsAllowed = false;
                settings.IsWebMessageEnabled = false;
                settings.IsPasswordAutosaveEnabled = false;
                settings.IsGeneralAutofillEnabled = false;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;
                settings.IsStatusBarEnabled = false;
                settings.IsZoomControlEnabled = false;
                _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 11, 13);
                _core.NavigationStarting += OnNavigationStarting;
                _core.FrameNavigationStarting += OnFrameNavigationStarting;
                _core.NewWindowRequested += OnNewWindow;
                _core.DownloadStarting += OnDownload;
                _core.PermissionRequested += OnPermission;
                _core.Navigate(_start);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "The vote window could not start: " + ex.Message);
                Finish(null, 503);
            }
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (ModVotes.TryReadResult(e.Uri, out IReadOnlyDictionary<string, string>? result, out int error))
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(() => Finish(result, error)));
                return;
            }
            if (!ModVotes.IsWebsite(e.Uri))
                e.Cancel = true;
        }

        private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!ModVotes.IsAllowedFrame(e.Uri))
                e.Cancel = true;
        }

        private void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e) => e.Handled = true;

        private void OnDownload(object? sender, CoreWebView2DownloadStartingEventArgs e) => e.Cancel = true;

        private void OnPermission(object? sender, CoreWebView2PermissionRequestedEventArgs e) => e.State = CoreWebView2PermissionState.Deny;

        private void Finish(IReadOnlyDictionary<string, string>? result, int error)
        {
            if (_finished)
                return;
            _finished = true;
            _done(result, error);
            Close();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            Loaded -= OnLoaded;
            Closed -= OnClosed;
            if (_core != null)
            {
                _core.NavigationStarting -= OnNavigationStarting;
                _core.FrameNavigationStarting -= OnFrameNavigationStarting;
                _core.NewWindowRequested -= OnNewWindow;
                _core.DownloadStarting -= OnDownload;
                _core.PermissionRequested -= OnPermission;
                _core = null;
            }
            _view.Dispose();
            if (!_finished)
            {
                _finished = true;
                _done(null, 0);
            }
        }
    }
#endif
}
