using System;
using System.Collections.Generic;
using Voidstrap.Enums;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

public static class LinuxRuntimeChoice
{
    public const string Sober = "sober";
    public const string Vinegar = "vinegar";
    public const string Rosemary = "rosemary";
    public const string Mocktail = "mocktail";

    private static string? _launchRuntime;

    public static string PlayerRuntime => NormalizePlayerRuntime(_launchRuntime ?? App.Settings?.Prop.LinuxPlayerRuntime);

    public static string Label(string runtime) =>
        runtime switch
        {
            Mocktail => "Mocktail",
            Rosemary => "Rosemary",
            _ => "Sober",
        };

    public static void UseForThisLaunch(string runtime) => _launchRuntime = runtime;

    public static async Task<string?> FindInstalledAlternativeAsync(LinuxPlatformHost host, CancellationToken cancellation)
    {
        string selected = PlayerRuntime;
        if (await IsInstalledAsync(host, selected, cancellation))
            return null;
        foreach (string runtime in new[] { Sober, Mocktail, Rosemary })
        {
            if (runtime != selected && NormalizePlayerRuntime(runtime) == runtime && await IsInstalledAsync(host, runtime, cancellation))
                return runtime;
        }
        return null;
    }

    private static async Task<bool> IsInstalledAsync(LinuxPlatformHost host, string runtime, CancellationToken cancellation)
    {
        if (runtime == Rosemary)
            return LinuxRosemary.InstalledRuntimeVersion is not null;
        host.SelectPlayerRuntime(runtime, App.Settings.Prop.MocktailExecutablePath);
        return (await host.PlayerRuntime.FindInstallationAsync(cancellation)).Capability.IsAvailable;
    }

    public static string PageRuntime => _pageRuntime ?? PlayerRuntime;

    public static bool UsesRosemary(LaunchMode mode)
    {
        if (!Platform.UsesLinuxHost || App.Settings?.Prop == null)
            return false;
        if (mode == LaunchMode.Player)
            return PlayerRuntime == Rosemary && Voidstrap.Platform.Linux.LinuxRosemary.IsSupportedHost;
        if (Platform.IsFreeBSD)
            return Voidstrap.Platform.Linux.LinuxRosemary.IsSupportedHost;
        string choice = mode == LaunchMode.Player ? App.Settings.Prop.LinuxPlayerRuntime : App.Settings.Prop.LinuxStudioRuntime;
        return string.Equals(choice, Rosemary, StringComparison.OrdinalIgnoreCase)
            && Voidstrap.Platform.Linux.LinuxRosemary.IsSupportedHost;
    }

    public static bool UsesMocktail(LaunchMode mode) =>
        Platform.UsesLinuxHost
        && mode == LaunchMode.Player
        && PlayerRuntime == Mocktail
        && Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsSupportedHost;

    public static bool PlayerUsesRosemary => UsesRosemary(LaunchMode.Player);

    public static bool PlayerUsesMocktail => UsesMocktail(LaunchMode.Player);

    private static bool? _pageUsesRosemary;
    private static string? _pageRuntime;

    public static bool PageUsesRosemary => _pageUsesRosemary ?? PlayerUsesRosemary;

    public static bool PageUsesMocktail => PageRuntime == Mocktail;

    public static void Select(LaunchMode mode, string runtime)
    {
        if (App.Settings?.Prop == null)
            return;
        _launchRuntime = null;
        if (mode == LaunchMode.Player)
            App.Settings.Prop.LinuxPlayerRuntime = NormalizePlayerRuntime(runtime);
        else
            App.Settings.Prop.LinuxStudioRuntime = string.Equals(runtime, Rosemary, StringComparison.OrdinalIgnoreCase)
                ? Rosemary
                : Vinegar;
        App.Settings.Save();
        _pageRuntime = mode == LaunchMode.Player ? NormalizePlayerRuntime(runtime) : null;
        _pageUsesRosemary = UsesRosemary(mode);
        if (Platform.RuntimeHost is LinuxPlatformHost host)
            host.SelectPlayerRuntime(mode == LaunchMode.Player ? NormalizePlayerRuntime(runtime) : PlayerRuntime, App.Settings.Prop.MocktailExecutablePath);
        Changed?.Invoke(null, EventArgs.Empty);
        PrefetchRosemary();
    }

    public static event EventHandler? Changed;

    private static int _prefetching;

