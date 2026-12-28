using Voidstrap.Core.Search;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class PageSource
{
    private const double MainPageBoost = 0.12;

    private const double SubPageBoost = 0.06;

    public static IEnumerable<SearchEntry> Read(SearchContext context) => AppPages.Available.Select(page => Describe(page, context));

    public static string TitleOf(AppPage page, SearchContext context)
    {
        string title = context.Text.Show(page.TitleKey);
        return page.SidebarKey != null && context.SidebarNames.TryGetValue(page.SidebarKey, out string? name)
            ? MainWindow.NormalizeSidebarName(name, title)
            : title;
    }

    private static SearchEntry Describe(AppPage page, SearchContext context)
    {
        string title = TitleOf(page, context);
        AppPage? host = page.Host == null ? null : AppPages.Find(page.Host);
        return new SearchEntry("Page." + page.Name, SearchGroup.Pages, title, page.Icon, window => window.OpenPage(page))
        {
            Place = host == null ? "" : TitleOf(host, context),
            Shortcut = MainWindow.GetNavShortcutLabel(page.Type),
            StartSection = page.Host != null || page.SidebarKey == null && page.Open == null ? ""
                : page.Section switch
                {
                    "Core" => Strings.Ui_Nav_Core,
                    "Configuration" => Strings.Ui_Nav_Configuration,
                    "Footer" => Strings.Ui_Appearance_TabApplication,
                    _ => Strings.Ui_Main_PalettePages,
                },
            Boost = page.Host == null ? MainPageBoost : SubPageBoost,
            Parts =
            [
                new SearchPart(SearchField.Title, title),
                .. context.Text.Describe(SearchField.Title, page.TitleKey),
                .. page.Names.Select(static name => new SearchPart(SearchField.Code, name)),
            ],
        };
    }
}
