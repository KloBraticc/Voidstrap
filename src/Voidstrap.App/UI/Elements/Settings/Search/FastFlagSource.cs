using Voidstrap.Core.Search;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class FastFlagSource
{
    public static IEnumerable<SearchEntry> Read(SearchContext context)
    {
        AppPage page = AppPages.Find(typeof(FastFlagEditorPage))!;
        string place = PageSource.TitleOf(page, context);
        foreach ((string name, string value) in context.FastFlags)
        {
            yield return new SearchEntry("FastFlag." + name, SearchGroup.FastFlags, name, SymbolRegular.Flag24, window => window.OpenPage(page, shown => ((FastFlagEditorPage)shown).ShowFlag(name)))
            {
                Place = place,
                Detail = value,
                Parts = [new SearchPart(SearchField.Code, name)],
            };
        }
    }
}
