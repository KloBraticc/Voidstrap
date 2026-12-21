using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

public static class AiContentDetector
{
    private const string LOG_IDENT = "AiContentDetector";
    private const int MaxImagesPerGame = 60;
    private const int MaxStoreAssetsPerType = 30;
    private static readonly string[] Markers = ["uploaded by Roblox Assistant"];
    private static readonly string[] StandardThumbnailNames = ["Personalized Thumbnail", "Asset Thumbnail", "_Image"];
    private static readonly DateTime BuildLaunch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan UntouchedWindow = TimeSpan.FromSeconds(1);
    private static readonly int[] StoreAssetTypes = [10, 13, 40];
    private static readonly TimeSpan CleanLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan FlaggedLifetime = TimeSpan.FromDays(7);
    private static readonly SemaphoreSlim GameGate = new(3);
    private static readonly SemaphoreSlim RequestGate = new(6);
    private static readonly ConcurrentDictionary<long, Task<AiContentResult?>> Running = new();
    private static readonly object CacheLock = new();
    private static readonly object SaveLock = new();
    private static AiContentCache? _cache;

    private static string CachePath => Path.Combine(Paths.Cache, "AiContentV2.json");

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
        if (cached != null && DateTime.UtcNow - cached.CheckedUtc < (cached.UsesAi ? FlaggedLifetime : CleanLifetime))
            return Task.FromResult<AiContentResult?>(cached);
        return Running.GetOrAdd(universeId, StartCheck);
    }

    private static async Task<AiContentResult?> StartCheck(long universeId)
    {
        try
        {
            await GameGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await ScanAsync(universeId).ConfigureAwait(false);
            }
            finally
            {
                GameGate.Release();
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, $"Universe {universeId} could not be checked: {ex.Message}");
            return GetCached(universeId);
        }
        finally
        {
            Running.TryRemove(universeId, out _);
        }
    }

    private static async Task<AiContentResult?> ScanAsync(long universeId)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(45));
        CancellationToken token = deadline.Token;
        Task<(long Id, int Type)> creatorTask = GetCreatorAsync(universeId, token);
        Task<List<long>> thumbnailsTask = ReadIdsAsync($"https://games.roblox.com/v2/games/{universeId}/media", "data", "imageId", token);
        Task<List<long>> iconsTask = GetGameIconsAsync(universeId, token);
        (long creatorId, int creatorType) = await creatorTask.ConfigureAwait(false);
        int checkedCount = 0;
        AiContentKind kind = AiContentKind.None;
        if (creatorId > 0)
        {
            bool marked;
            (marked, checkedCount) = await ScanStoreAssetsAsync(creatorId, creatorType, token).ConfigureAwait(false);
            if (marked)
                kind = AiContentKind.Assistant;
        }
        HashSet<long> thumbnails = (await thumbnailsTask.ConfigureAwait(false)).Where(id => id > 0).ToHashSet();
        List<long> images = thumbnails.Concat(await iconsTask.ConfigureAwait(false)).Distinct().Take(MaxImagesPerGame).ToList();
        if (kind == AiContentKind.None && images.Count > 0)
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            int found = (int)AiContentKind.None;
            await Task.WhenAll(
                    images.Select(async id =>
                    {
                        AiContentKind? assetKind = await ClassifyImageAsync(id, thumbnails.Contains(id), stop.Token).ConfigureAwait(false);
                        if (assetKind == null)
                            return;
                        Interlocked.Increment(ref checkedCount);
                        if (assetKind == AiContentKind.None)
                            return;
                        int value = (int)assetKind.Value;
                        int current;
                        do
                        {
                            current = Volatile.Read(ref found);
                            if (current >= value)
                                break;
                        } while (Interlocked.CompareExchange(ref found, value, current) != current);
                        if (assetKind == AiContentKind.Assistant)
                            stop.Cancel();
                    })
                )
                .ConfigureAwait(false);
            kind = (AiContentKind)found;
        }
        if (checkedCount == 0 && kind == AiContentKind.None)
            return GetCached(universeId);
        AiContentResult result = new(kind, checkedCount, DateTime.UtcNow);
        lock (CacheLock)
            LoadCache().Games[universeId] = result;
        SaveCache();
        if (kind != AiContentKind.None)
            App.Logger.WriteLine(LOG_IDENT, $"Universe {universeId} was flagged as {kind}");
        return result;
    }

    private static async Task<(long Id, int Type)> GetCreatorAsync(long universeId, CancellationToken token)
    {
        using JsonDocument? document = await GetJsonAsync($"https://games.roblox.com/v1/games?universeIds={universeId}", token).ConfigureAwait(false);
        if (
            document?.RootElement.TryGetProperty("data", out JsonElement data) == true
            && data.ValueKind == JsonValueKind.Array
            && data.GetArrayLength() > 0
            && data[0].TryGetProperty("creator", out JsonElement creator)
        )
        {
            long id = ReadLong(creator, "id");
            int type = creator.TryGetProperty("type", out JsonElement kind) && kind.GetString() == "Group" ? 2 : 1;
            return (id, type);
        }
        return (0, 0);
    }

    private static async Task<List<long>> GetGameIconsAsync(long universeId, CancellationToken token)
    {
        Task<List<long>>[] sources =
        [
            ReadIdsAsync($"https://apis.roblox.com/game-passes/v1/universes/{universeId}/game-passes?passView=Full&pageSize=100", "gamePasses", "displayIconImageAssetId", token),
            ReadIdsAsync($"https://apis.roblox.com/developer-products/v2/universes/{universeId}/developerproducts?limit=50", "developerProducts", "IconImageAssetId", token),
            ReadIdsAsync($"https://badges.roblox.com/v1/universes/{universeId}/badges?limit=100", "data", "iconImageId", token),
        ];
        List<long>[] lists = await Task.WhenAll(sources).ConfigureAwait(false);
        return lists.SelectMany(list => list).Where(id => id > 0).Distinct().ToList();
    }

    private static async Task<List<long>> ReadIdsAsync(string url, string arrayName, string idName, CancellationToken token)
    {
        using JsonDocument? document = await GetJsonAsync(url, token).ConfigureAwait(false);
        if (document?.RootElement.TryGetProperty(arrayName, out JsonElement items) != true || items.ValueKind != JsonValueKind.Array)
            return [];
        return items.EnumerateArray().Select(item => ReadLong(item, idName)).Where(id => id > 0).ToList();
    }

    private static async Task<(bool Flagged, int Checked)> ScanStoreAssetsAsync(long creatorId, int creatorType, CancellationToken token)
    {
        List<long>[] lists = await Task.WhenAll(
                StoreAssetTypes.Select(type =>
                    ReadIdsAsync(
                        $"https://apis.roblox.com/toolbox-service/v1/marketplace/{type}?creatorTargetId={creatorId}&creatorType={creatorType}&num={MaxStoreAssetsPerType}",
                        "data",
                        "id",
                        token
                    )
                )
            )
            .ConfigureAwait(false);
        List<long> ids = lists.SelectMany(list => list).Distinct().ToList();
        if (ids.Count == 0)
            return (false, 0);
        bool flagged = false;
        int checkedCount = 0;
        foreach (long[] chunk in ids.Chunk(30))
        {
            using JsonDocument? document = await GetJsonAsync(
                    "https://apis.roblox.com/toolbox-service/v1/items/details?assetIds=" + string.Join(",", chunk),
                    token
                )
                .ConfigureAwait(false);
            if (document?.RootElement.TryGetProperty("data", out JsonElement data) != true || data.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("asset", out JsonElement asset))
                    continue;
                long id = ReadLong(asset, "id");
                bool ai = HasMarker(ReadText(asset, "description"));
                RememberAsset(id, ai ? AiContentKind.Assistant : AiContentKind.None);
                checkedCount++;
                flagged |= ai;
            }
            if (flagged)
                break;
        }
        return (flagged, checkedCount);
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
            using JsonDocument? document = await GetJsonAsync($"https://economy.roblox.com/v2/assets/{assetId}/details", token).ConfigureAwait(false);
            if (document == null || document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            JsonElement asset = document.RootElement;
            AiContentKind kind = HasMarker(ReadText(asset, "Description"))
                ? AiContentKind.Assistant
                : thumbnail && LooksLikeBuildThumbnail(asset)
                    ? AiContentKind.Build
                    : AiContentKind.None;
            RememberAsset(assetId, kind);
            return kind;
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

    private static async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken token)
    {
        await RequestGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(url, null, token).ConfigureAwait(false);
                if (response.Succeeded && !string.IsNullOrEmpty(response.Body))
                {
                    try
                    {
                        return JsonDocument.Parse(response.Body);
                    }
                    catch (JsonException)
                    {
                        return null;
                    }
                }
                if (response.StatusCode != 429)
                    return null;
                await Task.Delay(response.RetryAfter is TimeSpan wait && wait > TimeSpan.Zero && wait < TimeSpan.FromSeconds(10) ? wait : TimeSpan.FromSeconds(2), token)
                    .ConfigureAwait(false);
            }
            return null;
        }
        finally
        {
            RequestGate.Release();
        }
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
            App.Logger.WriteLine(LOG_IDENT, "The cache could not be read: " + ex.Message);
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
                App.Logger.WriteLine(LOG_IDENT, "The cache could not be saved: " + ex.Message);
            }
        }
    }
}
