using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal static class AccountPageCache
{
    private const int MaxGames = 1000;

    private const long MaxFileBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    private static readonly Lock Gate = new();

    private static readonly ConcurrentDictionary<long, byte> CheckedIcons = new();

    private static readonly ConcurrentDictionary<long, byte> CheckedArtwork = new();

    private static SavedPages? _saved;

    private static bool _saveQueued;

    private sealed class SavedPages
    {
        public Dictionary<long, AccountOverview> Accounts { get; set; } = [];

        public Dictionary<long, string> Icons { get; set; } = [];

        public Dictionary<long, string> Artwork { get; set; } = [];
    }

    private static string FilePath => Path.Combine(Paths.Cache, "AccountPages.json");

    public static AccountOverview? Find(long userId)
    {
        lock (Gate)
            return Load().Accounts.GetValueOrDefault(userId);
    }

    public static AccountOverview Update(long userId, Func<AccountOverview, AccountOverview> change)
    {
        lock (Gate)
        {
            AccountOverview before = Load().Accounts.GetValueOrDefault(userId) ?? new AccountOverview();
            AccountOverview after = change(before);
            if (after != before)
            {
                Load().Accounts[userId] = after;
                QueueSave();
            }
            return after;
        }
    }

    public static void Forget(long userId)
    {
        lock (Gate)
        {
            if (Load().Accounts.Remove(userId))
                QueueSave();
        }
    }

    public static string? FindIcon(long universeId)
    {
        lock (Gate)
            return Load().Icons.GetValueOrDefault(universeId);
    }

    public static string? FindArtwork(long universeId)
    {
        lock (Gate)
            return Load().Artwork.GetValueOrDefault(universeId);
    }

    public static Task RefreshIconsAsync(IEnumerable<long> universeIds, CancellationToken token) =>
        RefreshAsync(universeIds, CheckedIcons, static saved => saved.Icons, UniverseDetails.FetchIconUrlsAsync, token);

    public static Task RefreshArtworkAsync(IEnumerable<long> universeIds, CancellationToken token) =>
        RefreshAsync(universeIds, CheckedArtwork, static saved => saved.Artwork, UniverseDetails.FetchArtworkUrlsAsync, token);

    private static async Task RefreshAsync(
        IEnumerable<long> universeIds,
        ConcurrentDictionary<long, byte> known,
        Func<SavedPages, Dictionary<long, string>> pictures,
        Func<IEnumerable<long>, CancellationToken, Task<Dictionary<long, string>>> fetch,
        CancellationToken token
    )
    {
        List<long> wanted = universeIds.Where(id => id > 0 && !known.ContainsKey(id)).Distinct().ToList();
        if (wanted.Count == 0)
            return;
        Dictionary<long, string> found = await fetch(wanted, token).ConfigureAwait(false);
        lock (Gate)
        {
            Dictionary<long, string> saved = pictures(Load());
            bool changed = false;
            foreach ((long id, string url) in found)
            {
                known[id] = 0;
                if (saved.GetValueOrDefault(id) == url)
                    continue;
                saved.Remove(id);
                saved[id] = url;
                changed = true;
            }
            foreach (long id in saved.Keys.Take(Math.Max(0, saved.Count - MaxGames)).ToList())
            {
                saved.Remove(id);
                known.TryRemove(id, out _);
            }
            if (changed)
                QueueSave();
        }
    }

    private static SavedPages Load()
    {
        const string LOG_IDENT = "AccountPageCache::Load";
        if (_saved != null)
            return _saved;
        try
        {
            if (File.Exists(FilePath))
                _saved = JsonFile.Deserialize<SavedPages>(FilePath, JsonOptions.Tolerant, MaxFileBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved account pages could not be read, they are loaded again: " + ex.Message);
        }
        _saved ??= new SavedPages();
        _saved.Accounts ??= [];
        _saved.Icons ??= [];
        _saved.Artwork ??= [];
        return _saved;
    }

    private static void QueueSave()
    {
        if (_saveQueued)
            return;
        _saveQueued = true;
        _ = Task.Run(SaveAsync);
    }

    private static async Task SaveAsync()
    {
        const string LOG_IDENT = "AccountPageCache::SaveAsync";
        await Task.Delay(SaveDelay).ConfigureAwait(false);
        string contents;
        lock (Gate)
        {
            _saveQueued = false;
            contents = JsonSerializer.Serialize(Load());
        }
        try
        {
            JsonFile.WriteAtomicText(FilePath, contents, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The account pages could not be saved for next time: " + ex.Message);
        }
    }
}
