using Voidstrap.UI.Elements.Settings.Pages;

namespace Voidstrap.UI.Elements.Settings;

internal static class SettingsSubPages
{
    internal static readonly Type[] All =
    [
        typeof(OverlaysPage),
        typeof(ModGeneratorPage),
        typeof(EmoteManagerPage),
        typeof(AdvancedGeneralPage),
        typeof(AdvancedMatchmakerPage),
        typeof(DeploymentControllerPage),
        typeof(AdvancedFastFlagsPage),
    ];

    internal static Type? Pending;

    internal static Type? HostOf(Type? pageType)
    {
        if (pageType == typeof(OverlaysPage) || pageType == typeof(ModGeneratorPage) || pageType == typeof(EmoteManagerPage))
            return typeof(ModsPage);
        if (
            pageType == typeof(AdvancedGeneralPage)
            || pageType == typeof(AdvancedMatchmakerPage)
            || pageType == typeof(DeploymentControllerPage)
        )
            return typeof(BehaviourPage);
        if (pageType == typeof(AdvancedFastFlagsPage))
            return typeof(FastFlagsPage);
        return null;
    }

    internal static void AddNames(Dictionary<Type, string> pages)
    {
        foreach (Type subPage in All)
        {
            if (HostOf(subPage) is Type host && pages.TryGetValue(host, out string? hostName))
                pages.TryAdd(subPage, hostName + " › " + TitleOf(subPage));
        }
    }

    private static string TitleOf(Type pageType)
    {
        if (pageType == typeof(OverlaysPage))
            return Strings.Ui_Mods_Overlays;
        if (pageType == typeof(ModGeneratorPage))
            return Strings.Ui_ModGen_ModGenerator;
        if (pageType == typeof(EmoteManagerPage))
            return Strings.Ui_EmoteMgr_Title;
        if (pageType == typeof(AdvancedGeneralPage))
            return Strings.Ui_Bootstrapper_AdvancedGeneral;
        if (pageType == typeof(AdvancedMatchmakerPage))
            return Strings.Ui_Bootstrapper_AdvancedMatchmakerOptions;
        if (pageType == typeof(AdvancedFastFlagsPage))
            return Strings.Ui_FastFlags_AdvancedFFlags;
        return Strings.Ui_Controller_Tab;
    }
}
