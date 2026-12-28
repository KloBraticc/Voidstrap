using Voidstrap.Core.Search;
using Voidstrap.Integrations.Plugins;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class ModSource
{
    public static IEnumerable<SearchEntry> Read(SearchContext context) =>
        [.. ReadContentMods(context), .. ReadVoidstrapMods(context), .. ReadModPages(context)];

    private static IEnumerable<SearchEntry> ReadContentMods(SearchContext context)
    {
        AppPage page = AppPages.Find(typeof(ModsPage))!;
        string place = PageSource.TitleOf(page, context);
        return ManagedModStore.Load().Select(mod => new SearchEntry("Mod." + mod.Id, SearchGroup.Mods, mod.Name, page.Icon, window => window.OpenPage(page, shown => ((ModsPage)shown).ShowMod(mod.Name)))
        {
            Place = place,
            Detail = mod.Enabled ? "" : Strings.Ui_VoidstrapMods_DisabledBadge,
            Parts = [new SearchPart(SearchField.Title, mod.Name), .. context.Text.Describe(SearchField.Place, page.TitleKey)],
        });
    }

    private static IEnumerable<SearchEntry> ReadVoidstrapMods(SearchContext context)
    {
        AppPage page = AppPages.Find(typeof(VoidstrapModsPage))!;
        string place = PageSource.TitleOf(page, context);
        return PluginHost.ListMods().Select(mod => new SearchEntry("VoidstrapMod." + mod.Name, SearchGroup.Mods, mod.Name, page.Icon, window => window.OpenPage(page))
        {
            Place = place,
            Detail = mod.Loaded ? "" : Strings.Ui_VoidstrapMods_DisabledBadge,
            Parts = [new SearchPart(SearchField.Title, mod.Name), new SearchPart(SearchField.Description, mod.Description), .. context.Text.Describe(SearchField.Place, page.TitleKey)],
        });
    }

    private static IEnumerable<SearchEntry> ReadModPages(SearchContext context)
    {
        string place = context.Text.Show("Ui_Main_ModPages");
        foreach (PluginSidebar.ModPageInfo page in PluginSidebar.GetModPages())
            yield return Describe(page.Plugin, page.Id, page.Title, page.Icon, window => window.OpenModCustomPage(page));
        foreach (PluginModPages.ModPageEntry page in PluginModPages.GetEntries())
            yield return Describe(page.Plugin, page.Id, page.Title, page.Icon, window => window.OpenModPageEntry(page));

        SearchEntry Describe(string plugin, string id, string title, string icon, Action<MainWindow> open) =>
            new("ModPage." + plugin + "." + id, SearchGroup.Mods, title, Enum.TryParse(icon, true, out SymbolRegular symbol) ? symbol : SymbolRegular.Apps24, open)
            {
                Place = place + SearchText.PlaceSeparator + plugin,
                Parts = [new SearchPart(SearchField.Title, title), new SearchPart(SearchField.Place, plugin)],
            };
    }
}
