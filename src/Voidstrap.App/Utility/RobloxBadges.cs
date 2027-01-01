using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using Voidstrap.Integrations;

namespace Voidstrap.Utility;

public static class RobloxBadges
{
    public sealed record Badge(long Id, string Name, string Description, double WinRate, long AwardedCount, bool WinRateKnown = false);

    public sealed record Progress(IReadOnlyList<Badge> Badges, IReadOnlyDictionary<long, DateTime> Awarded, bool SignedIn)
    {
        public int Total => Badges.Count;

        public int Earned => Badges.Count(badge => Awarded.ContainsKey(badge.Id));
    }

    private const int MaximumPages = 20;

    private static readonly HttpClient Client = CreateClient();

    private sealed class AwardedRefusedException : Exception { }

    public sealed class RateLimitedException : Exception
    {
        public RateLimitedException()
            : base("Roblox is rate limiting badge requests") { }
    }

    private sealed class RateBucket
    {
        public readonly object Lock = new();

        public long CooldownUntilTicks;

        public long LastRateLimitTicks;

        public int ThrottleLevel;

        public RateBudget? Budget;
    }

    private sealed class SharedBadgeFetch
    {
        public readonly CancellationTokenSource Cancellation = new();

        private int _waiters;

        public Task<IReadOnlyList<Badge>> Task { get; set; } = null!;

        public void AddWaiter() => Interlocked.Increment(ref _waiters);

        public void ReleaseWaiter()
        {
            if (Interlocked.Decrement(ref _waiters) == 0 && !Task.IsCompleted)
            {
                try
                {
                    Cancellation.Cancel();
                }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private const int MaxThrottleLevel = 4;

    private const int MaxForegroundRateLimitedAttempts = 2;

    private const long MaxForegroundCooldownWaitMs = 5_000;

    private static readonly TimeSpan MaxCooldown = TimeSpan.FromSeconds(30);

    private static readonly RateBucket BadgeListBucket = new();

    internal const int OwnAwardedReserve = 2;

    private const int MaxAwardedAttempts = 3;

    private const int MinBudgetWaitMs = 250;

    internal static readonly RateBudget AwardedBudget = new(10);

    private static readonly RateBucket AwardedBucket = new() { Budget = AwardedBudget };

    private static readonly SemaphoreSlim RequestSlots = new(3, 3);

    private static readonly TimeSpan BadgeListLifetime = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan AwardedLifetime = TimeSpan.FromMinutes(3);

    private static readonly ConcurrentDictionary<long, (DateTime At, IReadOnlyList<Badge> Badges)> BadgeLists = new();

    private static readonly ConcurrentDictionary<long, SharedBadgeFetch> InFlightBadgeLists = new();

    private static readonly ConcurrentDictionary<
        (long User, long Universe),
        (DateTime At, IReadOnlyDictionary<long, DateTime> Awarded)
    > AwardedCache = new();

    private static readonly ConcurrentDictionary<long, string> IconCache = new();

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly TimeSpan StoredLifetime = TimeSpan.FromHours(6);

    private static readonly object StoreLock = new();

    private static Dictionary<string, StoredSummary>? _store;

    private static long _storeSavedTicks;

    private static int _foreground;

    private static int _friendScans;

    public sealed class StoredSummary
    {
        public int Earned { get; set; }

        public int Total { get; set; }

        public DateTime At { get; set; }
    }

    private static readonly SemaphoreSlim AccountGate = new(1, 1);

    private static string? _accountCookie;

    private static long _accountUserId;

    public static async Task<long> GetSignedInUserIdAsync(CancellationToken token)
    {
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
            return 0;
        await AccountGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_accountUserId > 0 && string.Equals(_accountCookie, cookie, StringComparison.Ordinal))
                return _accountUserId;
            RobloxAccount? account = await RobloxCookie.GetAccountAsync(cookie, token).ConfigureAwait(false);
            _accountCookie = cookie;
            _accountUserId = account?.UserId ?? 0;
            return _accountUserId;
        }
        finally
        {
            AccountGate.Release();
        }
    }

