using System.Web;
using System.Windows;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class ShortcutsPage : UiPage
{
    private readonly string instanceFilePath = Path.Combine(Paths.UserData, "instance_id.txt");

    private static readonly HttpClient _noRedirectClient = Voidstrap.Utility.VpnHttpClient.Create(
        TimeSpan.FromSeconds(15),
        handler => handler.AllowAutoRedirect = false
    );

    public ShortcutsPage()
    {
        base.DataContext = new ShortcutsViewModel();
        InitializeComponent();
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            StartMenuOption.Header = Voidstrap.Resources.Strings.Ui_Shortcuts_ApplicationsMenu;
        }
        try
        {
            string? directoryName = Path.GetDirectoryName(instanceFilePath);
            if (!string.IsNullOrEmpty(directoryName))
            {
                Directory.CreateDirectory(directoryName);
            }
            if (File.Exists(instanceFilePath))
            {
                ((ShortcutsViewModel)base.DataContext).GameInstanceId = File.ReadAllText(instanceFilePath);
            }
        }
        catch (Exception ex)
        {
            Frontend.ShowMessageBox(
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Voidstrap.Resources.Strings.Ui_Shortcuts_LoadFailed,
                    ex.Message
                )
            );
        }
    }

    private async void BtnLaunchGame_Click(object sender, RoutedEventArgs e)
    {
        SetGameActionsEnabled(false);
        try
        {
            string? launchUrl = await BuildLaunchAsync();
            if (launchUrl is null)
                return;
            SaveGameSettings();
            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = Paths.LaunchExecutable,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(Paths.LaunchExecutable) ?? string.Empty,
            };
            startInfo.ArgumentList.Add("-player");
            startInfo.ArgumentList.Add(launchUrl);
            using Process? process = Process.Start(startInfo);
            if (process == null)
                throw new InvalidOperationException("The launcher could not be started.");
            if (!LaunchHandler.ShouldKeepCurrentSettingsWindow())
                Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Frontend.ShowMessageBox(
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Voidstrap.Resources.Strings.Ui_Shortcuts_LaunchFailed,
                    Describe(ex)
                )
            );
        }
        finally
        {
            SetGameActionsEnabled(true);
        }
    }

    private async void BtnCreateShortcut_Click(object sender, RoutedEventArgs e) => await CreateShortcutAsync(GameShortcutPlace.Desktop);

    private async void BtnAddToStartMenu_Click(object sender, RoutedEventArgs e) => await CreateShortcutAsync(GameShortcutPlace.StartMenu);

    private async Task CreateShortcutAsync(GameShortcutPlace place)
    {
        SetGameActionsEnabled(false);
        try
        {
            ShortcutsViewModel viewModel = (ShortcutsViewModel)DataContext;
            string? launchUrl = await BuildLaunchAsync();
            if (launchUrl is null)
                return;
            SaveGameSettings();
            string? name = viewModel.IsSubplaceMode ? viewModel.SelectedSubplace?.DisplayName : viewModel.ResolvedGameName;
            string? created = await GameShortcut.CreateAsync(name, launchUrl, place);
            await viewModel.LoadPinnedGamesAsync();
            Frontend.ShowMessageBox(
                created != null
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Ui_Shortcuts_ShortcutCreated, created)
                : place == GameShortcutPlace.Desktop ? Strings.Ui_Shortcuts_DesktopWriteFailed
                : string.Format(CultureInfo.CurrentCulture, Strings.Library_ShortcutFailed, viewModel.DisplayGameName)
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("ShortcutsPage::CreateShortcut", ex);
            Frontend.ShowMessageBox(string.Format(CultureInfo.CurrentCulture, Strings.Ui_Shortcuts_ShortcutFailed, Describe(ex)));
        }
        finally
        {
            SetGameActionsEnabled(true);
        }
    }

    private async Task<string?> BuildLaunchAsync()
    {
        ShortcutsViewModel viewModel = (ShortcutsViewModel)base.DataContext;
        string gameId = viewModel.GameID?.Trim() ?? "";
        if (viewModel.IsSubplaceMode)
        {
            if (
                viewModel.IsLoadingSubplaces
                || viewModel.SelectedSubplace == null
                || !viewModel.Subplaces.Contains(viewModel.SelectedSubplace)
            )
            {
                Frontend.ShowMessageBox(Voidstrap.Resources.Strings.Shortcuts_SubplaceRequired);
                return null;
            }
            gameId = viewModel.SelectedSubplace.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (viewModel.IsPrivateServer && !viewModel.IsSubplaceMode)
        {
            (string placeId, string code) = await ResolvePrivateServerAsync(gameId, viewModel.PrivateServerCode);
            if (string.IsNullOrEmpty(placeId) || string.IsNullOrEmpty(code))
            {
                Frontend.ShowMessageBox(Voidstrap.Resources.Strings.Ui_Shortcuts_InvalidPrivateServer);
                return null;
            }
            return "roblox://experiences/start?placeId="
                + Uri.EscapeDataString(placeId)
                + "&privateServerLinkCode="
                + Uri.EscapeDataString(code);
        }
        if (!long.TryParse(gameId, out long parsedGameId) || parsedGameId <= 0)
        {
            Frontend.ShowMessageBox(Voidstrap.Resources.Strings.Ui_Shortcuts_InvalidGameId);
            return null;
        }
        string launchUrl = LaunchInterceptor.BuildExperienceUri(parsedGameId);
        string instanceId = viewModel.GameInstanceId?.Trim() ?? "";
        if (instanceId.Length > 128 || instanceId.Any(char.IsControl))
        {
            Frontend.ShowMessageBox(Voidstrap.Resources.Strings.Ui_Shortcuts_InvalidInstanceId);
            return null;
        }
        if (instanceId.Length != 0)
            launchUrl += "&gameInstanceId=" + Uri.EscapeDataString(instanceId);
        return launchUrl;
    }

    private void SaveGameSettings()
    {
        ShortcutsViewModel viewModel = (ShortcutsViewModel)base.DataContext;
        Directory.CreateDirectory(Paths.UserData);
        SaveOptionalText(instanceFilePath, viewModel.GameInstanceId);
        SaveOptionalText(
            Path.Combine(Paths.UserData, "PrivateServerCode.txt"),
            viewModel.IsPrivateServer ? viewModel.PrivateServerCode : null
        );
    }

    private static void SaveOptionalText(string path, string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }
        File.WriteAllText(path, value);
    }

    private void SetGameActionsEnabled(bool enabled)
    {
        GameShortcutPanel.IsEnabled = enabled;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ShortcutsViewModel viewModel = (ShortcutsViewModel)DataContext;
            Task pinnedGames = viewModel.LoadPinnedGamesAsync();
            if (viewModel.IsSubplaceMode)
                await viewModel.LoadSubplacesAsync();
            await pinnedGames;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("ShortcutsPage::Page_Loaded", ex);
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        ((ShortcutsViewModel)DataContext).CancelSubplaceLoading();
    }

    private static string Describe(Exception ex)
    {
        return ex is OperationCanceledException ? Voidstrap.Resources.Strings.Ui_Shortcuts_RequestTimedOut
            : string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name
            : ex.Message;
    }

    private static async Task<(string PlaceId, string Code)> ResolvePrivateServerAsync(string? gameId, string? input)
    {
        string placeId = gameId?.Trim() ?? "";
        string code = input?.Trim() ?? "";
        if (code.Length == 0 || code.Length > 2048)
            return ("", "");
        if (!Uri.TryCreate(code, UriKind.Absolute, out Uri? shareUri))
            return (placeId, code);
        if (
            shareUri.Scheme != Uri.UriSchemeHttps
            || (
                !shareUri.Host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase)
                && !shareUri.Host.Equals("www.roblox.com", StringComparison.OrdinalIgnoreCase)
            )
        )
            return ("", "");
        var query = HttpUtility.ParseQueryString(shareUri.Query);
        code = query["code"] ?? query["privateServerLinkCode"] ?? "";
        if (code.Length == 0 || code.Length > 512)
            return ("", "");
        try
        {
            using CancellationTokenSource redirectCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Uri current = shareUri;
            Match initialMatch = GamePathPattern.Match(current.AbsolutePath);
            if (initialMatch.Success)
                placeId = initialMatch.Groups[1].Value;
            for (int i = 0; i < 5 && string.IsNullOrEmpty(placeId); i++)
            {
                using HttpResponseMessage response = await _noRedirectClient.GetAsync(
                    current,
                    HttpCompletionOption.ResponseHeadersRead,
                    redirectCts.Token
                );
                Uri? location = response.Headers.Location;
                if (location == null)
                    break;
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (
                    current.Scheme != Uri.UriSchemeHttps
                    || (
                        !current.Host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase)
                        && !current.Host.EndsWith(".roblox.com", StringComparison.OrdinalIgnoreCase)
                    )
                )
                    return ("", "");
                Match match = GamePathPattern.Match(current.AbsolutePath);
                if (match.Success)
                    placeId = match.Groups[1].Value;
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("ShortcutsPage::ResolvePrivateServerAsync", "Private server link resolution failed: " + ex.Message);
            return ("", "");
        }
        return long.TryParse(placeId, out long parsedPlaceId) && parsedPlaceId > 0 ? (placeId, code) : ("", "");
    }

    [GeneratedRegex("/games/(\\d+)(?:/|$)", RegexOptions.IgnoreCase, "en-US")]
    private static partial Regex GamePathPattern { get; }
}
