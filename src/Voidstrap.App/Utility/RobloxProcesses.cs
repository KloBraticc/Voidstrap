using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Voidstrap.Utility;

internal static class RobloxProcesses
{
    private static readonly string[] LinuxPlayerNames = ["sober", "Sober", "org.vinegarhq.Sober", "mocktail", "Mocktail", "space.bigrat.mocktail"];

    public static List<Process> Player()
    {
        if (Platform.IsMacOS)
        {
            List<Process> all = Process.GetProcessesByName(Platform.RobloxPlayerProcessName).ToList();
            if (all.Count == 0 || MacRobloxProcesses.IsGameRunning())
                return all;
            all.ForEach(process => process.Dispose());
            return [];
        }
        IEnumerable<string> names = Platform.UsesLinuxHost ? LinuxPlayerNames.Append(Platform.RobloxPlayerProcessName) : [Platform.RobloxPlayerProcessName];
        List<Process> list = names.SelectMany(Process.GetProcessesByName).ToList();
        if (Platform.UsesLinuxHost)
        {
            HashSet<int> seen = new(list.Select(static p => p.Id));
            foreach (int pid in Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.GetMocktailProcessIds())
            {
                if (!seen.Add(pid))
                    continue;
                try
                {
                    list.Add(Process.GetProcessById(pid));
                }
                catch
                {
                }
            }
        }
        return list;
    }

    public static List<Process> Studio() => Process.GetProcessesByName(Platform.RobloxStudioProcessName).ToList();

    public static bool PlayerRunning() => AnyAndDispose(Player());

    public static bool StudioRunning() => AnyAndDispose(Studio());

    internal static Task<bool> WaitForExitAsync(Process process, TimeSpan timeout, CancellationToken token) =>
        Task.Run(() => process.WaitForExit(timeout), token);

    private static bool AnyAndDispose(List<Process> processes)
    {
        bool running = processes.Count > 0;
        processes.ForEach(process => process.Dispose());
        return running;
    }
}
