using Voidstrap.Core.Search;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed record SearchRow(HighlightedText Title)
{
    public string Key { get; init; } = "";

    public SearchEntry? Entry { get; init; }

    public SearchGroup? OpensGroup { get; init; }

    public SymbolRegular Icon { get; init; }

    public HighlightedText Subtitle { get; init; } = HighlightedText.Plain("");

    public string Detail { get; init; } = "";

    public string Shortcut { get; init; } = "";

    public string? ImageUrl { get; init; }

    public bool IsHeader => Entry == null && OpensGroup == null;

    public bool HasSubtitle => Subtitle.Text.Length > 0;

    public bool HasShortcut => Shortcut.Length > 0;

    public bool IsUser => Entry?.Group == SearchGroup.Users;

    public bool HasImage => ImageUrl != null;

    public override string ToString() => Title.Text;

    public bool LooksLike(SearchRow other) =>
        (Key, Icon, Detail, Shortcut, ImageUrl) == (other.Key, other.Icon, other.Detail, other.Shortcut, other.ImageUrl)
        && Title.Text == other.Title.Text
        && Subtitle.Text == other.Subtitle.Text;

    public static SearchRow Header(string title) => new(HighlightedText.Plain(title));

    public static SearchRow Of(SearchEntry entry, SearchQuery query)
    {
        HighlightedText title = HighlightedText.Find(entry.Title, query);
        string subtitle = entry.Place;
        if (title.Ranges.Count == 0 && !query.IsEmpty && ReasonFor(entry, query) is { } reason)
            subtitle = subtitle.Length > 0 ? subtitle + "  \u00B7  " + reason : reason;
        return new SearchRow(title)
        {
            Key = entry.Id,
            Entry = entry,
            Icon = entry.Icon,
            Subtitle = HighlightedText.Find(subtitle, query),
            Detail = entry.Detail,
            Shortcut = entry.Shortcut,
            ImageUrl = entry.ImageUrl,
        };
    }

    private static string? ReasonFor(SearchEntry entry, SearchQuery query) =>
        entry.Parts
            .Where(static part => part.Field is SearchField.Keyword or SearchField.Translation or SearchField.Description && !string.IsNullOrEmpty(part.Text))
            .OrderBy(static part => part.Field == SearchField.Description)
            .Select(static part => part.Text)
            .FirstOrDefault(text => SearchHighlighter.Find(text, query).Count > 0);
}
