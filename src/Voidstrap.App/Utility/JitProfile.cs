using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Voidstrap.Utility;

internal static class JitProfile
{
    private static int _started;

    [ModuleInitializer]
    internal static void StartFromLoader() => Start(Environment.GetCommandLineArgs());

    internal static void Start(string[] args)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;
        string? profile = Name(args);
        if (profile == null)
            return;
        try
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Voidstrap",
                "JitProfile"
            );
            Directory.CreateDirectory(root);
            DeleteLegacy(root);
            System.Runtime.ProfileOptimization.SetProfileRoot(root);
            System.Runtime.ProfileOptimization.StartProfile(profile + ".jitprofile");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string? Name(string[] args)
    {
        string[] flags = args
            .Where(static arg => arg.Length > 1 && arg[0] == '-')
            .Select(static arg => arg[1..].ToLowerInvariant())
            .ToArray();
        if (flags.Contains("watcher"))
            return "Watcher";
        if (flags.Contains("studio") || args.Any(static arg => arg.StartsWith("roblox-studio", StringComparison.OrdinalIgnoreCase)))
            return "Studio";
        if (flags.Contains("player") || args.Any(static arg => arg.StartsWith("roblox", StringComparison.OrdinalIgnoreCase)))
            return "Player";
        if (flags.Length == 0 || flags.Any(static flag => flag is "menu" or "settings" or "preferences"))
            return "Menu";
        return null;
    }

    private static void DeleteLegacy(string root)
    {
        try
        {
            File.Delete(Path.Combine(root, "Startup.jitprofile"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
