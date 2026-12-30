using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings;

internal static class AppPages
{
    private static readonly bool OnWindows = Voidstrap.Utility.Platform.IsWindows;

    private static readonly bool OnLinuxHost = Voidstrap.Utility.Platform.UsesLinuxHost;

    public static IReadOnlyList<AppPage> All { get; } =
    [
        Sidebar(typeof(HomePage), "HomeNavItem", "Home"),
        Sidebar(typeof(IntegrationsPage), "IntegrationsNavItem", "Integrations"),
        Sidebar(typeof(BehaviourPage), "DeploymentNavItem", "Deployment", "Bootstrapper", "Behaviour"),
        Sidebar(typeof(AppearancePage), "AppearanceNavItem", "Appearance", "CustomTheme"),
        Sidebar(typeof(FastFlagsPage), "FastFlagSettingsNavItem", "FastFlagSettings", "FastFlags"),
        Sidebar(typeof(FastFlagEditorPage), "FastFlagEditorNavItem", "FastFlagEditor"),
        Sidebar(typeof(ModsPage), "ModsNavItem", "Mods"),
        Sidebar(typeof(GBSEditorPage), "GlobalNavItem", "Global", "GBSEditor", "GlobalBasicSettings"),
        Sidebar(typeof(ExtensionPage), "ExtensionsNavItem", "Extensions", "Extension") with { IsAvailable = OnWindows || OnLinuxHost },
        Sidebar(typeof(DownloadsPage), "ManagerNavItem", "Manager", "Downloads") with { IsAvailable = OnWindows },
        Sidebar(typeof(ShortcutsPage), "ShortcutsNavItem", "Shortcuts"),
        Sidebar(typeof(ChannelPage), "SettingsNavItem", "Settings", "Channel"),
        Sidebar(typeof(About.MainWindow), "AboutNavItem", "About") with { Open = static window => window.OpenAbout() },

        new(typeof(LibraryPage), "Ui_Pages_Library", SymbolRegular.Apps24, "Library") { Open = static window => window.ShowLibraryPage() },
        new(typeof(PrivateServersPage), "PrivateServers_Title", SymbolRegular.Server24, "PrivateServers", "Servers", "ServerBrowser") { Open = static window => window.ShowPrivateServersPage() },
        new(typeof(AccountsPage), "Accounts_Title", SymbolRegular.PeopleSettings24, "Accounts", "AccountManager") { Open = static window => window.ShowAccountsPage() },
        new(typeof(FriendsPage), "Ui_Friends_Title", SymbolRegular.People24, "Friends") { Open = static window => window.ShowFriendsPage() },
        new(typeof(VoidstrapModsPage), "Ui_Nav_VoidstrapMods", SymbolRegular.PuzzlePiece24, "VoidstrapMods") { Open = static window => window.ShowVoidstrapModsPage() },
        new(typeof(ModPacksPage), "Ui_Mods_ModPacks", SymbolRegular.Box24, "ModPacks", "FindMods") { Open = static window => window.OpenModPacksPage() },
        new(typeof(RecordingsPage), "Ui_Recordings_Title", SymbolRegular.Video24, "Recordings", "Videos", "Clips") { IsAvailable = OnWindows || OnLinuxHost, Open = static window => window.OpenRecordingsPage() },
        new(typeof(NewsPage), "Ui_Nav_News", SymbolRegular.News24, "News") { Open = static window => window.OpenNewsPage() },
        new(typeof(RobloxNewsPage), "Ui_Home_LatestRobloxNews", SymbolRegular.News24, "RobloxNews") { Open = static window => window.ShowRobloxNews() },
        new(typeof(ThemeEditorPage), "Ui_Theme_EditorTitle", SymbolRegular.Color24, "ThemeEditor") { Open = static window => window.OpenThemeEditorPage() },
        new(typeof(EffectsPage), "Ui_Effects_Title", SymbolRegular.Sparkle24, "Effects") { Open = static window => window.OpenEffectsPage() },

        SubPage(typeof(AvatarPage), typeof(AccountsPage), "Accounts_Avatar_Title", SymbolRegular.Person24, "Avatar"),
        SubPage(typeof(StatisticsPage), typeof(AccountsPage), "Stats_Title", SymbolRegular.DataPie24, "Statistics"),
        SubPage(typeof(TransactionsPage), typeof(AccountsPage), "Accounts_Transactions_Title", SymbolRegular.Receipt24, "Transactions"),
        SubPage(typeof(AdvancedGeneralPage), typeof(BehaviourPage), "Ui_Bootstrapper_AdvancedGeneral", SymbolRegular.PlaySettings20, "AdvancedGeneral"),
        SubPage(typeof(AdvancedMatchmakerPage), typeof(BehaviourPage), "Ui_Bootstrapper_AdvancedMatchmakerOptions", SymbolRegular.PlaySettings20, "AdvancedMatchmaker"),
        SubPage(typeof(DeploymentControllerPage), typeof(BehaviourPage), "Ui_Controller_Tab", SymbolRegular.XboxController24, "Controller", "DeploymentController") with { IsAvailable = OnWindows },
        SubPage(typeof(AdvancedFastFlagsPage), typeof(FastFlagsPage), "Ui_FastFlags_AdvancedFFlags", SymbolRegular.Flag24, "AdvancedFastFlags"),
        SubPage(typeof(OverlaysPage), typeof(ModsPage), "Ui_Mods_Overlays", SymbolRegular.WrenchScrewdriver20, "Overlays"),
        SubPage(typeof(ModGeneratorPage), typeof(ModsPage), "Ui_ModGen_ModGenerator", SymbolRegular.WrenchScrewdriver20, "ModGenerator"),
        SubPage(typeof(ModExplorerPage), typeof(ModsPage), "Ui_Mods_ModExplorer", SymbolRegular.DocumentSearch24, "ModExplorer"),
        SubPage(typeof(EmoteManagerPage), typeof(ModsPage), "Ui_EmoteMgr_Title", SymbolRegular.WrenchScrewdriver20, "EmoteManager"),
        SubPage(typeof(KeybindingsPage), typeof(OverlaysPage), "Ui_Keybindings_Title", SymbolRegular.Keyboard24, "Keybindings"),

        LinuxRuntimeTab("Menu_Sober_Title", "Sober", static window => window.OpenLinuxRuntimeTab(false)),
        LinuxRuntimeTab("Menu_Rosemary_Title", "Rosemary", static window => window.OpenLinuxRuntimeTab(true)),
        LinuxRuntimeTab("Menu_Mocktail_Title", "Mocktail", static window => window.OpenLinuxRuntimeTabForRuntime(Voidstrap.Utility.LinuxRuntimeChoice.Mocktail)),
    ];