    public static void PrefetchRosemary()
    {
        const string LOG_IDENT = "LinuxRuntimeChoice::PrefetchRosemary";
        if (!Platform.UsesLinuxHost || !Voidstrap.Platform.Linux.LinuxRosemary.IsSupportedHost || App.Settings?.Prop == null)
            return;
        bool player = UsesRosemary(LaunchMode.Player);
        bool studio = UsesRosemary(LaunchMode.Studio);
        if (!player && !studio || System.Threading.Interlocked.Exchange(ref _prefetching, 1) != 0)
            return;
        Voidstrap.Platform.Linux.LinuxRosemary.DownloadSegments = DownloadConfiguration.NormalizeSegments(
            App.Settings.Prop.MaxDownloadSegments
        );
        Voidstrap.Platform.Linux.RosemaryRobloxOptions options = new(
            App.Settings.Prop.IsChannelEnabled ? App.Settings.Prop.Channel : null
        );
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                List<Task<Voidstrap.Platform.OperationResult<string>>> work = [LinuxRosemary.EnsureRuntimeAsync(null)];
                if (
                    player
                    && Voidstrap.Platform.Linux.LinuxRosemary.RunningProcessIds(Voidstrap.Platform.Linux.RosemaryApplication.Player).Count
                        == 0
                )
                    work.Add(
                        Voidstrap.Platform.Linux.LinuxRosemary.EnsureRobloxAsync(
                            Voidstrap.Platform.Linux.RosemaryApplication.Player,
                            options,
                            null
                        )
                    );
                if (
                    studio
                    && Voidstrap.Platform.Linux.LinuxRosemary.RunningProcessIds(Voidstrap.Platform.Linux.RosemaryApplication.Studio).Count
                        == 0
                )
                    work.Add(
                        Voidstrap.Platform.Linux.LinuxRosemary.EnsureRobloxAsync(
                            Voidstrap.Platform.Linux.RosemaryApplication.Studio,
                            options,
                            null
                        )
                    );
                Voidstrap.Platform.OperationResult<string>[] results = await Task.WhenAll(work);
                var failures = results.Where(result => !result.Succeeded).ToArray();
                foreach (var failure in failures)
                    App.Logger?.WriteWarning(LOG_IDENT, failure.Failure?.Message ?? "Rosemary preparation failed");
                if (failures.Length == 0)
                    App.Logger?.WriteLine(LOG_IDENT, "Rosemary is ready in the background after " + clock.ElapsedMilliseconds + " ms");
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(
                    LOG_IDENT,
                    "The background Rosemary update did not finish: " + ex.Message
                );
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _prefetching, 0);
            }
        });
    }

    public static IReadOnlyDictionary<string, string> RosemaryEnvironment()
    {
        Dictionary<string, string> environment = new(StringComparer.Ordinal);
        Voidstrap.Models.Persistable.AppSettings? settings = App.Settings?.Prop;
        if (settings == null)
            return environment;
        string? presentationMode = settings.RosemarySwapInterval switch
        {
            "0" => "immediate",
            "1" => "fifo",
            "-1" => "fifo_relaxed",
            _ => null
        };
        if (presentationMode != null)
        {
            environment["ROSEMARY_SWAP_INTERVAL"] = settings.RosemarySwapInterval;
            environment["ROSEMARY_METAL_PRESENTATION_MODE"] = presentationMode;
        }
        ApplyRosemaryDisplaySettings(
            environment,
            settings.RosemaryDecorations,
            Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER"),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("DISPLAY")
        );
        environment["ROSEMARY_COMMAND_KEY"] = settings.RosemaryCommandKey is "ctrl" or "alt" ? settings.RosemaryCommandKey : "super";
        if (settings.RosemaryConfinePointer)
            environment["ROSEMARY_CONFINE_POINTER"] = "1";
        environment["ROSEMARY_PLAIN_CTRL_CLICK"] = settings.RosemaryPlainControlClick ? "1" : "0";
        if (settings.RosemaryForceOpenGl)
            environment["VK_DRIVER_FILES"] = "/dev/null";
        return environment;
    }

    internal static void ApplyRosemaryDisplaySettings(
        Dictionary<string, string> environment,
        string decorations,
        string? driver,
        string? waylandDisplay,
        string? x11Display
    )
    {
        bool server = string.Equals(decorations, "server", StringComparison.Ordinal);
        if (server)
        {
            if (string.IsNullOrWhiteSpace(driver))
            {
                if (!string.IsNullOrWhiteSpace(waylandDisplay))
                {
                    server = !string.IsNullOrWhiteSpace(x11Display);
                    if (server)
                        environment["SDL_VIDEO_DRIVER"] = "x11";
                }
            }
            else if (driver.Split(',', StringSplitOptions.TrimEntries).Contains("wayland", StringComparer.OrdinalIgnoreCase))
            {
                server = false;
            }
        }
        environment["ROSEMARY_DECORATIONS"] = server ? "server" : "client";
    }

    public static void SelectDefaults(bool rosemary)
    {
        SelectDefaults(rosemary ? Rosemary : Sober);
    }

    public static void SelectDefaults(string playerRuntime)
    {
        if (App.Settings?.Prop == null)
            return;
        string normalized = NormalizePlayerRuntime(playerRuntime);
        App.Settings.Prop.LinuxPlayerRuntime = normalized;
        App.Settings.Prop.LinuxStudioRuntime = normalized == Rosemary ? Rosemary : Vinegar;
        App.Settings.Save();
        _pageUsesRosemary = null;
        _pageRuntime = null;
        if (Platform.RuntimeHost is LinuxPlatformHost host)
            host.SelectPlayerRuntime(PlayerRuntime, App.Settings.Prop.MocktailExecutablePath);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static string NormalizePlayerRuntime(string? runtime)
    {
        if (string.Equals(runtime, Mocktail, StringComparison.OrdinalIgnoreCase)
            && Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsSupportedHost)
            return Mocktail;
        if (string.Equals(runtime, Rosemary, StringComparison.OrdinalIgnoreCase)
            && Voidstrap.Platform.Linux.LinuxRosemary.IsSupportedHost)
            return Rosemary;
        return Platform.IsFreeBSD && Voidstrap.Platform.Linux.LinuxRosemary.IsSupportedHost ? Rosemary : Sober;
    }
}
