namespace Voidstrap.Utility;

internal static class LegacyClientCleanup
{
    public static void RemoveOldClients()
    {
        const string LOG_IDENT = "LegacyClientCleanup::RemoveOldClients";
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            int removed = 0;
            if (Remove(Path.Combine(Paths.Base, "RobloxClients"), Paths.Base))
                removed++;
            if (Remove(Path.Combine(Paths.Data, "RobloxClients"), Paths.Data))
                removed++;
            if (Remove(Path.Combine(local, "Voidstrap", "RobloxClients"), Path.Combine(local, "Voidstrap")))
                removed++;
            if (Remove(Path.Combine(Paths.Cache, "ClientImages"), Paths.Cache))
                removed++;
            string selected = App.Settings.Prop.LaunchSelectedClient ?? "";
            if (selected.Length > 0 && !string.Equals(selected, App.SteamVrLaunchClientCode, StringComparison.Ordinal))
            {
                App.Settings.Prop.LaunchSelectedClient = "";
                App.Settings.SaveDeferred();
                App.Logger?.WriteLine(LOG_IDENT, "Cleared a stale classic client launch selection");
            }
            App.Logger?.WriteLine(
                LOG_IDENT,
                removed == 0 ? "No old Roblox client folders were present" : "Removed " + removed + " old Roblox client location(s)"
            );
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "Old client cleanup failed: " + ex.Message);
        }
    }

    private static bool Remove(string path, string basePath)
    {
        try
        {
            if (!Directory.Exists(path))
                return false;
            Paths.DeleteOwnedDirectory(path, basePath);
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("LegacyClientCleanup::Remove", "Could not remove " + path + ": " + ex.Message);
            return false;
        }
    }
}
