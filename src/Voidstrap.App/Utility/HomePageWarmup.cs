using System;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.UI.ViewModels.Pages;

namespace Voidstrap.Utility;

internal static class HomePageWarmup
{
    private static int _started;

    public static void Start(CancellationToken token)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        _ = Task.Run(() => RunAsync(token));
    }

    private static async Task RunAsync(CancellationToken token)
    {
        const string LOG_IDENT = "HomePageWarmup::RunAsync";
        try
        {
            HomePageViewModel.Preload();
            int delay = Platform.UsesPortableUi ? 2500 : 1500;
            await Task.Delay(delay, token).ConfigureAwait(false);
            bool ready = await HomePageViewModel.WarmCachesAsync(token).ConfigureAwait(false);
            App.Logger.WriteLine(
                LOG_IDENT,
                ready ? "The homepage caches are ready" : "The homepage keeps its saved content"
            );
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The homepage warm up stopped: " + ex.Message);
        }
    }
}
