using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class WebViewHost(
    string folder,
    string arguments,
    Func<CoreWebView2, Task> attach,
    Action<CoreWebView2> detach,
    Action failed
) : Decorator, IDisposable
{
    private const int RestartsPerMinute = 3;

    private readonly RestartLimit _restarts = new(RestartsPerMinute);

    private WebView2? _view;

    private bool _disposed;

    public System.Drawing.Color PageBackground { get; init; } = System.Drawing.Color.FromArgb(0xFF, 0x12, 0x12, 0x12);

    public CoreWebView2? Core { get; private set; }

    public Task StartAsync() => PortableOverlay.RunAsync(this, OpenAsync);

    private async Task OpenAsync()
    {
        const string LOG_IDENT = "WebViewHost::OpenAsync";
        if (_disposed || _view != null)
            return;
        WebView2 view = new() { DefaultBackgroundColor = PageBackground };
        _view = view;
        Child = view;
        try
        {
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, folder, new CoreWebView2EnvironmentOptions(arguments));
            await WebViewStart.WhenFreeAsync(() => view.EnsureCoreWebView2Async(environment));
            if (!ReferenceEquals(_view, view) || view.CoreWebView2 is not { } core)
                return;
            Core = core;
            WebViewStart.KeepWindowOpen(view, core);
            core.ProcessFailed += Core_ProcessFailed;
            await attach(core);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_view, view))
                return;
            App.Logger.WriteWarning(LOG_IDENT, $"A web page could not start: {ex.GetType().Name}, 0x{ex.HResult:X8}, {ex.Message}");
            Fail();
        }
    }

    private void Core_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        const string LOG_IDENT = "WebViewHost::Core_ProcessFailed";
        App.Logger.WriteWarning(LOG_IDENT, $"A web page process failed: {e.ProcessFailedKind}, {e.Reason}, exit code {e.ExitCode}");
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                Dispatcher.BeginInvoke(new Action(Restart));
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                Dispatcher.BeginInvoke(new Action(Reload));
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                _ = RestartIfHungAsync();
                break;
        }
    }

    private void Reload()
    {
        if (Core == null)
            return;
        if (_restarts.TryUse())
            Core.Reload();
        else
            Fail();
    }

    private void Restart()
    {
        if (_disposed)
            return;
        if (!_restarts.TryUse())
        {
            Fail();
            return;
        }
        Close();
        _ = StartAsync();
    }

    private async Task RestartIfHungAsync()
    {
        const string LOG_IDENT = "WebViewHost::RestartIfHungAsync";
        CoreWebView2? core = Core;
        if (core == null || !await WebViewStart.IsHungAsync(core) || !ReferenceEquals(Core, core))
            return;
        App.Logger.WriteWarning(LOG_IDENT, "The web page stopped answering, it is opened again");
        Restart();
    }

    private void Fail()
    {
        Close();
        failed();
    }

    private void Close()
    {
        WebView2? view = _view;
        CoreWebView2? core = Core;
        _view = null;
        Core = null;
        Child = null;
        if (core != null)
            LetGo(core);
        view?.Dispose();
    }

    private void LetGo(CoreWebView2 core)
    {
        const string LOG_IDENT = "WebViewHost::LetGo";
        try
        {
            core.ProcessFailed -= Core_ProcessFailed;
            detach(core);
        }
        catch (InvalidOperationException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The browser was already gone, its page went with it");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Close();
        GC.SuppressFinalize(this);
    }
}
