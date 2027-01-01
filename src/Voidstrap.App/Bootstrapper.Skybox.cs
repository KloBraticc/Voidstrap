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
            string folder = name == SkyboxImageConverter.CustomPackName ? SkyboxImageConverter.CustomPackDirectory : SkyboxCatalog.FolderOf(name);
            if (SkyboxCatalog.ListLoaded || !SkyboxMod.IsApplied(folder))
            {
                if (name != SkyboxImageConverter.CustomPackName)
                    await SkyboxCatalog.EnsurePackAsync(name, _cancelTokenSource.Token);
                await Task.Run(() => SkyboxMod.Apply(folder), _cancelTokenSource.Token);
            }
            App.Logger.WriteLine(LOG_IDENT, "Skybox applied: " + name);
        }
        catch (Exception ex) when (!_cancelTokenSource.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The " + name + " skybox could not be changed: " + ex.Message);
        }
    }

    private static void EnsureStoragePatches()
    {
        const string LOG_IDENT = "Bootstrapper::EnsureStoragePatches";

        try
        {
            foreach (string folder in ManagedModStore.EnabledFoldersByPriority().Reverse())
                RobloxAssetCache.EnsureApplied(Path.Combine(folder, RobloxAssetCache.BackupFolderName));
            SkyboxCachePatch.EnsureApplied();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Asset cache mods could not be reapplied: " + ex.Message);
        }
    }
}
