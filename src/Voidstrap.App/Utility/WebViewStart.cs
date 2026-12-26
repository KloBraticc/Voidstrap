using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
#if !CROSSPLAT
using System.Reflection;
#endif

namespace Voidstrap.Utility;

internal static class WebViewStart
{
    private const int FolderBusy = unchecked((int)0x8007139F);

    private const int BusyAttempts = 20;

    private static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan HungLimit = TimeSpan.FromSeconds(20);

    public static async Task<T> WhenFreeAsync<T>(Func<Task<T>> start)
    {
        const string LOG_IDENT = "WebViewStart::WhenFreeAsync";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await start();
            }
            catch (COMException ex) when (ex.HResult == FolderBusy && attempt < BusyAttempts)
            {
                if (attempt == 1)
                    App.Logger.WriteLine(LOG_IDENT, "An older browser process still uses this web data folder, waiting for it to close");
                await Task.Delay(BusyDelay);
            }
        }
    }

    public static Task WhenFreeAsync(Func<Task> start) =>
        WhenFreeAsync(async () =>
        {
            await start();
            return true;
        });

    public static void KeepWindowOpen(WebView2 view, CoreWebView2 core)
    {
#if !CROSSPLAT
        const string LOG_IDENT = "WebViewStart::KeepWindowOpen";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        object? inner = typeof(WebView2).GetField("m_webview2Base", Hidden)?.GetValue(view);
        MethodInfo? closeWindow = inner?.GetType().GetMethod("CoreWebView2_WindowCloseRequested", Hidden);
        if (closeWindow == null)
            App.Logger.WriteLine(LOG_IDENT, "The web view control changed, a page can close the window around it");
        else
            core.WindowCloseRequested -= closeWindow.CreateDelegate<EventHandler<object>>(inner);
#endif
    }

    public static async Task<bool> IsHungAsync(CoreWebView2 core)
    {
        try
        {
            await core.ExecuteScriptAsync("0").WaitAsync(HungLimit);
            return false;
        }
        catch (TimeoutException)
        {
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            return false;
        }
    }
}