    public static bool TryGetCachedUserId(out long userId)
    {
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
        {
            userId = 0;
            return true;
        }
        long cached = Volatile.Read(ref _accountUserId);
        if (cached > 0 && string.Equals(Volatile.Read(ref _accountCookie), cookie, StringComparison.Ordinal))
        {
            userId = cached;
            return true;
        }
        userId = 0;
        return false;
    }

    public static bool TryGetCachedBadges(long universeId, out IReadOnlyList<Badge>? badges)
    {
        if (BadgeLists.TryGetValue(universeId, out var list) && DateTime.UtcNow - list.At <= BadgeListLifetime)
        {
            badges = list.Badges;
            return true;
        }
        badges = null;
        return false;
    }

    public static bool TryGetCachedAwarded(long userId, long universeId, out IReadOnlyDictionary<long, DateTime>? awarded)
    {
        if (userId > 0 && AwardedCache.TryGetValue((userId, universeId), out var cached) && DateTime.UtcNow - cached.At <= AwardedLifetime)
        {
            awarded = cached.Awarded;
            return true;
        }
        awarded = null;
        return false;
    }

    public static bool OwnProgressMustWait(int badgeCount) => AwardedBudget.WaitMs(Math.Min(AwardedBudget.Limit, (badgeCount + 99) / 100)) > 0;

    public static bool TryGetCachedIcon(long badgeId, out string? url) => IconCache.TryGetValue(badgeId, out url);

    public static void BeginForeground() => Interlocked.Increment(ref _foreground);

    public static void EndForeground() => Interlocked.Decrement(ref _foreground);

    public static void RecordProgress(long userId, long universeId, Progress progress) => Remember(userId, universeId, progress);

    public static bool TryGetCached(long universeId, long userId, out Progress? progress)
    {
        progress = null;
        if (!BadgeLists.TryGetValue(universeId, out var list) || DateTime.UtcNow - list.At > BadgeListLifetime)
            return false;
        if (userId <= 0)
        {
            progress = new Progress(list.Badges, new Dictionary<long, DateTime>(), false);
            return true;
        }
        if (!AwardedCache.TryGetValue((userId, universeId), out var awarded) || DateTime.UtcNow - awarded.At > AwardedLifetime)
            return false;
        progress = new Progress(list.Badges, awarded.Awarded, true);
        return true;
    }

    public static async Task WaitForForegroundAsync(CancellationToken token)
    {
        while (Volatile.Read(ref _foreground) > 0 || Volatile.Read(ref _friendScans) > 0)
            await Task.Delay(500, token).ConfigureAwait(false);
    }

    public static async Task WaitForOwnProgressAsync(CancellationToken token)
    {
        while (Volatile.Read(ref _foreground) > 0)
            await Task.Delay(250, token).ConfigureAwait(false);
    }

    public static void BeginFriendScan() => Interlocked.Increment(ref _friendScans);

    public static void EndFriendScan() => Interlocked.Decrement(ref _friendScans);

    public static bool TryGetStoredSummary(long universeId, long userId, out int earned, out int total, out bool fresh)
    {
        earned = -1;
        total = -1;
        fresh = false;
        lock (StoreLock)
        {
            Dictionary<string, StoredSummary> store = LoadStore();
            if (!store.TryGetValue(StoreKey(userId, universeId), out StoredSummary? summary))
                return false;
            earned = userId > 0 ? summary.Earned : -1;
            total = summary.Total;
            fresh = DateTime.UtcNow - summary.At < StoredLifetime;
            return true;
        }
    }

    private static string StoreKey(long userId, long universeId) =>
        userId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ":"
        + universeId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string StorePath => Path.Combine(Paths.Cache, "BadgeProgress.json");

    private static Dictionary<string, StoredSummary> LoadStore()
    {
        if (_store != null)
            return _store;
        try
        {
            if (File.Exists(StorePath) && new FileInfo(StorePath).Length < 4 * 1024 * 1024)
                _store = JsonSerializer.Deserialize<Dictionary<string, StoredSummary>>(File.ReadAllText(StorePath));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("RobloxBadges", "Stored badge progress could not be read: " + ex.Message);
        }
        _store ??= new Dictionary<string, StoredSummary>();
        return _store;
    }

