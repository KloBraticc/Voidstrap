using Voidstrap.AppData;

namespace Voidstrap.Utility;

internal static class RobloxClientFolder
{
    public static string? Find()
    {
        if (Platform.UsesLinuxHost)
            return FindSoberClient();
        if (Platform.IsMacOS)
            return MacRobloxBundle.Find() is { } bundle ? Path.Combine(bundle, "Contents", "Resources") : null;
        RobloxPlayerData player = new();
        if (CommonAppData.IsVersionGuidValid(player.State.VersionGuid) && HasClient(player.Directory))
            return player.Directory;
        return NewestFolder(player.VersionsRoot, static folder => CommonAppData.IsVersionGuidValid(Path.GetFileName(folder)) && HasClient(folder));
    }

    private static string? FindSoberClient() => NewestFolder(Bootstrapper.SoberClientRoot, static folder => File.Exists(folder + ".complete"));

    private static bool HasClient(string folder) => File.Exists(Path.Combine(folder, App.RobloxPlayerAppName + ".exe"));

    private static string? NewestFolder(string root, Func<string, bool> accepts)
    {
        try
        {
            return Directory.Exists(root) ? Directory.GetDirectories(root).Where(accepts).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning("RobloxClientFolder::NewestFolder", "The Roblox folders could not be listed: " + ex.Message);
            return null;
        }
    }
}
