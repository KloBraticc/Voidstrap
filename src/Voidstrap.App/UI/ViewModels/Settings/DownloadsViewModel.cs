using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.AppData;
using Voidstrap.Platform.Linux;
using Voidstrap.UI.Elements.Settings.Pages;
using Voidstrap.UI.ViewModels.Settings.Clients;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class DownloadsViewModel : NotifyPropertyChangedViewModel
{
    private const string PlayerIcon = "pack://application:,,,/Resources/RobloxPlayerIcon.png";
    private const string StudioIcon = "pack://application:,,,/Resources/RobloxStudioIcon.png";

    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromMinutes(10);

    private static readonly ClientAddon[] PlayerAddons =
    [
        new("rishade", "RiShade", ExtensionCatalog.RiShadeIcon),
        new("swifttunnel", "SwiftTunnel", "pack://application:,,,/Resources/AppImages/ext-swifttunnel.png"),
    ];

    private static readonly ClientAddon[] StudioAddons =
    [
        new("rojo", "Rojo", ExtensionCatalog.RojoIcon),
        new("studioplugin", "Voidstrap", ExtensionCatalog.VoidstrapIcon),
    ];

    private static DownloadsViewModel? _shared;

    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private ManagedClient _selectedClient;
    private long _lastUpdateCheck;

    public DownloadsViewModel()
    {
        Clients = Voidstrap.Utility.Platform.UsesLinuxHost ? CreateLinuxClients() : CreateClients();
        _selectedClient = Clients[0];
        CheckForUpdatesCommand = new(CheckForUpdatesAsync);
        OpenRootCommand = new(OpenRoot);
    }

    public static DownloadsViewModel Shared => _shared ??= CreateShared();

    public IReadOnlyList<ManagedClient> Clients { get; }

    public SteamVrClient? SteamVr => Clients.OfType<SteamVrClient>().FirstOrDefault();

    public RobloxInstall? Vng => Clients.OfType<RobloxInstall>().FirstOrDefault(static client => client.IsVng);

    public ManagedClient? FindLaunchTarget(string clientCode, LaunchMode mode)
    {
        if (SteamVr is { } steamVr && string.Equals(clientCode, App.SteamVrLaunchClientCode, StringComparison.Ordinal))
            return steamVr;
        if (mode == LaunchMode.Player && Vng is { UseVng: true } vng)
            return vng;
        return FindLinuxRuntime(mode) ?? Clients.FirstOrDefault(client => client.LaunchMode == mode);
    }

    public bool TryUseForLaunches(ManagedClient client)
    {
        if (client is LinuxRuntimeClient runtime)
            LinuxRuntimeChoice.Select(runtime.LaunchMode, runtime.RuntimeKey);
        if (client is not RobloxInstall { LaunchMode: LaunchMode.Player } player || Vng is not { } vng)
            return true;
        vng.UseVng = player.IsVng;
        return vng.UseVng == player.IsVng;
    }

    private ManagedClient? FindLinuxRuntime(LaunchMode mode)
    {
        string runtime =
            LinuxRuntimeChoice.UsesMocktail(mode) ? LinuxRuntimeChoice.Mocktail
            : LinuxRuntimeChoice.UsesRosemary(mode) ? LinuxRuntimeChoice.Rosemary
            : mode == LaunchMode.Studio ? LinuxRuntimeChoice.Vinegar
            : LinuxRuntimeChoice.Sober;
        return Clients.OfType<LinuxRuntimeClient>().FirstOrDefault(client => client.LaunchMode == mode && client.RuntimeKey == runtime);
    }

    public ManagedClient SelectedClient
    {
        get => _selectedClient;
        set
        {
            if (value != null)
                SetProperty(ref _selectedClient, value);
        }
    }

    public AsyncRelayCommand CheckForUpdatesCommand { get; }

    public RelayCommand OpenRootCommand { get; }

    public void Refresh()
    {
        foreach (ManagedClient client in Clients)
            client.Refresh();
    }

    public void RefreshAndCheckForUpdates()
    {
        Refresh();
        if (!CheckForUpdatesCommand.IsRunning && (_lastUpdateCheck == 0 || Stopwatch.GetElapsedTime(_lastUpdateCheck) > UpdateCheckInterval))
            CheckForUpdatesCommand.Execute(null);
    }

    public Task WarmIconsAsync() => Task.Run(() => Parallel.ForEach(Clients, static client => client.WarmIcon()));

    public Task LoadPostersAsync() => Task.WhenAll(Clients.Select(static client => client.LoadPosterAsync()));

    internal bool TryBeginOperation() => _operationGate.Wait(0);

    internal void EndOperation() => _operationGate.Release();

    private async Task CheckForUpdatesAsync()
    {
        bool[] checks = await Task.WhenAll(Clients.Select(static client => client.CheckForUpdateAsync()));
        _lastUpdateCheck = checks.All(static succeeded => succeeded) ? Stopwatch.GetTimestamp() : 0;
    }

    private static void OpenRoot() => PlatformShell.TryOpenFolder(Paths.Versions);

    private static DownloadsViewModel CreateShared()
    {
        DownloadsViewModel shared = new();
        LocalizedStrings.Instance.PropertyChanged += shared.OnLanguageChanged;
        return shared;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private List<ManagedClient> CreateClients()
    {
        List<ManagedClient> clients =
        [
            new RobloxInstall(
                this,
                new RobloxPlayerData(false),
                LaunchMode.Player,
                static () => "Roblox Player",
                static () => Strings.Ui_Downloads_PlayerSubtitle,
                PlayerIcon,
                App.ManagerPlayerPosterUri,
                PlayerAddons
            ),
            new RobloxInstall(
                this,
                new RobloxStudioData(),
                LaunchMode.Studio,
                static () => Strings.Common_RobloxStudio,
                static () => Strings.Ui_Downloads_StudioSubtitle,
                StudioIcon,
                App.ManagerStudioPosterUri,
                StudioAddons
            ),
        ];
        if (!Voidstrap.Utility.Platform.IsWindows)
            return clients;
        clients.Add(
            new RobloxInstall(
                this,
                new RobloxPlayerData(true),
                LaunchMode.Player,
                static () => Strings.Vng_Title,
                static () => Strings.Vng_Description,
                "pack://application:,,,/Resources/RobloxVngIcon.png",
                null,
                PlayerAddons
            )
        );
        if (Voidstrap.Integrations.SteamVr.IsSupported)
            clients.Add(new SteamVrClient(this));
        clients.Add(new SmoothieClient(this));
        return clients;
    }

    private List<ManagedClient> CreateLinuxClients()
    {
        List<ManagedClient> clients =
        [
            new LinuxRuntimeClient(
                this,
                LinuxRuntimeChoice.Sober,
                LaunchMode.Player,
                static () => "Sober",
                static () => "Plays Roblox on Linux",
                "pack://application:,,,/Resources/SoberIcon.png"
            ),
            new LinuxRuntimeClient(
                this,
                LinuxRuntimeChoice.Vinegar,
                LaunchMode.Studio,
                static () => "Vinegar",
                static () => Strings.Ui_RunsStudioOnLinux,
                "pack://application:,,,/Resources/VinegarIcon.png"
            ),
        ];
        if (LinuxRosemary.IsSupportedHost)
        {
            clients.Add(
                new LinuxRuntimeClient(
                    this,
                    LinuxRuntimeChoice.Rosemary,
                    LaunchMode.Player,
                    static () => Strings.Ui_Downloads_Rosemary_PlayerTitle,
                    static () => Strings.Ui_Downloads_Rosemary_PlayerSubtitle,
                    PlayerIcon
                )
            );
            clients.Add(
                new LinuxRuntimeClient(
                    this,
                    LinuxRuntimeChoice.Rosemary,
                    LaunchMode.Studio,
                    static () => Strings.Ui_Downloads_Rosemary_StudioTitle,
                    static () => Strings.Ui_Downloads_Rosemary_StudioSubtitle,
                    StudioIcon
                )
            );
        }
        if (LinuxMocktailRuntimeProvider.IsSupportedHost)
            clients.Add(
                new LinuxRuntimeClient(
                    this,
                    LinuxRuntimeChoice.Mocktail,
                    LaunchMode.Player,
                    static () => Strings.Menu_Mocktail_Title,
                    static () => Strings.Ui_Downloads_Mocktail_Subtitle,
                    "pack://application:,,,/Resources/MocktailIcon.png"
                )
            );
        return clients;
    }
}
