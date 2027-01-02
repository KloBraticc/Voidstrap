using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

public static class AiContentDetector
{
    private const string LOG_IDENT = "AiContentDetector";
    private const int MaxImagesPerGame = 60;
    private const int MaxStoreAssetsPerType = 30;
    private const int MaxAttempts = 3;
    private static readonly string[] Markers = ["uploaded by Roblox Assistant"];
    private static readonly string[] StandardThumbnailNames = ["Personalized Thumbnail", "Asset Thumbnail", "_Image"];
    private static readonly DateTime BuildLaunch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan UntouchedWindow = TimeSpan.FromSeconds(1);
    private static readonly int[] StoreAssetTypes = [10, 13, 40];
    private static readonly TimeSpan ScanDeadline = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IncompleteLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CleanLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan FlaggedLifetime = TimeSpan.FromDays(7);
    private static readonly SemaphoreSlim GameGate = new(3);
    private static readonly SemaphoreSlim RequestGate = new(6);
    private static readonly ConcurrentDictionary<long, Task<AiContentResult?>> Running = new();
    private static readonly object CacheLock = new();
    private static readonly object SaveLock = new();
    private static AiContentCache? _cache;

    private static string CachePath => Path.Combine(Paths.Cache, "AiContentV2.json");

    public static bool IsCacheReady => Volatile.Read(ref _cache) != null;

    public static void PrepareCache()
    {
        lock (CacheLock)
            LoadCache();
    }

    public static AiContentResult? GetCached(long universeId)
    {
        if (universeId <= 0)
            return null;
        lock (CacheLock)
            return LoadCache().Games.TryGetValue(universeId, out AiContentResult? result) ? result : null;
    }

    public static Task<AiContentResult?> CheckAsync(long universeId)
    {
        if (universeId <= 0)
            return Task.FromResult<AiContentResult?>(null);
        AiContentResult? cached = GetCached(universeId);
        if (cached != null && DateTime.UtcNow - cached.CheckedUtc < Lifetime(cached))
            return Task.FromResult<AiContentResult?>(cached);
        return Running.GetOrAdd(universeId, StartCheck);
    }

    private static TimeSpan Lifetime(AiContentResult result) =>
        !result.Complete ? IncompleteLifetime
        : result.UsesAi ? FlaggedLifetime
        : CleanLifetime;

