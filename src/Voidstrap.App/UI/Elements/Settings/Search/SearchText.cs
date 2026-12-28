using System.Resources;
using Voidstrap.Core;
using Voidstrap.Core.Search;

namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed class SearchText
{
    public const string PlaceSeparator = " \u203A ";

    private readonly ResourceSet? _english = Read(CultureInfo.InvariantCulture);

    private readonly ResourceSet? _current = Read(Locale.CurrentCulture);

    private readonly ResourceSet? _computer = Read(Locale.SystemUICulture);

    private readonly string? _autoTranslateTo = App.Settings.Prop.AutoTranslate ? App.Settings.Prop.AutoTranslateLanguage : null;

    public string Show(CatalogText text) => text.Key.Length > 0 ? Show(text.Key) : Translate(text.Plain);

    public string Show(string key) => Translate(Find(_current, key) ?? English(key));

    public string English(CatalogText text) => text.Key.Length > 0 ? English(text.Key) : text.Plain;

    public string English(string key) => Find(_english, key) ?? "";

    public IEnumerable<SearchPart> Describe(SearchField field, CatalogText text)
    {
        SearchField translated = field == SearchField.Title ? SearchField.Translation : field;
        HashSet<string> seen = new(StringComparer.Ordinal);
        string shown = Show(text);
        if (seen.Add(shown))
            yield return new SearchPart(field, shown);
        if (seen.Add(English(text)))
            yield return new SearchPart(translated, English(text));
        if (text.Key.Length > 0 && Find(_computer, text.Key) is { } known && seen.Add(known))
            yield return new SearchPart(translated, known);
    }

    public IEnumerable<SearchPart> Describe(SearchField field, string key) => Describe(field, KeyText(key));

    public static CatalogText KeyText(string key) => CatalogText.Read("{resources:Loc " + key + "}");

    private string Translate(string text) =>
        _autoTranslateTo != null && TranslationService.TryGetCached(text, _autoTranslateTo, out string translated) ? translated : text;

    private static ResourceSet? Read(CultureInfo culture) => Strings.ResourceManager.GetResourceSet(culture, true, true);

    private static string? Find(ResourceSet? texts, string key) =>
        (texts?.GetString(key.Replace('_', '.')) ?? texts?.GetString(key)) is { Length: > 0 } text ? text : null;
}
