namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed record SearchContext(
    SearchText Text,
    IReadOnlyDictionary<string, string> SidebarNames,
    IReadOnlyDictionary<string, string> FastFlags,
    IReadOnlyList<AppSettings.LibraryPin> LibraryPins
)
{
    public static SearchContext Capture() =>
        new(
            new SearchText(),
            new Dictionary<string, string>(App.Settings.Prop.SidebarNames ?? []),
            App.FastFlags.Prop.ToDictionary(static flag => flag.Key, static flag => flag.Value?.ToString() ?? ""),
            Voidstrap.Integrations.LibraryStore.Pins.ToList()
        );
}