    private static void Remember(long userId, long universeId, Progress progress)
    {
        lock (StoreLock)
        {
            Dictionary<string, StoredSummary> store = LoadStore();
            store[StoreKey(progress.SignedIn ? userId : 0, universeId)] = new StoredSummary
            {
                Earned = progress.SignedIn ? progress.Earned : 0,
                Total = progress.Total,
                At = DateTime.UtcNow,
            };
            if (Environment.TickCount64 - _storeSavedTicks >= 5000)
                SaveStoreLocked();
        }
    }

    public static void SaveNow()
    {
        lock (StoreLock)
        {
            if (_store != null)
                SaveStoreLocked();
        }
    }

    private static void SaveStoreLocked()
    {
        _storeSavedTicks = Environment.TickCount64;
        try
        {
            Directory.CreateDirectory(Paths.Cache);
            string temp = StorePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_store));
            File.Move(temp, StorePath, true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("RobloxBadges", "Badge progress could not be saved: " + ex.Message);
        }
    }

    public static async Task<Progress> GetProgressAsync(
        long universeId,
        bool refreshAwarded,
        CancellationToken token,
        bool foreground = false
    )
    {
        if (foreground)
            Interlocked.Increment(ref _foreground);
        try
        {
            long userId = await GetSignedInUserIdAsync(token).ConfigureAwait(false);
            if (!refreshAwarded && TryGetCached(universeId, userId, out Progress? cached) && cached != null)
                return cached;
            Progress progress = await FetchProgressAsync(universeId, userId, token, foreground).ConfigureAwait(false);
            Remember(userId, universeId, progress);
            return progress;
        }
        finally
        {
            if (foreground)
                Interlocked.Decrement(ref _foreground);
        }
    }

