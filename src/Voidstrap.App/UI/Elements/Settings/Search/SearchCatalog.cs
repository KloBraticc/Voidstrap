namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed record SearchCatalog(Func<Task<AppSearch>> Build, Func<string> Placeholder, IReadOnlyList<SearchGroup> Online)
{
    public static SearchCatalog App { get; } = new(AppSearch.BuildAsync, static () => Strings.Ui_Main_SearchTitle, [SearchGroup.Games, SearchGroup.Users]);
}