    private static async Task<AiContentResult?> StartCheck(long universeId)
    {
        try
        {
            Task<(long Id, int Type, bool Complete)> creator = GetCreatorAsync(universeId);
            (AiContentKind Kind, int Checked, bool Complete) images;
            await GameGate.WaitAsync().ConfigureAwait(false);
            try
            {
                images = await ScanImagesAsync(universeId).ConfigureAwait(false);
            }
            finally
            {
                GameGate.Release();
            }
            if (images.Kind == AiContentKind.None)
                return await AddStoreAssetsAsync(universeId, images.Kind, images.Checked, images.Complete, creator).ConfigureAwait(false);
            bool confirmed = images.Kind == AiContentKind.Assistant;
            AiContentResult? result = Remember(universeId, images.Kind, images.Checked, confirmed);
            if (!confirmed)
                _ = AddStoreAssetsAsync(universeId, images.Kind, images.Checked, images.Complete, creator);
            return result;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"Universe {universeId} could not be checked: {ex.Message}");
            return GetCached(universeId);
        }
        finally
        {
            Running.TryRemove(universeId, out _);
        }
    }

    private static async Task<AiContentResult?> AddStoreAssetsAsync(
        long universeId,
        AiContentKind kind,
        int checkedCount,
        bool complete,
        Task<(long Id, int Type, bool Complete)> creatorTask
    )
    {
        (long creatorId, int creatorType, bool creatorKnown) = await creatorTask.ConfigureAwait(false);
        complete &= creatorKnown;
        if (creatorId > 0)
        {
            (bool marked, int storeChecked, bool storeComplete) = await ScanStoreAssetsAsync(creatorId, creatorType).ConfigureAwait(false);
            checkedCount += storeChecked;
            if (marked)
                kind = AiContentKind.Assistant;
            complete = marked || (complete && storeComplete);
        }
        return Remember(universeId, kind, checkedCount, complete);
    }

    private static AiContentResult? Remember(long universeId, AiContentKind kind, int checkedCount, bool complete)
    {
        AiContentResult result = new(kind, checkedCount, DateTime.UtcNow, complete);
        AiContentResult? previous;
        lock (CacheLock)
        {
            Dictionary<long, AiContentResult> games = LoadCache().Games;
            games.TryGetValue(universeId, out previous);
            if (!complete && previous != null && previous.Kind > kind)
                return previous;
            games[universeId] = result;
        }
        SaveCache();
        if (kind != AiContentKind.None && previous?.Kind != kind)
            App.Logger.WriteLine(LOG_IDENT, $"Universe {universeId} was flagged as {kind}");
        if (!complete && kind == AiContentKind.None)
            App.Logger.WriteWarning(LOG_IDENT, $"Roblox did not answer every lookup for universe {universeId}, it will be checked again");
        return result;
    }

    private static async Task<(AiContentKind Kind, int Checked, bool Complete)> ScanImagesAsync(long universeId)
    {
        using CancellationTokenSource deadline = new(ScanDeadline);
        try
        {
            Task<(List<long> Ids, bool Complete)> thumbnailsTask = ReadIdsAsync(
                $"https://games.roblox.com/v2/games/{universeId}/media",
                "data",
                "imageId",
                deadline.Token
            );
            Task<(List<long> Ids, bool Complete)> iconsTask = GetGameIconsAsync(universeId, deadline.Token);
            await Task.WhenAll(thumbnailsTask, iconsTask).ConfigureAwait(false);
            (List<long> thumbnailIds, bool thumbnailsComplete) = await thumbnailsTask.ConfigureAwait(false);
            (List<long> icons, bool iconsComplete) = await iconsTask.ConfigureAwait(false);
            HashSet<long> thumbnails = thumbnailIds.ToHashSet();
            List<long> images = thumbnails.Concat(icons).Distinct().Take(MaxImagesPerGame).ToList();
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            AiContentKind?[] kinds = await Task.WhenAll(
                    images.Select(async id =>
                    {
                        AiContentKind? kind = await ClassifyImageAsync(id, thumbnails.Contains(id), stop.Token).ConfigureAwait(false);
                        if (kind == AiContentKind.Assistant)
                            stop.Cancel();
                        return kind;
                    })
                )
                .ConfigureAwait(false);
            return (
                kinds.Max() ?? AiContentKind.None,
                kinds.Count(static kind => kind != null),
                thumbnailsComplete && iconsComplete && !kinds.Contains(null)
            );
        }
        catch (OperationCanceledException)
        {
            return (AiContentKind.None, 0, false);
        }
    }

    private static async Task<(long Id, int Type, bool Complete)> GetCreatorAsync(long universeId)
    {
        using CancellationTokenSource deadline = new(ScanDeadline);
        try
        {
            GameDetailResponse? game = await RobloxGamesApi.GetAsync(universeId, deadline.Token).ConfigureAwait(false);
            return game?.Creator is { Id: > 0 } creator ? (creator.Id, creator.Type == "Group" ? 2 : 1, true) : (0, 0, true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"The creator of universe {universeId} could not be loaded: {ex.Message}");
            return (0, 0, false);
        }
    }

    private static async Task<(List<long> Ids, bool Complete)> GetGameIconsAsync(long universeId, CancellationToken token) =>
        Merge(
            await Task.WhenAll(
                    ReadIdsAsync($"https://apis.roblox.com/game-passes/v1/universes/{universeId}/game-passes?passView=Full&pageSize=100", "gamePasses", "displayIconImageAssetId", token),
                    ReadIdsAsync($"https://apis.roblox.com/developer-products/v2/universes/{universeId}/developerproducts?limit=50", "developerProducts", "IconImageAssetId", token),
                    ReadIdsAsync($"https://badges.roblox.com/v1/universes/{universeId}/badges?limit=100", "data", "iconImageId", token)
                )
                .ConfigureAwait(false)
        );

    private static (List<long> Ids, bool Complete) Merge((List<long> Ids, bool Complete)[] lists) =>
        (lists.SelectMany(static list => list.Ids).Distinct().ToList(), lists.All(static list => list.Complete));

    private static async Task<(List<long> Ids, bool Complete)> ReadIdsAsync(string url, string arrayName, string idName, CancellationToken token)
    {
        (JsonDocument? document, bool answered) = await GetJsonAsync(url, token).ConfigureAwait(false);
        using (document)
        {
            if (document?.RootElement.TryGetProperty(arrayName, out JsonElement items) != true || items.ValueKind != JsonValueKind.Array)
                return ([], answered);
            return (items.EnumerateArray().Select(item => ReadLong(item, idName)).Where(static id => id > 0).ToList(), true);
        }
    }

    private static async Task<(bool Marked, int Checked, bool Complete)> ScanStoreAssetsAsync(long creatorId, int creatorType)
    {
        using CancellationTokenSource deadline = new(ScanDeadline);
        int checkedCount = 0;
        try
        {
            (List<long> ids, bool complete) = Merge(
                await Task.WhenAll(
                        StoreAssetTypes.Select(type =>
                            ReadIdsAsync(
                                $"https://apis.roblox.com/toolbox-service/v1/marketplace/{type}?creatorTargetId={creatorId}&creatorType={creatorType}&num={MaxStoreAssetsPerType}",
                                "data",
                                "id",
                                deadline.Token
                            )
                        )
                    )
                    .ConfigureAwait(false)
            );
            foreach (long[] chunk in ids.Chunk(30))
            {
                (JsonDocument? document, bool answered) = await GetJsonAsync(
                        "https://apis.roblox.com/toolbox-service/v1/items/details?assetIds=" + string.Join(",", chunk),
                        deadline.Token
                    )
                    .ConfigureAwait(false);
                complete &= answered;
                using (document)
                {
                    if (document?.RootElement.TryGetProperty("data", out JsonElement data) != true || data.ValueKind != JsonValueKind.Array)
                        continue;
                    bool marked = false;
                    foreach (JsonElement item in data.EnumerateArray())
                    {
                        if (!item.TryGetProperty("asset", out JsonElement asset))
                            continue;
                        bool ai = HasMarker(ReadText(asset, "description"));
                        RememberAsset(ReadLong(asset, "id"), ai ? AiContentKind.Assistant : AiContentKind.None);
                        checkedCount++;
                        marked |= ai;
                    }
                    if (marked)
                        return (true, checkedCount, true);
                }
            }
            return (false, checkedCount, complete);
        }
        catch (OperationCanceledException)
        {
            return (false, checkedCount, false);
        }
    }

    private static async Task<AiContentKind?> ClassifyImageAsync(long assetId, bool thumbnail, CancellationToken token)
    {
        lock (CacheLock)
        {
            if (LoadCache().Assets.TryGetValue(assetId, out AiContentKind known) && (thumbnail || known != AiContentKind.Build))
                return known;
        }
        try
        {
            (JsonDocument? document, bool answered) = await GetJsonAsync($"https://economy.roblox.com/v2/assets/{assetId}/details", token).ConfigureAwait(false);
            using (document)
            {
                if (document == null || document.RootElement.ValueKind != JsonValueKind.Object)
                    return answered ? AiContentKind.None : null;
                JsonElement asset = document.RootElement;
                AiContentKind kind = HasMarker(ReadText(asset, "Description"))
                    ? AiContentKind.Assistant
                    : thumbnail && LooksLikeBuildThumbnail(asset)
                        ? AiContentKind.Build
                        : AiContentKind.None;
                RememberAsset(assetId, kind);
                return kind;
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static bool LooksLikeBuildThumbnail(JsonElement asset)
    {
        string name = ReadText(asset, "Name");
        if (name.Length == 0 || StandardThumbnailNames.Any(standard => name.Contains(standard, StringComparison.Ordinal)) || HasCutImageSuffix(name))
            return false;
        if (!TryReadDate(asset, "Created", out DateTime created) || !TryReadDate(asset, "Updated", out DateTime updated))
            return false;
        return created >= BuildLaunch && updated - created <= UntouchedWindow;
    }

    private static bool HasCutImageSuffix(string name)
    {
        int underscore = name.LastIndexOf('_');
        return underscore >= 0 && "_Image".StartsWith(name[underscore..], StringComparison.Ordinal);
    }

    private static string ReadText(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool TryReadDate(JsonElement element, string name, out DateTime value) =>
        DateTime.TryParse(ReadText(element, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);

    private static bool HasMarker(string? description) =>
        !string.IsNullOrEmpty(description) && Markers.Any(marker => description.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static void RememberAsset(long assetId, AiContentKind kind)
    {
        if (assetId <= 0)
            return;
        lock (CacheLock)
            LoadCache().Assets[assetId] = kind;
    }

    private static async Task<(JsonDocument? Document, bool Answered)> GetJsonAsync(string url, CancellationToken token)
    {
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(RetryDelay, token).ConfigureAwait(false);
            try
            {
                await Http.WaitForRateLimitAsync(url, token).ConfigureAwait(false);
            }
            catch (Http.RateLimitedException)
            {
                return (null, false);
            }
            RobloxApiResponse response;
            await RequestGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                response = await RobloxCookie.SendGetWithCookieAsync(url, null, token).ConfigureAwait(false);
            }
            finally
            {
                RequestGate.Release();
            }
            if (response.RateLimited)
            {
                Http.NoteRateLimit(url, response.RetryAfter);
                continue;
            }
            if (response.StatusCode is >= 400 and < 500)
                return (null, true);
            if (!response.Succeeded || string.IsNullOrEmpty(response.Body))
                continue;
            try
            {
                return (JsonDocument.Parse(response.Body), true);
            }
            catch (JsonException)
            {
                return (null, false);
            }
        }
        return (null, false);
    }

    private static long ReadLong(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long number)
            ? number
            : 0;

    private static AiContentCache LoadCache()
    {
        if (_cache != null)
            return _cache;
        try
        {
            string legacy = Path.Combine(Paths.Cache, "AiContent.json");
            if (File.Exists(legacy))
                File.Delete(legacy);
            if (File.Exists(CachePath))
                _cache = JsonSerializer.Deserialize<AiContentCache>(File.ReadAllText(CachePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The cache could not be read: " + ex.Message);
        }
        _cache ??= new AiContentCache();
        return _cache;
    }

    private static void SaveCache()
    {
        string json;
        lock (CacheLock)
            json = JsonSerializer.Serialize(LoadCache());
        lock (SaveLock)
        {
            try
            {
                Directory.CreateDirectory(Paths.Cache);
                string temp = CachePath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, CachePath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The cache could not be saved: " + ex.Message);
            }
        }
    }
}
