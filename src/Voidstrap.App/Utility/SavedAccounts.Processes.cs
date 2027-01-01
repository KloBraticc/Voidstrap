using System.ComponentModel;
using Voidstrap.Core;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

public static partial class SavedAccounts
{
    private static readonly string[] RobloxProcessNames =
    {
        "RobloxPlayerBeta",
        "RobloxStudioBeta",
        "RobloxPlayer",
        "RobloxStudio",
        "Roblox",
    };

    private static readonly string[] LinuxRobloxProcessNames = { "sober", "Sober", "org.vinegarhq.Sober", "mocktail", "space.bigrat.mocktail" };

    private const int LinuxProcessCommMaxLength = 15;

    private static readonly HashSet<string> LinuxRobloxCommNames = RobloxProcessNames.Concat(LinuxRobloxProcessNames)
        .Select(static name => name[..Math.Min(name.Length, LinuxProcessCommMaxLength)])
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsRobloxRunning()
    {
        if (Platform.IsMacOS)
        {
            MacRobloxProcesses.Snapshot snapshot = MacRobloxProcesses.Scan();
            if (!snapshot.GameRunning && snapshot.MenuBarHelpers.Count > 0)
                MacRobloxProcesses.CloseIdleMenuBarHelpers();
            return snapshot.GameRunning || ProcessesRunning("RobloxStudio");
        }
        if (UsesRosemaryAccountStore && LinuxRosemary.IsPlayerRunning)
            return true;
        if (
            Platform.UsesLinuxHost
            && (
                LinuxMocktailRuntimeProvider.IsMocktailRunningNow()
                || LinuxSoberProcessProbe.IsRunningNow()
            )
        )
            return true;
        if (OperatingSystem.IsLinux())
        {
            return UnixSystem.ProcessIds().Any(static processId =>
                UnixSystem.ProcessName(processId) is { } name
                && LinuxRobloxCommNames.Contains(name)
                && UnixSystem.StartTag(processId) is not null);
        }
        IEnumerable<string> names = Platform.UsesLinuxHost ? RobloxProcessNames.Concat(LinuxRobloxProcessNames) : RobloxProcessNames;
        return names.Any(ProcessesRunning);
    }

    public static async Task<bool> CloseRobloxAsync()
    {
        const string LOG_IDENT = "SavedAccounts::CloseRobloxAsync";
        if (UsesRosemaryAccountStore)
        {
            bool playerClosed = await LinuxRosemary.CloseAsync(RosemaryApplication.Player).ConfigureAwait(false);
            bool studioClosed = await LinuxRosemary.CloseAsync(RosemaryApplication.Studio).ConfigureAwait(false);
            if (!playerClosed || !studioClosed)
                return false;
        }
        if (Platform.UsesLinuxHost && LinuxMocktailRuntimeProvider.IsMocktailRunningNow())
        {
            if (!await LinuxMocktailRuntimeProvider.TryCloseMocktailAsync().ConfigureAwait(false))
                return false;
        }
        IEnumerable<string> names = Platform.UsesLinuxHost ? RobloxProcessNames.Concat(LinuxRobloxProcessNames) : RobloxProcessNames;
        foreach (string name in names)
        {
            Process[] processes = Array.Empty<Process>();
            try
            {
                processes = Process.GetProcessesByName(name);
                foreach (Process process in processes.Where(IsAlive))
                {
                    try
                    {
                        if (!TryCloseStudioSafely(process))
                            process.Kill(true);
                    }
                    catch (Exception ex)
                        when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        App.Logger?.WriteWarning(LOG_IDENT, "A Roblox process could not be closed: " + ex.Message);
                    }
                }
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }
        for (int i = 0; i < 20 && IsRobloxRunning(); i++)
            await Task.Delay(250).ConfigureAwait(false);
        return !IsRobloxRunning();
    }

    private static bool TryCloseStudioSafely(Process process) =>
        OperatingSystem.IsWindows()
        && string.Equals(process.ProcessName, App.RobloxStudioAppName, StringComparison.OrdinalIgnoreCase)
        && process.CloseMainWindow();

    private static bool ProcessesRunning(string name)
    {
        Process[] processes = Array.Empty<Process>();
        try
        {
            processes = Process.GetProcessesByName(name);
            return processes.Any(IsAlive);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return false;
        }
        finally
        {
            foreach (Process process in processes)
                process.Dispose();
        }
    }

    private static bool IsAlive(Process process)
    {
        try
        {
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}
