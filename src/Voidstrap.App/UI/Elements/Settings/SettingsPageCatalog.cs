using System.Windows;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings;

public enum SettingsPageSection
{
    Core,
    Configuration,
    Footer,
    Extra
}

public sealed record SettingsPageEntry(
    string Key,
    string DefaultName,
    string NameKey,
    SymbolRegular Icon,
    Type PageType,
    SettingsPageSection Section,
    bool CanHide = true,
    string? Tag = null,
    Func<bool>? Available = null
)
{
    public bool IsAvailable => Available?.Invoke() ?? true;

    public string DisplayName =>
        Voidstrap.Resources.LocalizedStrings.Instance[NameKey] is { Length: > 0 } localized ? localized : DefaultName;
}

public static class SettingsPageCatalog
{
    private static bool WindowsAndLinux() => PlatformFeatureVisibility.WindowsAndLinuxIntegration == Visibility.Visible;

    private static bool WindowsOnly() => PlatformFeatureVisibility.WindowsIntegration == Visibility.Visible;

    public static IReadOnlyList<SettingsPageEntry> SidebarPages { get; } =
        new SettingsPageEntry[]
        {
            new("HomeNavItem", "Home", "Ui_Nav_Home", SymbolRegular.Home24, typeof(HomePage), SettingsPageSection.Core, false),
            new("IntegrationsNavItem", "Integrations", "Menu_Integrations_Title", SymbolRegular.Add12, typeof(IntegrationsPage), SettingsPageSection.Core),
            new("DeploymentNavItem", "Deployment", "Common_Deployment", SymbolRegular.PlaySettings20, typeof(BehaviourPage), SettingsPageSection.Core),
            new("AppearanceNavItem", "Appearance", "Menu_Appearance_Title", SymbolRegular.Color24, typeof(AppearancePage), SettingsPageSection.Core, false),
            new("FastFlagSettingsNavItem", "FastFlag Settings", "Ui_Nav_FastFlagSettings", SymbolRegular.Settings28, typeof(FastFlagsPage), SettingsPageSection.Configuration, Tag: "FlagBadge"),
            new("FastFlagEditorNavItem", "FastFlag Editor", "Ui_Nav_FastFlagEditor", SymbolRegular.Flag28, typeof(FastFlagEditorPage), SettingsPageSection.Configuration),
            new("ModsNavItem", "Mods", "Menu_Mods_Title", SymbolRegular.WrenchScrewdriver20, typeof(ModsPage), SettingsPageSection.Configuration),
            new("GlobalNavItem", "Global", "Ui_Nav_Global", SymbolRegular.GlobeLocation20, typeof(GBSEditorPage), SettingsPageSection.Footer),
            new("ExtensionsNavItem", "Extensions", "Ui_Nav_Extensions", SymbolRegular.CubeAdd20, typeof(ExtensionPage), SettingsPageSection.Footer, Available: WindowsAndLinux),
            new("ManagerNavItem", "Manager", "Ui_Nav_Manager", SymbolRegular.ArrowDownload24, typeof(DownloadsPage), SettingsPageSection.Footer, Available: WindowsOnly),
            new("ShortcutsNavItem", "Shortcuts", "Common_Shortcuts", SymbolRegular.Apps32, typeof(ShortcutsPage), SettingsPageSection.Footer),
            new("SettingsNavItem", "Settings", "Ui_Nav_Settings", SymbolRegular.Settings28, typeof(ChannelPage), SettingsPageSection.Footer),
        };

    public static IReadOnlyList<SettingsPageEntry> ExtraPages { get; } =
        new SettingsPageEntry[]
        {
            new("LibraryPage", "Library", "Ui_Pages_Library", SymbolRegular.Apps24, typeof(LibraryPage), SettingsPageSection.Extra),
            new("PrivateServersPage", "Private Servers", "Library_PrivateServersTab", SymbolRegular.Server24, typeof(PrivateServersPage), SettingsPageSection.Extra),
            new("VoidstrapModsPage", "Voidstrap Mods", "Ui_Nav_VoidstrapMods", SymbolRegular.PuzzlePiece24, typeof(VoidstrapModsPage), SettingsPageSection.Extra),
            new("ModPacksPage", "Mod Packs", "Ui_Mods_ModPacks", SymbolRegular.Box24, typeof(ModPacksPage), SettingsPageSection.Extra),
            new("FriendsPage", "Friends", "Ui_Friends_Title", SymbolRegular.People24, typeof(FriendsPage), SettingsPageSection.Extra),
            new("AccountsPage", "Accounts", "Accounts_Title", SymbolRegular.Person24, typeof(AccountsPage), SettingsPageSection.Extra),
            new("NewsPage", "News", "Ui_Nav_News", SymbolRegular.News24, typeof(NewsPage), SettingsPageSection.Extra),
        };

    public static IEnumerable<SettingsPageEntry> AllAvailablePages =>
        SidebarPages.Concat(ExtraPages).Where(entry => entry.IsAvailable);
}