    public static IEnumerable<AppPage> Available => All.Where(static page => page.IsAvailable);

    public static string AvailableNames => string.Join(", ", Available.Select(static page => page.Name));

    public static AppPage? Find(Type type) => All.FirstOrDefault(page => page.Type == type);

    public static AppPage? Find(string name)
    {
        string wanted = Simplify(name);
        return All.FirstOrDefault(page => page.Names.Append(page.Type.Name).Any(known => Simplify(known) == wanted));
    }

    private static string Simplify(string name) =>
        name.Replace(" ", "", StringComparison.Ordinal).Replace("Page", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

    private static AppPage Sidebar(Type type, string key, params string[] names)
    {
        MainWindow.SidebarItemDefinition item = MainWindow.SidebarCustomizationItems.First(item => item.Key == key);
        return new AppPage(type, item.NameKey ?? item.DefaultName, item.DefaultIcon, names) { SidebarKey = key, Section = item.Section };
    }

    private static AppPage SubPage(Type type, Type host, string titleKey, SymbolRegular icon, params string[] names) =>
        new(type, titleKey, icon, names) { Host = host };

    private static AppPage LinuxRuntimeTab(string titleKey, string name, Action<MainWindow> open) =>
        new(typeof(IntegrationsPage), titleKey, SymbolRegular.Desktop24, name) { Open = open, IsAvailable = OnLinuxHost };
}
