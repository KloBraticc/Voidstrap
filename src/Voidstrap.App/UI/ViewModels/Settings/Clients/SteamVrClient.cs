using System.Windows;
using Voidstrap.Integrations;
using Wpf.Ui.Common;

namespace Voidstrap.UI.ViewModels.Settings.Clients;

public sealed class SteamVrClient : ManagedClient
{
    private static readonly TimeSpan SteamPollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SteamTimeout = TimeSpan.FromMinutes(45);

    internal SteamVrClient(DownloadsViewModel owner)
        : base(owner, LaunchMode.Player, "pack://application:,,,/Resources/SteamVRIcon.png")
    {
        Refresh();
    }

    public override string Title => Strings.Vr_Title;

    public override string Subtitle => Strings.Vr_Description;

    public override bool CanLaunch => IsInstalled;

    public override string PrimaryText => IsInstalled ? Strings.Common_Open : Strings.Common_Navigation_Install;

    public override SymbolRegular PrimaryIcon => IsInstalled ? SymbolRegular.Open24 : SymbolRegular.ArrowDownload24;

    public override void Refresh()
    {
        SteamVr.Install? install = SteamVr.Find();
        IsInstalled = install != null;
        VersionText = install?.BuildId ?? "";
        SizeText = install is { SizeOnDisk: > 0 } ? Utilities.FormatBytes(install.SizeOnDisk) : "";
        LocationText = install?.Folder ?? "";
        NotifyAll();
    }

    protected override async Task RunPrimaryAsync()
    {
        if (!SteamVr.IsSteamInstalled)
        {
            Frontend.ShowMessageBox(Strings.Vr_SteamMissing, MessageBoxImage.Warning);
            Utilities.OpenWebLink("https://store.steampowered.com/about/");
            return;
        }
        bool installing = !IsInstalled;
        if (
            installing
            && Frontend.ShowMessageBox(Strings.Vr_InstallWarning, MessageBoxImage.Information, MessageBoxButton.OKCancel) != MessageBoxResult.OK
        )
            return;
        if (!SteamVr.RequestInstall())
            Frontend.ShowMessageBox(Strings.Vr_SteamMissing, MessageBoxImage.Warning);
        else if (installing)
            await WaitForSteamAsync(true, Strings.Ui_Mods_StudioPlugins_Installing);
    }

    protected override async Task UninstallAsync()
    {
        if (SteamVr.RequestUninstall())
            await WaitForSteamAsync(false, Strings.Ui_Removing);
    }

    private Task<bool> WaitForSteamAsync(bool installed, string status) =>
        RunOperationAsync(
            status,
            async token =>
            {
                long started = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(started) < SteamTimeout)
                {
                    await Task.Delay(SteamPollInterval, token);
                    if (await Task.Run(SteamVr.Find, token) != null == installed)
                        return true;
                }
                return false;
            },
            static message => message,
            canCancel: true,
            exclusive: false
        );
}
