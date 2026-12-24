namespace Voidstrap;

public partial class Bootstrapper
{
    private async Task ApplySkyboxAsync()
    {
        const string LOG_IDENT = "Bootstrapper::ApplySkybox";

        if (IsStudioLaunch || !ModsAllowedForThisLaunch())
        {
            App.Logger.WriteLine(LOG_IDENT, "This launch runs without the skybox");
            return;
        }

        string name = App.Settings.Prop.SkyboxName;
        try
        {
            if (!App.Settings.Prop.SkyBoxDataSending)
            {
                SkyboxMod.Remove();
                App.Logger.WriteLine(LOG_IDENT, "The skybox is off");
                return;
            }
            string folder = name == SkyboxImageConverter.CustomPackName
                ? SkyboxImageConverter.CustomPackDirectory
                : await SkyboxCatalog.EnsurePackAsync(name, _cancelTokenSource.Token);
            await Task.Run(() => SkyboxMod.Apply(folder), _cancelTokenSource.Token);
            App.Logger.WriteLine(LOG_IDENT, "Skybox applied: " + name);
        }
        catch (Exception ex) when (!_cancelTokenSource.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, "The " + name + " skybox could not be changed: " + ex.Message);
        }
    }

    private static void RestoreStoragePatches()
    {
        const string LOG_IDENT = "Bootstrapper::RestoreStoragePatches";

        try
        {
            foreach (string folder in ManagedModStore.EnabledFoldersByPriority().Reverse())
            {
                string backup = Path.Combine(folder, RobloxAssetCache.BackupFolderName);
                if (RobloxAssetCache.HasBackups(backup))
                    RobloxAssetCache.Reapply(backup);
            }
            SkyboxCachePatch.Reapply();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Asset cache mods could not be reapplied: " + ex.Message);
        }
    }
}
