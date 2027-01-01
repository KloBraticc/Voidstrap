using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal static class RobloxPurchases
{
    private const int MaxPages = 5;

    private const int MaxSaved = 3000;

    private const long MaxFileBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LateArrivals = TimeSpan.FromDays(1);

    private static readonly object Lock = new();

    private static readonly ConcurrentDictionary<(long UserId, long UniverseId, long PlaceId), Task<bool>> Refreshes = new();

    private static readonly ConcurrentDictionary<(long UserId, long UniverseId, long PlaceId), DateTime> Checked = new();

    private static Dictionary<long, Account>? _accounts;

    public static event Action? Updated;

    public sealed class Account
    {
        public DateTime NewestUtc { get; set; }

        public List<RobloxPurchase> Purchases { get; set; } = [];
    }

    private static string FilePath => Path.Combine(Paths.Cache, "Purchases.json");

    public static IReadOnlyList<RobloxPurchase>? Find(long userId, long universeId, long placeId)
    {
        lock (Lock)
        {
            if (!Load().TryGetValue(userId, out Account? account))
                return null;
            List<RobloxPurchase> found = account.Purchases.FindAll(purchase => IsFrom(purchase, universeId, placeId));
            return found.Count > 0 || account.NewestUtc != default ? found : null;
        }
    }

    public static Task<bool> RefreshAsync(long userId, long universeId, long placeId)
    {
        if (userId <= 0 || (universeId <= 0 && placeId <= 0))
            return Task.FromResult(false);
        (long, long, long) key = (userId, universeId, placeId);
        if (Checked.TryGetValue(key, out DateTime at) && DateTime.UtcNow - at < FreshFor)
            return Task.FromResult(true);
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> running = Refreshes.GetOrAdd(key, gate.Task);
        if (ReferenceEquals(running, gate.Task))
            _ = Task.Run(() => RunAsync(userId, universeId, placeId, gate));
        return running;
    }

    private static async Task RunAsync(long userId, long universeId, long placeId, TaskCompletionSource<bool> gate)
    {
        const string LOG_IDENT = "RobloxPurchases::RunAsync";

        (long, long, long) key = (userId, universeId, placeId);
        bool complete = false;
        try
        {
            complete = await SyncAsync(userId, universeId, placeId).ConfigureAwait(false);
            if (complete)
            {
                Checked[key] = DateTime.UtcNow;
                await AddImagesAsync(userId, universeId, placeId).ConfigureAwait(false);
                Save();
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Your purchases could not be refreshed: " + ex.Message);
        }
        finally
        {
            Refreshes.TryRemove(key, out _);
            gate.TrySetResult(complete);
        }
    }

    private static async Task<bool> SyncAsync(long userId, long universeId, long placeId)
    {
        DateTime synced;
        lock (Lock)
            synced = Open(userId).NewestUtc;
        DateTime newest = synced == default ? DateTime.UnixEpoch : synced;
        string? cursor = null;
        for (int page = 0; page < MaxPages; page++)
        {
            RobloxPurchasePage? result = await RobloxEconomy.GetPurchasePageAsync(userId, cursor, CancellationToken.None).ConfigureAwait(false);
            if (result == null)
                return false;
            if (result.NewestUtc > newest)
                newest = result.NewestUtc;
            bool added;
            lock (Lock)
                added = Merge(Open(userId), result.Purchases).Any(purchase => IsFrom(purchase, universeId, placeId));
            if (added)
                Updated?.Invoke();
            if (string.IsNullOrEmpty(result.Cursor) || (synced != default && result.OldestUtc < synced - LateArrivals))
                break;
            cursor = result.Cursor;
        }
        lock (Lock)
            Open(userId).NewestUtc = newest;
        return true;
    }

    private static async Task AddImagesAsync(long userId, long universeId, long placeId)
    {
        IReadOnlyList<RobloxPurchase> purchases = Find(userId, universeId, placeId) ?? [];
        if (purchases.Count == 0)
            return;
        Dictionary<string, string> images = await RobloxEconomy.GetPurchaseImagesAsync(purchases, CancellationToken.None).ConfigureAwait(false);
        bool changed = false;
        lock (Lock)
        {
            List<RobloxPurchase> saved = Open(userId).Purchases;
            for (int index = 0; index < saved.Count; index++)
            {
                if (!images.TryGetValue(saved[index].Key, out string? image) || image == saved[index].ImageUrl)
                    continue;
                saved[index] = saved[index] with { ImageUrl = image };
                changed = true;
            }
        }
        if (changed)
            Updated?.Invoke();
    }

    private static List<RobloxPurchase> Merge(Account account, IReadOnlyList<RobloxPurchase> purchases)
    {
        HashSet<string> known = account.Purchases.Select(static purchase => purchase.Key).ToHashSet(StringComparer.Ordinal);
        List<RobloxPurchase> added = purchases.Where(purchase => known.Add(purchase.Key)).ToList();
        if (added.Count > 0)
            account.Purchases = account.Purchases.Concat(added).OrderByDescending(static purchase => purchase.CreatedUtc).Take(MaxSaved).ToList();
        return added;
    }

    private static bool IsFrom(RobloxPurchase purchase, long universeId, long placeId) =>
        universeId > 0 ? purchase.UniverseId == universeId : purchase.PlaceId == placeId;

    private static Account Open(long userId)
    {
        Dictionary<long, Account> accounts = Load();
        if (!accounts.TryGetValue(userId, out Account? account))
            accounts[userId] = account = new Account();
        return account;
    }

    private static Dictionary<long, Account> Load()
    {
        const string LOG_IDENT = "RobloxPurchases::Load";

        if (_accounts != null)
            return _accounts;
        try
        {
            if (File.Exists(FilePath))
                _accounts = JsonSerializer.Deserialize<Dictionary<long, Account>>(JsonFile.ReadText(FilePath, MaxFileBytes));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Saved purchases could not be read: " + ex.Message);
        }
        return _accounts ??= [];
    }

    private static void Save()
    {
        const string LOG_IDENT = "RobloxPurchases::Save";

        lock (Lock)
        {
            try
            {
                JsonFile.WriteAtomicText(FilePath, JsonSerializer.Serialize(Load()), false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Your purchases could not be saved: " + ex.Message);
            }
        }
    }
}
