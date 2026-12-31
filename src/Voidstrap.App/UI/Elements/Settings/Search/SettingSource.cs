using System.Reflection;
using System.Windows;
using Voidstrap.Core;
using Voidstrap.Core.Search;
using Voidstrap.Integrations.TextureSwaps;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class SettingSource
{
    private static readonly Lazy<IReadOnlyList<SettingsCatalogEntry>> Catalog = new(ReadCatalog, LazyThreadSafetyMode.PublicationOnly);

    public static IEnumerable<SearchEntry> Read(SearchContext context)
    {
        Dictionary<string, AppPage> pages = AppPages.Available.DistinctBy(static page => page.Type).ToDictionary(static page => page.Type.Name);
        HashSet<string> pageTitles = AppPages.All.Select(static page => page.TitleKey).ToHashSet(StringComparer.Ordinal);
        foreach (SettingsCatalogEntry setting in Catalog.Value)
        {
            if (pages.TryGetValue(setting.Page, out AppPage? page) && !pageTitles.Contains(setting.Title.Key) && !context.Text.English(setting.Title).EndsWith('.'))
                yield return Describe(setting, page, context);
        }
    }

    public static SettingsCatalogEntry? FindOn(AppPage page, string text, SearchContext context)
    {
        List<SettingsCatalogEntry> settings = Catalog.Value.Where(setting => setting.Page == page.Type.Name).ToList();
        SearchIndex<SettingsCatalogEntry> index = new(settings, setting => Describe(setting, page, context).Parts);
        return index.Search(text, BoostOf).Hits.Select(static hit => hit.Item).FirstOrDefault();
    }

    private static SearchEntry Describe(SettingsCatalogEntry setting, AppPage page, SearchContext context)
    {
        SearchText text = context.Text;
        string pageTitle = PageSource.TitleOf(page, context);
        return new SearchEntry(setting.Id, SearchGroup.Settings, text.Show(setting.Title), IconOf(setting.Kind), window => window.OpenSetting(page, setting))
        {
            Place = string.Join(SearchText.PlaceSeparator, setting.Containers.Select(text.Show).Prepend(pageTitle)),
            Boost = BoostOf(setting),
            Parts = [.. PartsOf(setting, text), new SearchPart(SearchField.Place, pageTitle), .. text.Describe(SearchField.Place, page.TitleKey)],
        };
    }

    internal static IEnumerable<SearchPart> PartsOf(SettingsCatalogEntry setting, SearchText text) =>
        [
            .. text.Describe(SearchField.Title, setting.Title),
            .. setting.Choices.SelectMany(choice => text.Describe(SearchField.Keyword, choice)),
            .. setting.Containers.SelectMany(container => text.Describe(SearchField.Place, container)),
            .. text.Describe(SearchField.Description, setting.Description),
            .. setting.Bindings.Select(static binding => new SearchPart(SearchField.Code, binding)),
        ];

    internal static double BoostOf(SettingsCatalogEntry setting) => setting.Kind switch
    {
        SettingsCatalogKind.Setting => 0.08 - 0.02 * Math.Min(4, setting.Containers.Count),
        SettingsCatalogKind.Tab => 0.04,
        SettingsCatalogKind.Section => 0.02,
        _ => -0.04,
    };

    internal static SymbolRegular IconOf(SettingsCatalogKind kind) => kind switch
    {
        SettingsCatalogKind.Tab => SymbolRegular.Layer24,
        SettingsCatalogKind.Section => SymbolRegular.List24,
        SettingsCatalogKind.Button => SymbolRegular.CursorClick24,
        _ => SymbolRegular.Options24,
    };

    private static IReadOnlyList<SettingsCatalogEntry> ReadCatalog() =>
        [.. SettingsCatalog.Load().Where(IsAvailable), .. TextureSwaps.All.SelectMany(DescribeSwap)];

    internal static bool IsAvailable(SettingsCatalogEntry setting) =>
        (setting.Source != nameof(NvidiaFastFlagsPage) || (Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsLinux) && GpuInventory.HasNvidia)
        && setting.Platforms.All(IsVisible);

    private static bool IsVisible(string platform) =>
        typeof(PlatformFeatureVisibility).GetProperty(platform, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not Visibility visibility
        || visibility == Visibility.Visible;

    private static IEnumerable<SettingsCatalogEntry> DescribeSwap(TextureSwap swap)
    {
        yield return Card(swap.Title, swap.Description, []);
        foreach (SwapOption option in swap.Options)
            yield return Card(option.Title, option.Description, [SearchText.KeyText(swap.Title)]);

        SettingsCatalogEntry Card(string title, string description, IReadOnlyList<CatalogText> containers) =>
            new("TextureSwaps.Card." + title, nameof(AdvancedFastFlagsPage), nameof(AdvancedFastFlagsPage), SettingsCatalogKind.Setting, nameof(TextureSwapCard), swap.Title, SearchText.KeyText(title), SearchText.KeyText(description), containers, [], [], []);
    }
}