    private static async Task<Progress> FetchProgressAsync(long universeId, long userId, CancellationToken token, bool foreground)
    {
        if (!foreground)
            await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            IReadOnlyList<Badge> badges = await GetBadgesAsync(universeId, token, foreground).ConfigureAwait(false);
            if (userId <= 0)
                return new Progress(badges, new Dictionary<long, DateTime>(), false);
            try
            {
                IReadOnlyDictionary<long, DateTime> awarded = await GetAwardedAsync(userId, universeId, badges, token, false, foreground)
                    .ConfigureAwait(false);
                return new Progress(badges, awarded, true);
            }
            catch (AwardedRefusedException)
            {
                App.Logger.WriteWarning(
                    "RobloxBadges",
                    "Roblox refused the earned badge list for universe " + universeId + ", showing the badges without progress"
                );
                return new Progress(badges, new Dictionary<long, DateTime>(), false);
            }
        }
        finally
        {
            if (!foreground)
                Gate.Release();
        }
    }

    public static async Task<IReadOnlyDictionary<long, string>> GetIconsAsync(IReadOnlyList<long> badgeIds, CancellationToken token)
    {
        ConcurrentDictionary<long, string> result = new();
        List<long> missing = new();
        foreach (long id in badgeIds)
        {
            if (IconCache.TryGetValue(id, out string? url))
                result[id] = url;
            else
                missing.Add(id);
        }
        if (missing.Count == 0)
            return result;
        IEnumerable<Task> tasks = missing
            .Chunk(100)
            .Select(async chunk =>
            {
                string url =
                    "https://thumbnails.roblox.com/v1/badges/icons?badgeIds="
                    + string.Join(',', chunk)
                    + "&size=150x150&format=Png&isCircular=false";
                string payload = await GetWithRetryAsync(url, token, foreground: true, bucket: null).ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(payload);
                if (!document.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    return;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    if (!item.TryGetProperty("targetId", out JsonElement idElement) || !idElement.TryGetInt64(out long id))
                        continue;
                    if (!item.TryGetProperty("imageUrl", out JsonElement imageElement) || imageElement.ValueKind != JsonValueKind.String)
                        continue;
                    string? image = imageElement.GetString();
                    if (string.IsNullOrEmpty(image))
                        continue;
                    IconCache[id] = image;
                    result[id] = image;
                }
            });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return result;
    }

    public static Task<IReadOnlyList<Badge>> GetBadgeListAsync(long universeId, CancellationToken token, bool foreground = false) =>
        GetBadgesAsync(universeId, token, foreground);

    public static async Task<IReadOnlyDictionary<long, DateTime>?> GetAwardedForUserAsync(
        long userId,
        long universeId,
        IReadOnlyList<Badge> badges,
        bool prepaid,
        CancellationToken token,
        bool foreground = false,
        bool refresh = false
    )
    {
        if (badges.Count == 0)
            return new Dictionary<long, DateTime>();
        if (!refresh && AwardedCache.TryGetValue((userId, universeId), out var cached) && DateTime.UtcNow - cached.At <= AwardedLifetime)
            return cached.Awarded;
        try
        {
            return await GetAwardedAsync(userId, universeId, badges, token, prepaid, foreground).ConfigureAwait(false);
        }
        catch (AwardedRefusedException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<Badge>> GetBadgesAsync(long universeId, CancellationToken token, bool foreground)
    {
        if (BadgeLists.TryGetValue(universeId, out var cached) && DateTime.UtcNow - cached.At <= BadgeListLifetime)
            return cached.Badges;
        bool createdByCaller = false;
        SharedBadgeFetch shared = InFlightBadgeLists.GetOrAdd(
            universeId,
            id =>
            {
                createdByCaller = true;
                SharedBadgeFetch created = new();
                created.AddWaiter();
                created.Task = FetchAndCacheBadgesAsync(id, created, foreground);
                return created;
            }
        );
        if (!createdByCaller)
            shared.AddWaiter();
        try
        {
            return await shared.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            shared.ReleaseWaiter();
        }
    }

    private static async Task<IReadOnlyList<Badge>> FetchAndCacheBadgesAsync(long universeId, SharedBadgeFetch shared, bool foreground)
    {
        try
        {
            CancellationToken token = shared.Cancellation.Token;
            List<Badge> badges = new();
            HashSet<long> seen = new();
            string? cursor = null;
            for (int page = 0; page < MaximumPages; page++)
            {
                token.ThrowIfCancellationRequested();
                string url = $"https://badges.roblox.com/v1/universes/{universeId}/badges?limit=100&sortOrder=Asc";
                if (!string.IsNullOrEmpty(cursor))
                    url += "&cursor=" + Uri.EscapeDataString(cursor);
                string payload = await GetWithRetryAsync(
                        url,
                        token,
                        foreground: foreground || Volatile.Read(ref _foreground) > 0,
                        bucket: BadgeListBucket
                    )
                    .ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(payload);
                JsonElement root = document.RootElement;
                if (root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in data.EnumerateArray())
                    {
                        if (
                            !item.TryGetProperty("id", out JsonElement idElement)
                            || !idElement.TryGetInt64(out long id)
                            || id <= 0
                            || !seen.Add(id)
                        )
                            continue;
                        if (item.TryGetProperty("enabled", out JsonElement enabled) && enabled.ValueKind == JsonValueKind.False)
                            continue;
                        string name = ReadString(item, "displayName");
                        if (name.Length == 0)
                            name = ReadString(item, "name");
                        string description = ReadString(item, "displayDescription");
                        if (description.Length == 0)
                            description = ReadString(item, "description");
                        double winRate = 0;
                        bool winRateKnown = false;
                        long awardedCount = 0;
                        if (item.TryGetProperty("statistics", out JsonElement statistics) && statistics.ValueKind == JsonValueKind.Object)
                        {
                            if (statistics.TryGetProperty("winRatePercentage", out JsonElement rate) && rate.ValueKind == JsonValueKind.Number)
                            {
                                winRate = rate.GetDouble();
                                winRateKnown = true;
                            }
                            if (statistics.TryGetProperty("awardedCount", out JsonElement count) && count.ValueKind == JsonValueKind.Number)
                                awardedCount = count.GetInt64();
                        }
                        badges.Add(new Badge(id, name, description, winRate, awardedCount, winRateKnown));
                    }
                }
                cursor =
                    root.TryGetProperty("nextPageCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String
                        ? next.GetString()
                        : null;
                if (string.IsNullOrEmpty(cursor))
                    break;
            }
            BadgeLists[universeId] = (DateTime.UtcNow, badges);
            return badges;
        }
        finally
        {
            InFlightBadgeLists.TryRemove(new KeyValuePair<long, SharedBadgeFetch>(universeId, shared));
            shared.Cancellation.Dispose();
        }
    }

    private static async Task<IReadOnlyDictionary<long, DateTime>> GetAwardedAsync(
        long userId,
        long universeId,
        IReadOnlyList<Badge> badges,
        CancellationToken token,
        bool prepaid,
        bool foreground
    )
    {
        Dictionary<long, DateTime> awarded = new();
        bool firstChunk = true;
        foreach (Badge[] chunk in badges.Chunk(100))
        {
            if (!firstChunk)
                await Task.Delay(foreground ? 150 : 350, token).ConfigureAwait(false);
            firstChunk = false;
            string url =
                $"https://badges.roblox.com/v1/users/{userId}/badges/awarded-dates?badgeIds="
                + string.Join(',', chunk.Select(badge => badge.Id));
            string payload = await GetWithRetryAsync(
                    url,
                    token,
                    signedIn: true,
                    foreground: foreground,
                    bucket: AwardedBucket,
                    prepaid: prepaid
                )
                .ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("badgeId", out JsonElement idElement) || !idElement.TryGetInt64(out long id))
                    continue;
                DateTime when =
                    item.TryGetProperty("awardedDate", out JsonElement date)
                    && date.ValueKind == JsonValueKind.String
                    && date.TryGetDateTime(out DateTime parsed)
                        ? parsed.ToUniversalTime()
                        : DateTime.MinValue;
                awarded[id] = when;
            }
        }
        if (!prepaid)
            AwardedCache[(userId, universeId)] = (DateTime.UtcNow, awarded);
        return awarded;
    }

    private static async Task<string> GetWithRetryAsync(
        string url,
        CancellationToken token,
        bool signedIn = false,
        bool foreground = false,
        RateBucket? bucket = null,
        bool prepaid = false
    )
    {
        int rateLimited = 0;
        for (int attempt = 0; ; attempt++)
        {
            if (bucket?.Budget is { } budget && !prepaid)
                await SpendAsync(budget, foreground ? 0 : OwnAwardedReserve, token).ConfigureAwait(false);
            await WaitForRequestSlotAsync(token, foreground, bucket).ConfigureAwait(false);
            TimeSpan retryDelay;
            bool receivedResponse = false;
            try
            {
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                if (signedIn && RobloxCookie.Get() is { Length: > 0 } cookie)
                    request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
                using HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                receivedResponse = true;
                bucket?.Budget?.Observe(response);

                int status = (int)response.StatusCode;
                if (signedIn && status is 401 or 403)
                    throw new AwardedRefusedException();
                if (status == 429)
                {
                    if (bucket?.Budget != null)
                    {
                        if (prepaid || ++rateLimited >= MaxAwardedAttempts)
                            throw new RateLimitedException();
                        LogSlowDown(bucket.Budget.WaitMs(1));
                        continue;
                    }
                    if (bucket != null)
                    {
                        long cooldownMs = RecordCooldown(bucket, response, foreground);
                        if (!foreground || ++rateLimited >= MaxForegroundRateLimitedAttempts || cooldownMs > MaxForegroundCooldownWaitMs)
                            throw new RateLimitedException();
                        continue;
                    }
                    if (++rateLimited >= MaxForegroundRateLimitedAttempts)
                        throw new RateLimitedException();
                    retryDelay = TimeSpan.FromSeconds(1.5 * rateLimited);
                }
                else if (status < 500 || attempt >= 3)
                {
                    response.EnsureSuccessStatusCode();
                    if (bucket != null)
                        EaseThrottle(bucket);
                    return await Http.ReadStringBoundedAsync(response.Content, 4 * 1024 * 1024, token).ConfigureAwait(false);
                }
                else
                {
                    retryDelay = TimeSpan.FromSeconds(3 * (attempt + 1));
                }
            }
            catch (HttpRequestException) when (!receivedResponse && attempt < 2)
            {
                retryDelay = TimeSpan.FromSeconds(1.5 * (attempt + 1));
            }
            finally
            {
                RequestSlots.Release();
            }
            await Task.Delay(retryDelay, token).ConfigureAwait(false);
        }
    }

    private static async Task SpendAsync(RateBudget budget, int reserve, CancellationToken token)
    {
        while (budget.Take(1, reserve) == 0)
            await Task.Delay(Math.Max(budget.WaitMs(1 + reserve), MinBudgetWaitMs), token).ConfigureAwait(false);
    }

    private static void LogSlowDown(long waitMs)
    {
        const string LOG_IDENT = "RobloxBadges::LogSlowDown";

        App.Logger.WriteWarning(LOG_IDENT, "Roblox asked to slow down, waiting " + (waitMs + 999) / 1000 + " seconds before asking again");
    }

    private static async Task WaitForRequestSlotAsync(CancellationToken token, bool foreground, RateBucket? bucket)
    {
        while (true)
        {
            if (bucket != null && !foreground && Volatile.Read(ref _foreground) > 0)
            {
                await Task.Delay(200, token).ConfigureAwait(false);
                continue;
            }
            await RequestSlots.WaitAsync(token).ConfigureAwait(false);
            if (bucket == null)
                return;
            if (!foreground && Volatile.Read(ref _foreground) > 0)
            {
                RequestSlots.Release();
                await Task.Delay(200, token).ConfigureAwait(false);
                continue;
            }
            long waitTicks = Interlocked.Read(ref bucket.CooldownUntilTicks) - Environment.TickCount64;
            if (waitTicks <= 0)
                return;

            RequestSlots.Release();
            if (!foreground || waitTicks > MaxForegroundCooldownWaitMs)
                throw new RateLimitedException();
            await Task.Delay(TimeSpan.FromMilliseconds(waitTicks + Random.Shared.Next(0, 500)), token).ConfigureAwait(false);
        }
    }

    private static long RecordCooldown(RateBucket bucket, HttpResponseMessage response, bool escalate)
    {
        lock (bucket.Lock)
        {
            long now = Environment.TickCount64;
            long remaining = Interlocked.Read(ref bucket.CooldownUntilTicks) - now;
            if (remaining > 0)
                return remaining;

            int level = escalate
                ? Math.Min(Interlocked.Increment(ref bucket.ThrottleLevel), MaxThrottleLevel)
                : Math.Max(1, Volatile.Read(ref bucket.ThrottleLevel));
            TimeSpan wait = TimeSpan.FromSeconds(4 << (level - 1));
            if (response.Headers.RetryAfter?.Delta is { } asked && asked > wait)
                wait = asked;
            if (wait > MaxCooldown)
                wait = MaxCooldown;
            long waitMs = (long)wait.TotalMilliseconds;
            Interlocked.Exchange(ref bucket.CooldownUntilTicks, now + waitMs);
            Volatile.Write(ref bucket.LastRateLimitTicks, now);
            LogSlowDown(waitMs);
            return waitMs;
        }
    }

    private static void EaseThrottle(RateBucket bucket)
    {
        long last = Volatile.Read(ref bucket.LastRateLimitTicks);
        if (last > 0 && Environment.TickCount64 - last < 45_000)
            return;
        int level;
        while ((level = Volatile.Read(ref bucket.ThrottleLevel)) > 0 && Interlocked.CompareExchange(ref bucket.ThrottleLevel, level - 1, level) != level) { }
    }

    private static HttpClient CreateClient()
    {
        HttpClient client = VpnHttpClient.Create(
            TimeSpan.FromSeconds(20),
            handler =>
            {
                handler.UseCookies = false;
                handler.AllowAutoRedirect = false;
                handler.AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate;
            }
        );
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Voidstrap/1.0");
        return client;
    }

    private static string ReadString(JsonElement item, string property)
    {
        return item.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;
    }
}
