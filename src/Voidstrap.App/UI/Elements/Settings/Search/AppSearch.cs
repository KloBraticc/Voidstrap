using Voidstrap.Core.Search;

namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed class AppSearch
{
    private static readonly Func<SearchContext, IEnumerable<SearchEntry>>[] Sources =
    [
        PageSource.Read,
        SettingSource.Read,
        ActionSource.Read,
        FastFlagSource.Read,
        ModSource.Read,
        AccountSource.Read,
        GameSource.Read,
    ];

    private readonly SearchIndex<SearchEntry> _index;

    private readonly Dictionary<string, SearchEntry> _byId;

    private AppSearch(List<SearchEntry> entries)
    {
        _byId = entries.DistinctBy(static entry => entry.Id).ToDictionary(static entry => entry.Id, StringComparer.Ordinal);
        Entries = entries;
        _index = new SearchIndex<SearchEntry>(entries, static entry => entry.Parts);
    }

    public IReadOnlyList<SearchEntry> Entries { get; }

    public SearchEntry? Find(string id) => _byId.GetValueOrDefault(id);

    public SearchResults<SearchEntry> Search(string text, IReadOnlyDictionary<string, double> boosts, CancellationToken token) =>
        _index.Search(text, entry => entry.Boost + boosts.GetValueOrDefault(entry.Id), token);

    public static Task<AppSearch> BuildAsync()
    {
        SearchContext context = SearchContext.Capture();
        return Task.Run(() => Build(Sources, context));
    }

    public static AppSearch Build(IEnumerable<Func<SearchContext, IEnumerable<SearchEntry>>> sources, SearchContext context)
    {
        const string LOG_IDENT = "AppSearch::Build";
        List<SearchEntry> entries = [];
        foreach (Func<SearchContext, IEnumerable<SearchEntry>> read in sources)
        {
            try
            {
                entries.AddRange(read(context).ToList());
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, read.Method.DeclaringType?.Name + " could not be read: " + ex.Message);
            }
        }
        return new AppSearch(entries);
    }
}
