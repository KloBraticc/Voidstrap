using Voidstrap.Core.Search;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class ActionSource
{
    private const double ActionBoost = 0.02;

    public static IEnumerable<SearchEntry> Read(SearchContext context)
    {
        yield return Action("Menu_SaveAndLaunch", SymbolRegular.Play24, static window => window.ViewModel?.SaveAndLaunchSettingsCommand.Execute(null), "LaunchMenu_LaunchRoblox");
        yield return Action("Menu_Save", SymbolRegular.Save24, static window => window.ViewModel?.SaveSettingsCommand.Execute(null));
        yield return Action("Ui_Main_ChooseRobloxVersion", SymbolRegular.ArrowSwap24, static window => window.OpenLaunchTargetOverlay(), "LaunchMenu_SelectVersion");
        yield return Action("Ui_Main_ManageMods", SymbolRegular.WrenchScrewdriver20, static window => window.ManageMods(), "Ui_Mods_MyMods");
        yield return Action("Notifications_Title", SymbolRegular.Alert24, static window => window.OpenNotifications());
        if (!Voidstrap.Utility.Platform.IsMacOS)
            yield return Action("Ui_Spotify_Title", SymbolRegular.MusicNote224, static window => _ = window.OpenSpotifyAsync());
        yield return Action("Ui_Main_CheckForUpdates", SymbolRegular.ArrowClockwise24, static window => _ = window.CheckForUpdatesAsync());
        yield return Action("Ui_Main_ReleaseNotes", SymbolRegular.DocumentBulletList24, static window => window.ShowReleaseNotes());
        yield return Action("Tutorial_Title", SymbolRegular.BookOpen24, static window => window.OpenTutorial());
        yield return Action("Ui_GameOfTheMonth_Title", SymbolRegular.Star24, static window => window.ShowGameOfTheMonth());
        yield return Action("Ui_Main_VoidstrapLogs", SymbolRegular.Folder24, static _ => MainWindow.OpenTopBarFolder(Paths.Logs), "Ui_Main_OpenLogsFolder");
        yield return Action("Ui_Main_RobloxLogs", SymbolRegular.Folder24, static _ => MainWindow.OpenTopBarFolder(Paths.RobloxLogs), "Ui_Main_OpenLogsFolder");
        yield return Action("Ui_Main_OpenAppFolder", SymbolRegular.FolderOpen24, static _ => MainWindow.OpenTopBarFolder(Paths.Base));
        yield return Action("Ui_Main_CreateSupportFile", SymbolRegular.Archive24, static window => window.CreateSupportFile());
        yield return Action("Ui_Mcp_Connect", SymbolRegular.Sparkle24, static _ => Voidstrap.Integrations.Mcp.McpConnectInfo.Show(), "Ui_Mcp_ConnectTooltip");
        yield return Action("Ui_Main_Support", SymbolRegular.Question24, static _ => Utilities.ShellExecute(App.ProjectSupportLink));
        yield return Action("Ui_Main_SupportVoidstrap", SymbolRegular.Star24, static _ => Utilities.ShellExecute(App.ProjectDonateLink));
        yield return Action("Menu_TestMode", SymbolRegular.Beaker24, static window => window.ToggleTestMode());
        yield return Action("Ui_Main_ZoomIn", SymbolRegular.ZoomIn24, static window => window.StepZoom(1));
        yield return Action("Ui_Main_ZoomOut", SymbolRegular.ZoomOut24, static window => window.StepZoom(-1));
        yield return Action("Ui_Main_ToggleSidebar", SymbolRegular.PanelLeft24, static window => window.ToggleSidebar());
        yield return Action("Ui_Main_RestartVoidstrap", SymbolRegular.ArrowClockwise24, static window => window.RestartVoidstrap());

        SearchEntry Action(string titleKey, SymbolRegular icon, Action<MainWindow> run, params string[] otherTitles) =>
            new("Action." + titleKey, SearchGroup.Actions, context.Text.Show(titleKey), icon, run)
            {
                StartSection = Strings.Ui_OverlayStudio_Section_Actions,
                Boost = ActionBoost,
                Parts =
                [
                    .. context.Text.Describe(SearchField.Title, titleKey),
                    .. otherTitles.SelectMany(key => context.Text.Describe(SearchField.Keyword, key)),
                ],
            };
    }
}
