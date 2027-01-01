using System.Windows;
using Voidstrap.Platform;
using Voidstrap.Platform.Linux;

namespace Voidstrap.UI.ViewModels.Settings.Clients;

public sealed class LinuxRuntimeClient : ManagedClient
{
    private readonly Func<string> _title;
    private readonly Func<string> _description;
    private string? _status;
    private int _detecting;

    internal LinuxRuntimeClient(
        DownloadsViewModel owner,
        string runtimeKey,
        LaunchMode launchMode,
        Func<string> title,
        Func<string> description,
        string iconUri
    )
        : base(owner, launchMode, iconUri)
    {
        RuntimeKey = runtimeKey;
        _title = title;
        _description = description;
        Refresh();
    }

    public string RuntimeKey { get; }

    public override string Title => _title();

    public override string Subtitle => _status ?? _description();

    public override bool CanManage => false;

    private bool IsPlayer => LaunchMode == LaunchMode.Player;

    public override void Refresh()
    {
        switch (RuntimeKey)
        {
            case LinuxRuntimeChoice.Mocktail:
                _ = DetectMocktailAsync();
                return;
            case LinuxRuntimeChoice.Rosemary:
                DetectRosemary();
                break;
            case LinuxRuntimeChoice.Vinegar:
                DetectVinegar();
                break;
            default:
                DetectSober();
                break;
        }
        NotifyAll();
    }

    private void DetectSober()
    {
        IsInstalled = LinuxSoberRuntimeProvider.IsInstalled();
        LocationText = FlatpakFolder("org.vinegarhq.Sober");
        string? version = IsInstalled ? LinuxSoberRuntimeProvider.GetInstalledRobloxVersion() : null;
        _status =
            !IsInstalled ? "Not installed yet, Voidstrap installs Sober when you launch"
            : version == null ? "Roblox is not downloaded yet, it downloads on your first launch"
            : string.Format(Strings.Ui_RobloxReadyToPlay, version);
    }

    private void DetectVinegar()
    {
        IsInstalled = LinuxVinegarStudioRuntimeProvider.IsInstalled();
        LocationText = FlatpakFolder("org.vinegarhq.Vinegar");
        _status = IsInstalled ? null : "Not installed yet, Voidstrap installs Vinegar when you launch Studio";
    }

    private void DetectRosemary()
    {
        RosemaryApplication application = IsPlayer ? RosemaryApplication.Player : RosemaryApplication.Studio;
        bool hasRuntime = LinuxRosemary.IsRuntimeInstalled;
        IsInstalled = hasRuntime && LinuxRosemary.IsApplicationInstalled(application);
        LocationText = LinuxRosemary.Root;
        if (!hasRuntime && Voidstrap.Utility.Platform.IsFreeBSD)
            _status = Strings.Menu_Rosemary_NotInstalledFreeBSD;
        else if (!IsInstalled)
            _status = IsPlayer
                ? "Not installed yet, Voidstrap installs Rosemary and macOS Roblox when you launch"
                : "Not installed yet, Voidstrap installs Rosemary and macOS Roblox Studio when you launch Studio";
        else
            _status =
                (IsPlayer ? "macOS Roblox " : "macOS Roblox Studio ")
                + LinuxRosemary.InstalledRobloxVersion(application)
                + " through Rosemary "
                + LinuxRosemary.InstalledRuntimeVersion;
    }

    private async Task DetectMocktailAsync()
    {
        const string LOG_IDENT = "LinuxRuntimeClient::DetectMocktailAsync";

        if (Voidstrap.Utility.Platform.RuntimeHost is not LinuxPlatformHost host || Interlocked.Exchange(ref _detecting, 1) != 0)
            return;
        try
        {
            string configuredPath = App.Settings.Prop.MocktailExecutablePath;
            (RuntimeInstallation installation, string? version) = await Task.Run(async () =>
            {
                host.MocktailRuntime.SetExecutablePath(configuredPath);
                RuntimeInstallation found = await host.MocktailRuntime.FindInstallationAsync();
                return (found, found.Capability.IsAvailable ? LinuxMocktailRuntimeProvider.GetInstalledRobloxVersion(IsFlatpak(found)) : null);
            });
            if (Application.Current is { } application)
                await application.Dispatcher.InvokeAsync(() => ShowMocktail(installation, version));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Runtime detection failed: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _detecting, 0);
        }
    }

    private void ShowMocktail(RuntimeInstallation installation, string? version)
    {
        IsInstalled = installation.Capability.IsAvailable;
        LocationText = IsFlatpak(installation)
            ? LinuxMocktailRuntimeProvider.MocktailFlatpakRoot()
            : installation.Location ?? LinuxMocktailRuntimeProvider.MocktailConfigRoot(false);
        _status =
            !IsInstalled ? (string.IsNullOrWhiteSpace(installation.Capability.Reason) ? null : installation.Capability.Reason)
            : version == null ? null
            : string.Format(Strings.Ui_RobloxReadyToPlay, version);
        NotifyAll();
    }

    private static bool IsFlatpak(RuntimeInstallation installation) =>
        installation.Provider.Contains("Flatpak", StringComparison.OrdinalIgnoreCase);

    private static string FlatpakFolder(string applicationId) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".var", "app", applicationId);
}
