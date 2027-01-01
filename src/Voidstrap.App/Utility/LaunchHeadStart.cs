using Voidstrap.Integrations;
using Voidstrap.RobloxInterfaces;

namespace Voidstrap.Utility;

internal static class LaunchHeadStart
{
    private static readonly string[] FirstRobloxHosts =
    [
        "clientsettingscdn.roblox.com",
        "apis.roblox.com",
        "assetdelivery.roblox.com",
        "gamejoin.roblox.com",
        "www.roblox.com",
    ];

    private static readonly TimeSpan SearchLifetime = TimeSpan.FromSeconds(30);

    private static readonly Lock Sync = new();

    private static ServerSearch? _search;

    private sealed record ServerSearch(string Target, long StartedAt, Task<string> Result);

    public static void BeginBeforeSettings()
    {
        if (Platform.SupportsWindowsClient)
            _ = Task.Run(static () => Deployment.PrefetchAsync(Deployment.DefaultChannel, "WindowsPlayer"));
    }

    public static void Begin(LaunchMode mode, string target)
    {
        if (Platform.SupportsWindowsClient)
            _ = Task.Run(() => PrepareVersionAsync(mode));
        if (mode != LaunchMode.Player)
            return;
        _ = Task.Run(ResolveRobloxHostsAsync);
        _ = Task.Run(SkyboxCachePatch.BeginSearch);
        lock (Sync)
            _search = FindOrStartSearch(mode, target);
    }

    public static Task<string> TakeServerAsync(LaunchMode mode, string target)
    {
        lock (Sync)
        {
            ServerSearch search = FindOrStartSearch(mode, target);
            _search = null;
            return search.Result;
        }
    }

    private static ServerSearch FindOrStartSearch(LaunchMode mode, string target)
    {
        if (_search is { } search && search.Target == target && Stopwatch.GetElapsedTime(search.StartedAt) < SearchLifetime)
            return search;
        VoidstrapMatchmaker.ForgetLaunchSearch();
        return new ServerSearch(
            target,
            Stopwatch.GetTimestamp(),
            Task.Run(() => Bootstrapper.RewriteVoidstrapMatchmakerBeforeDispatchAsync(target, mode, CancellationToken.None))
        );
    }

    private static async Task PrepareVersionAsync(LaunchMode mode)
    {
        const string LOG_IDENT = "LaunchHeadStart::PrepareVersion";

        try
        {
            AppData.IAppData roblox = mode == LaunchMode.Player ? new AppData.RobloxPlayerData() : new AppData.RobloxStudioData();
            string channel = roblox is AppData.RobloxPlayerData { UseVng: true } ? Deployment.DefaultChannel : App.Settings.Prop.Channel;
            await Deployment.GetInfo(channel, binaryType: roblox.BinaryType).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The Roblox version is asked for again during the launch: " + ex.Message);
        }
    }

    private static async Task ResolveRobloxHostsAsync()
    {
        const string LOG_IDENT = "LaunchHeadStart::ResolveRobloxHosts";

        try
        {
            await Task.WhenAll(FirstRobloxHosts.Select(static host => Dns.GetHostAddressesAsync(host))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Not every Roblox server name could be looked up early: " + ex.Message);
        }
    }
}
