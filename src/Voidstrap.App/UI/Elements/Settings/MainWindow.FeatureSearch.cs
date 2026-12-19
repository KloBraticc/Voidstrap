using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Voidstrap.UI.Elements.Settings;

public partial class MainWindow
{
    private const int FeatureSearchNoMatch = int.MaxValue;

    private sealed partial class TopSearchEntry
    {
        public string Description { get; init; } = "";

        public FeatureSearchTokens? Tokens;
    }

    private sealed class FeatureSearchTokens
    {
        public string Title = "";

        public string[] TitleWords = Array.Empty<string>();

        public string Initials = "";

        public string[] AliasWords = Array.Empty<string>();

        public string[] DescriptionWords = Array.Empty<string>();

        public string[] IdentifierWords = Array.Empty<string>();
    }

    private sealed record FeatureSearchResult(List<TopSearchEntry> Entries, string? Suggestion);

    private sealed record FeatureSearchVocabulary(TopSearchEntry[] Source, Dictionary<string, int> Words);

    private static FeatureSearchVocabulary? _featureSearchVocabulary;

    private static readonly Dictionary<string, string[]> FeatureSearchSynonyms = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["fps"] = new[] { "framerate", "frame", "frames" },
        ["framerate"] = new[] { "fps", "frame" },
        ["ram"] = new[] { "memory" },
        ["memory"] = new[] { "ram" },
        ["gpu"] = new[] { "graphics", "renderer", "rendering" },
        ["graphics"] = new[] { "gpu", "rendering", "renderer", "quality" },
        ["lag"] = new[] { "performance", "latency", "ping", "fps" },
        ["ping"] = new[] { "latency", "network" },
        ["latency"] = new[] { "ping", "delay" },
        ["rpc"] = new[] { "discord", "presence" },
        ["presence"] = new[] { "discord", "rpc" },
        ["theme"] = new[] { "appearance", "color", "style" },
        ["color"] = new[] { "colour", "theme", "accent" },
        ["colour"] = new[] { "color", "accent" },
        ["background"] = new[] { "wallpaper", "backdrop" },
        ["wallpaper"] = new[] { "background", "backdrop" },
        ["font"] = new[] { "text", "typeface" },
        ["zoom"] = new[] { "scale", "size" },
        ["scale"] = new[] { "zoom", "size" },
        ["sound"] = new[] { "audio", "volume" },
        ["audio"] = new[] { "sound", "volume" },
        ["volume"] = new[] { "sound", "audio" },
        ["mic"] = new[] { "microphone" },
        ["cursor"] = new[] { "mouse", "crosshair" },
        ["mouse"] = new[] { "cursor", "sensitivity" },
        ["crosshair"] = new[] { "cursor", "reticle" },
        ["keybind"] = new[] { "shortcut", "hotkey", "key" },
        ["shortcut"] = new[] { "hotkey", "keybind" },
        ["hotkey"] = new[] { "shortcut", "keybind" },
        ["startup"] = new[] { "boot", "launch" },
        ["launch"] = new[] { "start", "startup" },
        ["update"] = new[] { "version", "upgrade" },
        ["flag"] = new[] { "fastflag", "fastflags", "fflag" },
        ["flags"] = new[] { "fastflag", "fastflags", "fflag" },
        ["fflag"] = new[] { "fastflag", "fastflags", "flag" },
        ["mod"] = new[] { "mods", "modding" },
        ["language"] = new[] { "translate", "translation", "locale" },
        ["translate"] = new[] { "language", "translation" },
        ["notification"] = new[] { "alert", "notify", "toast" },
        ["alert"] = new[] { "notification", "notify" },
        ["region"] = new[] { "server", "datacenter", "location" },
        ["server"] = new[] { "region", "datacenter" },
        ["account"] = new[] { "login", "profile" },
        ["login"] = new[] { "account", "sign" },
        ["blur"] = new[] { "acrylic", "transparency" },
        ["transparency"] = new[] { "blur", "acrylic", "opacity" },
        ["animation"] = new[] { "motion", "transition" },
        ["uninstall"] = new[] { "remove" },
        ["delete"] = new[] { "remove", "clear" },
        ["reset"] = new[] { "default", "restore" },
        ["backup"] = new[] { "export", "save" },
        ["record"] = new[] { "recording", "capture", "clip" },
        ["recording"] = new[] { "record", "capture" },
        ["screenshot"] = new[] { "capture" },
        ["fullscreen"] = new[] { "window", "borderless" },
        ["resolution"] = new[] { "display", "screen" },
        ["monitor"] = new[] { "display", "screen" },
        ["display"] = new[] { "monitor", "screen" },
        ["vsync"] = new[] { "sync", "tearing" },
        ["shader"] = new[] { "reshade", "shaders" },
        ["shaders"] = new[] { "reshade", "shader" },
        ["reshade"] = new[] { "shader", "shaders" },
    };

    private static FeatureSearchTokens GetFeatureSearchTokens(TopSearchEntry entry)
    {
        FeatureSearchTokens? tokens = entry.Tokens;
        if (tokens != null)
            return tokens;
        string title = entry.TargetText ?? "";
        string[] titleWords = SplitFeatureSearchWords(title);
        List<string> aliases = new List<string>();
        List<string> identifiers = new List<string>();
        foreach (string term in entry.TargetTerms.Concat(entry.ContainerTerms))
        {
            if (string.Equals(term, title, StringComparison.Ordinal) || string.Equals(term, entry.Description, StringComparison.Ordinal))
                continue;
            if (term.Contains(' ', StringComparison.Ordinal))
                aliases.AddRange(SplitFeatureSearchWords(term));
            else if (term.Contains('.', StringComparison.Ordinal) || term.Any(char.IsUpper))
                identifiers.AddRange(SplitFeatureSearchWords(term));
            else
                aliases.AddRange(SplitFeatureSearchWords(term));
        }
        tokens = new FeatureSearchTokens
        {
            Title = NormalizeSearchText(title),
            TitleWords = titleWords,
            Initials = new string(titleWords.Where(word => word.Length > 0 && char.IsLetterOrDigit(word[0])).Select(word => word[0]).ToArray()),
            AliasWords = aliases.Distinct(StringComparer.Ordinal).ToArray(),
            DescriptionWords = SplitFeatureSearchWords(entry.Description),
            IdentifierWords = identifiers.Distinct(StringComparer.Ordinal).ToArray(),
        };
        entry.Tokens = tokens;
        return tokens;
    }

    private static string[] SplitFeatureSearchWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<string>();
        List<string> words = new List<string>();
        StringBuilder current = new StringBuilder();
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (!char.IsLetterOrDigit(character))
            {
                FlushFeatureSearchWord(current, words);
                continue;
            }
            if (
                current.Length > 0
                && char.IsUpper(character)
                && (char.IsLower(text[index - 1]) || (index + 1 < text.Length && char.IsLower(text[index + 1]) && char.IsUpper(text[index - 1])))
            )
                FlushFeatureSearchWord(current, words);
            current.Append(char.ToLowerInvariant(character));
        }
        FlushFeatureSearchWord(current, words);
        return words.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static void FlushFeatureSearchWord(StringBuilder current, List<string> words)
    {
        if (current.Length == 0)
            return;
        words.Add(current.ToString());
        current.Clear();
    }

    private static int FeatureSearchTypoLimit(int length) => length >= 8 ? 2 : length >= 4 ? 1 : 0;

    private static int MatchFeatureSearchWords(string[] words, string term, bool allowTypos)
    {
        int best = FeatureSearchNoMatch;
        foreach (string word in words)
        {
            if (word.Length == 0)
                continue;
            if (string.Equals(word, term, StringComparison.Ordinal))
                return 0;
            if (word.StartsWith(term, StringComparison.Ordinal))
                best = Math.Min(best, 1);
            else if (term.Length >= 3 && word.Contains(term, StringComparison.Ordinal))
                best = Math.Min(best, 3);
        }
        if (best != FeatureSearchNoMatch || !allowTypos)
            return best;
        int limit = FeatureSearchTypoLimit(term.Length);
        if (limit == 0)
            return best;
        foreach (string word in words)
        {
            if (Math.Abs(word.Length - term.Length) <= limit && LevenshteinDistance(word, term) <= limit)
                best = Math.Min(best, 4);
            else if (word.Length > term.Length && LevenshteinDistance(word[..term.Length], term) <= limit)
                best = Math.Min(best, 5);
        }
        return best;
    }

    private static int ScoreFeatureSearchTerm(FeatureSearchTokens tokens, string[] pageWords, string term, bool shortQuery)
    {
        int best = FeatureSearchNoMatch;
        void Consider(int match, int weight)
        {
            if (match != FeatureSearchNoMatch)
                best = Math.Min(best, match * 10 + weight);
        }
        Consider(MatchFeatureSearchWords(tokens.TitleWords, term, !shortQuery), 0);
        if (term.Length >= 2 && tokens.Title.Contains(term, StringComparison.Ordinal))
            Consider(2, 0);
        if (shortQuery)
            return best;
        Consider(MatchFeatureSearchWords(tokens.AliasWords, term, true), 20);
        Consider(MatchFeatureSearchWords(pageWords, term, false), 25);
        Consider(MatchFeatureSearchWords(tokens.IdentifierWords, term, false), 30);
        Consider(MatchFeatureSearchWords(tokens.DescriptionWords, term, term.Length >= 5), 40);
        if (best <= 10 || !FeatureSearchSynonyms.TryGetValue(term, out string[]? synonyms))
            return best;
        foreach (string synonym in synonyms)
        {
            Consider(MatchFeatureSearchWords(tokens.TitleWords, synonym, false), 8);
            Consider(MatchFeatureSearchWords(tokens.AliasWords, synonym, false), 28);
            Consider(MatchFeatureSearchWords(tokens.DescriptionWords, synonym, false), 48);
        }
        return best;
    }

    private static int ScoreFeatureSearchEntry(TopSearchEntry entry, string[] pageWords, string normalizedQuery, string[] terms)
    {
        if (terms.Length == 0)
            return 0;
        FeatureSearchTokens tokens = GetFeatureSearchTokens(entry);
        if (string.Equals(tokens.Title, normalizedQuery, StringComparison.Ordinal))
            return 0;
        bool shortQuery = normalizedQuery.Length <= 2;
        int total = 0;
        bool titleHit = false;
        foreach (string term in terms)
        {
            int score = ScoreFeatureSearchTerm(tokens, pageWords, term, shortQuery);
            if (score == FeatureSearchNoMatch)
            {
                total = FeatureSearchNoMatch;
                break;
            }
            titleHit |= score < 20;
            total += score + 5;
        }
        if (terms.Length == 1 && normalizedQuery.Length >= 2 && tokens.Initials.Length >= 2 && tokens.Initials.StartsWith(normalizedQuery, StringComparison.Ordinal))
            total = Math.Min(total, 12);
        if (total == FeatureSearchNoMatch)
            return total;
        if (tokens.Title.StartsWith(normalizedQuery, StringComparison.Ordinal))
            return Math.Min(total, 2);
        if (tokens.Title.Contains(normalizedQuery, StringComparison.Ordinal))
            return Math.Min(total, 6);
        if (!titleHit)
            total += 15;
        return total;
    }

    private static string[] SplitFeatureSearchQuery(string normalizedQuery) =>
        normalizedQuery.Split(separatorArray, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();

    private static FeatureSearchVocabulary GetFeatureSearchVocabulary(CommandPaletteSnapshot snapshot)
    {
        FeatureSearchVocabulary? cached = Volatile.Read(ref _featureSearchVocabulary);
        if (cached != null && ReferenceEquals(cached.Source, snapshot.Entries))
            return cached;
        Dictionary<string, int> words = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(IEnumerable<string> source)
        {
            foreach (string word in source)
            {
                if (word.Length >= 3 && word.All(char.IsLetter))
                    words[word] = words.GetValueOrDefault(word) + 1;
            }
        }
        foreach (TopSearchEntry entry in snapshot.Entries)
        {
            FeatureSearchTokens tokens = GetFeatureSearchTokens(entry);
            Add(tokens.TitleWords);
            Add(tokens.AliasWords);
        }
        foreach (string pageName in snapshot.PageNames.Values)
            Add(SplitFeatureSearchWords(pageName));
        FeatureSearchVocabulary built = new FeatureSearchVocabulary(snapshot.Entries, words);
        Volatile.Write(ref _featureSearchVocabulary, built);
        return built;
    }

    private static string? SuggestFeatureSearchQuery(CommandPaletteSnapshot snapshot, string[] terms)
    {
        if (terms.Length == 0)
            return null;
        Dictionary<string, int> words = GetFeatureSearchVocabulary(snapshot).Words;
        bool changed = false;
        string[] corrected = new string[terms.Length];
        for (int index = 0; index < terms.Length; index++)
        {
            string term = terms[index];
            corrected[index] = term;
            int limit = FeatureSearchTypoLimit(term.Length);
            if (limit == 0 || !term.All(char.IsLetter) || words.Keys.Any(word => word.StartsWith(term, StringComparison.Ordinal)))
                continue;
            string? best = null;
            int bestDistance = int.MaxValue;
            int bestCount = 0;
            foreach ((string word, int count) in words)
            {
                if (Math.Abs(word.Length - term.Length) > limit)
                    continue;
                int distance = LevenshteinDistance(word, term);
                if (distance > limit)
                    continue;
                if (distance < bestDistance || (distance == bestDistance && count > bestCount))
                {
                    best = word;
                    bestDistance = distance;
                    bestCount = count;
                }
            }
            if (best == null)
                continue;
            corrected[index] = best;
            changed = true;
        }
        return changed ? string.Join(' ', corrected) : null;
    }

    private static FeatureSearchResult RankFeatureSearch(CommandPaletteSnapshot snapshot, CancellationToken token)
    {
        string normalizedQuery = NormalizeSearchText(snapshot.Query);
        string[] terms = SplitFeatureSearchQuery(normalizedQuery);
        Dictionary<Type, (string Normalized, string[] Words)> pages = snapshot.PageNames.ToDictionary(
            pair => pair.Key,
            pair => (NormalizeSearchText(pair.Value), SplitFeatureSearchWords(pair.Value))
        );
        List<(TopSearchEntry Entry, int Score)> scored = new List<(TopSearchEntry, int)>();
        for (int index = 0; index < snapshot.Entries.Length; index++)
        {
            if ((index & 63) == 0)
                token.ThrowIfCancellationRequested();
            TopSearchEntry entry = snapshot.Entries[index];
            if (!pages.TryGetValue(entry.PageType, out var page) || string.Equals(entry.NormalizedTargetText, page.Normalized, StringComparison.Ordinal))
                continue;
            int score = ScoreFeatureSearchEntry(entry, page.Words, normalizedQuery, terms);
            if (score < FeatureSearchNoMatch)
                scored.Add((entry, score));
        }
        token.ThrowIfCancellationRequested();
        List<TopSearchEntry> ranked = scored
            .OrderBy(item => item.Score)
            .ThenBy(item => (item.Entry.TargetText ?? item.Entry.DisplayText).Length)
            .Select(item => item.Entry)
            .Take(CommandPaletteMaxSettings * 4)
            .ToList();
        bool strong = scored.Any(item => item.Score < 20);
        return new FeatureSearchResult(ranked, strong ? null : SuggestFeatureSearchQuery(snapshot, terms));
    }

    private static string FeatureSearchSubtitle(TopSearchEntry entry, string query)
    {
        if (entry.Description.Length == 0)
            return "";
        FeatureSearchTokens tokens = GetFeatureSearchTokens(entry);
        string[] terms = SplitFeatureSearchQuery(NormalizeSearchText(query));
        if (terms.Length == 0 || terms.All(term => tokens.Title.Contains(term, StringComparison.Ordinal)))
            return "";
        return entry.Description;
    }

    private static string FeatureSearchLocation(TopSearchEntry entry, string pageName)
    {
        string? section = entry.ContainerTerms.LastOrDefault(term => !string.Equals(term, pageName, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(section) ? pageName : pageName + " › " + section;
    }

    private void ShowCommandPaletteSuggestion(string? suggestion)
    {
        if (string.IsNullOrEmpty(suggestion))
        {
            CommandPaletteSuggestion.Visibility = Visibility.Collapsed;
            return;
        }
        CommandPaletteSuggestionRun.Text = suggestion;
        if (CommandPaletteSuggestion.Visibility == Visibility.Visible)
            return;
        CommandPaletteSuggestion.Visibility = Visibility.Visible;
        CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        Duration duration = new Duration(TimeSpan.FromMilliseconds(220));
        CommandPaletteSuggestion.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
        CommandPaletteSuggestionSlide.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(10.0, 0.0, duration) { EasingFunction = ease }
        );
    }

    private bool AcceptCommandPaletteSuggestion()
    {
        if (CommandPaletteSuggestion.Visibility != Visibility.Visible || string.IsNullOrEmpty(CommandPaletteSuggestionRun.Text))
            return false;
        CommandPaletteSearchBox.Text = CommandPaletteSuggestionRun.Text;
        CommandPaletteSearchBox.CaretIndex = CommandPaletteSearchBox.Text.Length;
        CommandPaletteSuggestion.Visibility = Visibility.Collapsed;
        FlushCommandPaletteTyping();
        FocusCommandPalette();
        return true;
    }

    private void CommandPaletteSuggestion_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = AcceptCommandPaletteSuggestion();
    }
}
