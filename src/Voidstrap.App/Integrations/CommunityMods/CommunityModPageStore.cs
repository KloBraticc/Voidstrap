namespace Voidstrap.Integrations.CommunityMods;

internal sealed class CommunityModFirstPage
{
    public DateTime SavedUtc { get; init; }

    public bool HasMore { get; init; }

    public List<CommunityModEntry> Entries { get; init; } = [];
}

internal static class CommunityModPageStore
{
    private const long MaxFileBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private static string CategoriesPath => Path.Combine(Paths.Cache, "ModPacks", "Categories.json");

    private static string PagePath(string source) =>
        Path.Combine(Paths.Cache, "ModPacks", source == MarketplaceCatalog.SourceName ? "Marketplace.json" : "GameBanana.json");

    public static CommunityModFirstPage? LoadPage(string source)
    {
        CommunityModFirstPage? page = Read<CommunityModFirstPage>(PagePath(source));
        page?.Entries.RemoveAll(entry => !CommunityModGuard.InspectListing(entry).Allowed || entry.SourceName != source);
        return page is { Entries.Count: > 0 } ? page : null;
    }

    public static List<CommunityModCategory> LoadCategories() => Read<List<CommunityModCategory>>(CategoriesPath) ?? [];

    public static void SavePage(string source, CommunityModFirstPage page) =>
        Write(
            PagePath(source),
            new CommunityModFirstPage
            {
                SavedUtc = page.SavedUtc,
                HasMore = page.HasMore,
                Entries = page.Entries.ConvertAll(static entry => entry.ToListing()),
            }
        );

    public static void SaveCategories(IReadOnlyList<CommunityModCategory> categories) => Write(CategoriesPath, categories);

    private static T? Read<T>(string path)
        where T : class
    {
        const string LOG_IDENT = "CommunityModPageStore::Read";
        try
        {
            return File.Exists(path) ? JsonFile.Deserialize<T>(path, Options, MaxFileBytes) : null;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved mod list could not be read: " + ex.Message);
            return null;
        }
    }

    private static void Write<T>(string path, T value)
    {
        const string LOG_IDENT = "CommunityModPageStore::Write";
        try
        {
            JsonFile.SerializeAtomic(path, value, Options, false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The mod list could not be saved: " + ex.Message);
        }
    }
}
