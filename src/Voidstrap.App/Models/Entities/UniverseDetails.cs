using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Exceptions;
using Voidstrap.Integrations;
using Voidstrap.Models.APIs.Roblox;
using Voidstrap.Utility;

namespace Voidstrap.Models.Entities;

public class UniverseDetails
{
    private static readonly ConcurrentDictionary<long, UniverseDetails> _cache = new ConcurrentDictionary<long, UniverseDetails>();

    private static readonly ConcurrentDictionary<long, byte> _notFound = new ConcurrentDictionary<long, byte>();

    private static readonly ConcurrentDictionary<long, long> _placeToUniverse = new ConcurrentDictionary<long, long>();

    private static readonly ConcurrentDictionary<long, long> _rootPlaces = new ConcurrentDictionary<long, long>();

    private static readonly ConcurrentDictionary<long, Task<long>> _rootPlaceLookups = new ConcurrentDictionary<long, Task<long>>();

    private static readonly ConcurrentQueue<long> _cacheOrder = new ConcurrentQueue<long>();

    private const int MaxCacheEntries = 256;

    private const int MaxNotFoundEntries = 512;

    private const int MaxPlaceMappings = 1024;

    public GameDetailResponse Data { get; set; } = null!;

    public ThumbnailResponse Thumbnail { get; set; } = null!;

    public static UniverseDetails? LoadFromCache(long id)
    {
        if (!_cache.TryGetValue(id, out UniverseDetails? value))
        {
            return null;
        }
        return value;
    }

    public static bool TryGetRootPlaceId(long universeId, out long rootPlaceId)
    {
        rootPlaceId = LoadFromCache(universeId)?.Data?.RootPlaceId ?? 0;
        return rootPlaceId > 0 || _rootPlaces.TryGetValue(universeId, out rootPlaceId);
    }

    public static void RememberRootPlace(long universeId, long rootPlaceId)
    {
        if (universeId <= 0 || rootPlaceId <= 0)
            return;
        if (_rootPlaces.Count > MaxPlaceMappings)
            _rootPlaces.Clear();
        _rootPlaces[universeId] = rootPlaceId;
    }

    public static async Task<long> GetRootPlaceIdAsync(long universeId, CancellationToken token = default(CancellationToken))
    {
        if (TryGetRootPlaceId(universeId, out long known))
            return known;
        TaskCompletionSource<long> lookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<long> shared = _rootPlaceLookups.GetOrAdd(universeId, lookup.Task);
        if (ReferenceEquals(shared, lookup.Task))
            _ = RunRootPlaceLookupAsync(universeId, lookup);
        return await shared.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task RunRootPlaceLookupAsync(long universeId, TaskCompletionSource<long> lookup)
    {
        try
        {
            long rootPlaceId = await FetchRootPlaceIdAsync(universeId).ConfigureAwait(false);
            _rootPlaceLookups.TryRemove(universeId, out _);
            lookup.TrySetResult(rootPlaceId);
        }
        catch (Exception ex)
        {
            _rootPlaceLookups.TryRemove(universeId, out _);
            lookup.TrySetException(ex);
            _ = lookup.Task.Exception;
        }
    }

    private static async Task<long> FetchRootPlaceIdAsync(long universeId)
    {
        ApiArrayResponse<GameDetailResponse> games = await Http.GetJson<ApiArrayResponse<GameDetailResponse>>(
            "https://games.roblox.com/v1/games?universeIds=" + universeId.ToString(CultureInfo.InvariantCulture)
        ).ConfigureAwait(false);
        long rootPlaceId = games?.Data?.FirstOrDefault()?.RootPlaceId ?? 0;
        RememberRootPlace(universeId, rootPlaceId);
        return rootPlaceId;
    }

    public static Task FetchSingle(long id, CancellationToken token = default(CancellationToken))
    {
        return FetchBulk(id.ToString(), token);
    }

    public static async Task FetchBulk(string ids, CancellationToken token = default(CancellationToken))
    {
        if (string.IsNullOrWhiteSpace(ids))
        {
            return;
        }
        List<long> requestedIds = (
            from s in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            select (!long.TryParse(s, out var result)) ? 0 : result into v
            where v > 0 && !_cache.ContainsKey(v) && !_notFound.ContainsKey(v)
            select v
        )
            .Distinct()
            .ToList();
        if (requestedIds.Count == 0)
        {
            return;
        }
        for (int offset = 0; offset < requestedIds.Count; offset += MaxIdsPerRequest)
        {
            List<long> batch = requestedIds.GetRange(offset, Math.Min(MaxIdsPerRequest, requestedIds.Count - offset));
            await FetchBatch(batch, token).ConfigureAwait(false);
        }
    }

    private const int MaxIdsPerRequest = 50;

    private static async Task FetchBatch(List<long> requestedIds, CancellationToken token)
    {
        string queryIds = string.Join(',', requestedIds);
        ApiArrayResponse<GameDetailResponse> gameDetailResponse;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                gameDetailResponse = await Http.GetJson<ApiArrayResponse<GameDetailResponse>>(
                    "https://games.roblox.com/v1/games?universeIds=" + queryIds,
                    token
                );
                break;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Http.RateLimitedException) when (attempt < 3) { }
            catch (Exception ex) when (attempt < 3)
            {
                App.Logger.WriteLine("UniverseDetails::FetchBulk(Games)", "Attempt " + attempt + " failed, retrying: " + ex.Message);
                await Task.Delay(1000 * attempt, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("UniverseDetails::FetchBulk(Games)", ex);
                throw new InvalidHTTPResponseException(
                    "Roblox API for Game Details did not respond. This is normally a transient issue; try again in a moment."
                );
            }
        }
        if (gameDetailResponse?.Data == null || !gameDetailResponse.Data.Any())
        {
            MarkNotFound(requestedIds);
            return;
        }
        Dictionary<long, ThumbnailResponse> thumbnailsById = await FetchThumbnailsAsync(requestedIds, token).ConfigureAwait(false);
        Dictionary<long, GameDetailResponse> detailsById = new();
        foreach (GameDetailResponse detail in gameDetailResponse.Data)
        {
            if (detail != null)
                detailsById.TryAdd(detail.Id, detail);
        }
        HashSet<long> storedIds = new HashSet<long>();
        foreach (long id in requestedIds)
        {
            detailsById.TryGetValue(id, out GameDetailResponse? gameDetailResponse2);
            if (gameDetailResponse2 != null)
            {
                ThumbnailResponse thumbnail =
                    (thumbnailsById.TryGetValue(id, out ThumbnailResponse? existingThumbnail) ? existingThumbnail : null)
                    ?? new ThumbnailResponse
                    {
                        TargetId = id,
                        State = "Unavailable",
                        ImageUrl = null,
                    };
                Store(id, new UniverseDetails { Data = gameDetailResponse2, Thumbnail = thumbnail });
                storedIds.Add(id);
            }
        }
        List<long> notFoundIds = requestedIds.Where((long id) => !storedIds.Contains(id)).ToList();
        if (notFoundIds.Count > 0)
        {
            MarkNotFound(notFoundIds);
        }
    }

    private static bool IsStillGenerating(ThumbnailResponse thumbnail)
    {
        if (HasImage(thumbnail))
            return false;
        return string.Equals(thumbnail.State, "Pending", StringComparison.OrdinalIgnoreCase)
            || string.Equals(thumbnail.State, "TemporarilyUnavailable", StringComparison.OrdinalIgnoreCase)
            || string.Equals(thumbnail.State, "Error", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasImage(ThumbnailResponse? thumbnail)
    {
        return !string.IsNullOrEmpty(thumbnail?.ImageUrl)
            && string.Equals(thumbnail.State, "Completed", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<Dictionary<long, ThumbnailResponse>> FetchThumbnailsAsync(List<long> ids, CancellationToken token)
    {
        Dictionary<long, ThumbnailResponse> result = new();
        List<long> pending = ids;
        for (int attempt = 1; attempt <= 3 && pending.Count > 0; attempt++)
        {
            if (attempt > 1)
            {
                await Task.Delay(1500 * (attempt - 1), token).ConfigureAwait(false);
            }
            try
            {
                ApiArrayResponse<ThumbnailResponse>? response = await Http.GetJson<ApiArrayResponse<ThumbnailResponse>>(
                        "https://thumbnails.roblox.com/v1/games/icons?universeIds="
                            + string.Join(',', pending)
                            + "&returnPolicy=PlaceHolder&size=128x128&format=Png&isCircular=false",
                        token
                    )
                    .ConfigureAwait(false);
                foreach (ThumbnailResponse entry in response?.Data ?? Enumerable.Empty<ThumbnailResponse>())
                {
                    if (entry == null)
                        continue;
                    if (!result.TryGetValue(entry.TargetId, out ThumbnailResponse? existing) || !HasImage(existing))
                        result[entry.TargetId] = entry;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("UniverseDetails::FetchThumbnails", "Attempt " + attempt + " failed: " + ex.Message);
            }
            pending = pending
                .Where(id => !result.TryGetValue(id, out ThumbnailResponse? thumbnail) || IsStillGenerating(thumbnail))
                .ToList();
        }
        return result;
    }

    public static async Task<Dictionary<long, string>> FetchIconUrlsAsync(IEnumerable<long> universeIds, CancellationToken token = default)
    {
        Dictionary<long, string> icons = new();
        List<long> ids = universeIds.Where(static id => id > 0).Distinct().ToList();
        for (int offset = 0; offset < ids.Count; offset += MaxIdsPerRequest)
        {
            List<long> batch = ids.GetRange(offset, Math.Min(MaxIdsPerRequest, ids.Count - offset));
            foreach ((long id, ThumbnailResponse thumbnail) in await FetchThumbnailsAsync(batch, token).ConfigureAwait(false))
            {
                if (HasImage(thumbnail))
                    icons[id] = thumbnail.ImageUrl!;
            }
        }
        return icons;
    }

    private sealed record ExperienceArtwork(
        [property: JsonPropertyName("universeId")] long UniverseId,
        [property: JsonPropertyName("thumbnails")] List<ThumbnailResponse?>? Thumbnails
    );

    public static async Task<Dictionary<long, string>> FetchArtworkUrlsAsync(IEnumerable<long> universeIds, CancellationToken token)
    {
        Dictionary<long, string> artwork = new();
        foreach (long[] batch in universeIds.Where(id => id > 0).Distinct().Chunk(MaxIdsPerRequest))
        {
            HashSet<long> pending = new(batch);
            for (int attempt = 1; attempt <= 3 && pending.Count > 0; attempt++)
            {
                if (attempt > 1)
                    await Task.Delay(500 * (attempt - 1), token).ConfigureAwait(false);
                ApiArrayResponse<ExperienceArtwork> response = await Http.GetJson<ApiArrayResponse<ExperienceArtwork>>(
                    "https://thumbnails.roblox.com/v1/games/multiget/thumbnails?universeIds=" + string.Join(',', pending)
                        + "&countPerUniverse=3&defaults=false&size=768x432&format=Png&isCircular=false",
                    token
                ).ConfigureAwait(false);
                HashSet<long> generating = new();
                foreach (ExperienceArtwork item in response.Data ?? Enumerable.Empty<ExperienceArtwork>())
                {
                    if (item?.Thumbnails == null || !pending.Contains(item.UniverseId) || artwork.ContainsKey(item.UniverseId))
                        continue;
                    foreach (ThumbnailResponse? thumbnail in item.Thumbnails)
                    {
                        if (
                            thumbnail?.ImageUrl is string url
                            && HasImage(thumbnail)
                            && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                            && uri.Scheme == Uri.UriSchemeHttps
                        )
                        {
                            artwork[item.UniverseId] = uri.AbsoluteUri;
                            generating.Remove(item.UniverseId);
                            break;
                        }
                        if (thumbnail != null && IsStillGenerating(thumbnail))
                            generating.Add(item.UniverseId);
                    }
                }
                pending = generating;
            }
        }
        return artwork;
    }

    public static async Task RefreshMissingThumbnailsAsync(
        IEnumerable<long> universeIds,
        CancellationToken token = default(CancellationToken)
    )
    {
        List<long> missing = universeIds
            .Where(id => id > 0 && _cache.TryGetValue(id, out UniverseDetails? details) && !HasImage(details.Thumbnail))
            .Distinct()
            .ToList();
        for (int offset = 0; offset < missing.Count; offset += MaxIdsPerRequest)
        {
            List<long> batch = missing.GetRange(offset, Math.Min(MaxIdsPerRequest, missing.Count - offset));
            Dictionary<long, ThumbnailResponse> found = await FetchThumbnailsAsync(batch, token).ConfigureAwait(false);
            foreach ((long id, ThumbnailResponse thumbnail) in found)
            {
                if (!string.IsNullOrEmpty(thumbnail.ImageUrl) && _cache.TryGetValue(id, out UniverseDetails? details))
                    details.Thumbnail = thumbnail;
            }
        }
    }

    private static void MarkNotFound(List<long> ids)
    {
        foreach (long id in ids)
        {
            _notFound[id] = 0;
        }
        if (_notFound.Count > MaxNotFoundEntries)
        {
            _notFound.Clear();
        }
    }

    public static async Task ResolvePlacesToUniversesAsync(IEnumerable<long> placeIds, CancellationToken token = default(CancellationToken))
    {
        if (_placeToUniverse.Count > MaxPlaceMappings)
        {
            _placeToUniverse.Clear();
        }
        List<long> requested = (placeIds ?? Enumerable.Empty<long>())
            .Where((long p) => p > 0 && !_placeToUniverse.ContainsKey(p))
            .Distinct()
            .ToList();
        if (requested.Count == 0)
        {
            return;
        }
        for (int offset = 0; offset < requested.Count; offset += MaxIdsPerRequest)
        {
            List<long> batch = requested.GetRange(offset, Math.Min(MaxIdsPerRequest, requested.Count - offset));
            await ResolvePlaceBatch(batch, token).ConfigureAwait(false);
        }
    }

    public static bool TryGetUniverseForPlace(long placeId, out long universeId)
    {
        return _placeToUniverse.TryGetValue(placeId, out universeId);
    }

    public static async Task FetchForEntriesAsync(IEnumerable<ActivityData> entries, CancellationToken token = default(CancellationToken))
    {
        List<ActivityData> list = (entries ?? Enumerable.Empty<ActivityData>()).Where((ActivityData x) => x != null).ToList();
        if (list.Count == 0)
        {
            return;
        }
        List<long> missing = list.Where((ActivityData x) => x.UniverseDetails == null && x.UniverseId != 0)
            .Select((ActivityData x) => x.UniverseId)
            .Distinct()
            .ToList();
        if (missing.Count > 0)
        {
            await FetchBulk(string.Join(',', missing), token).ConfigureAwait(false);
        }
        List<ActivityData> unresolved = list.Where((ActivityData x) => x.UniverseDetails == null && x.UniverseId == 0 && x.PlaceId != 0)
            .ToList();
        if (unresolved.Count > 0)
        {
            await ResolvePlacesToUniversesAsync(unresolved.Select((ActivityData x) => x.PlaceId), token).ConfigureAwait(false);
            List<long> resolvedIds = new List<long>();
            foreach (ActivityData entry in unresolved)
            {
                if (TryGetUniverseForPlace(entry.PlaceId, out long universeId))
                {
                    entry.UniverseId = universeId;
                    resolvedIds.Add(universeId);
                }
            }
            if (resolvedIds.Count > 0)
            {
                await FetchBulk(string.Join(',', resolvedIds.Distinct()), token).ConfigureAwait(false);
            }
        }
        foreach (ActivityData entry in list)
        {
            if (entry.UniverseDetails == null && entry.UniverseId != 0)
            {
                entry.UniverseDetails = LoadFromCache(entry.UniverseId);
            }
        }
        await RefreshMissingThumbnailsAsync(list.Select(x => x.UniverseId), token).ConfigureAwait(false);
    }

    private static async Task ResolvePlaceBatch(List<long> placeIds, CancellationToken token)
    {
        string query = string.Join(',', placeIds);
        string? json = await RobloxCookie
            .GetAuthenticatedStringAsync("https://games.roblox.com/v1/games/multiget-place-details?placeIds=" + query, token)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    RememberPlaceDetails(root);
                }
                else if (
                    root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("data", out JsonElement data)
                    && data.ValueKind == JsonValueKind.Array
                )
                {
                    RememberPlaceDetails(data);
                }
                else
                {
                    App.Logger.WriteLine(
                        "UniverseDetails::ResolvePlaces",
                        "The bulk place lookup returned an unexpected response for " + placeIds.Count + " places"
                    );
                }
            }
            catch (JsonException)
            {
                App.Logger.WriteLine(
                    "UniverseDetails::ResolvePlaces",
                    "The bulk place lookup returned unreadable data for " + placeIds.Count + " places"
                );
            }
        }
        List<long> unresolved = placeIds.Where(placeId => !_placeToUniverse.ContainsKey(placeId)).ToList();
        if (unresolved.Count == 0)
            return;
        using SemaphoreSlim gate = new SemaphoreSlim(6, 6);
        Task[] lookups = unresolved
            .Select(async placeId =>
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    PlaceUniverseResponse? resolved = await Http.GetJson<PlaceUniverseResponse>(
                            "https://apis.roblox.com/universes/v1/places/" + placeId + "/universe",
                            token
                        )
                        .ConfigureAwait(false);
                    if (resolved?.UniverseId > 0)
                        _placeToUniverse[placeId] = resolved.UniverseId;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(
                        "UniverseDetails::ResolvePlaces",
                        "Universe lookup failed for place " + placeId + ": " + ex.Message
                    );
                }
                finally
                {
                    gate.Release();
                }
            })
            .ToArray();
        await Task.WhenAll(lookups).ConfigureAwait(false);
    }

    private static void RememberPlaceDetails(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (
                item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("placeId", out JsonElement placeElement)
                || !placeElement.TryGetInt64(out long placeId)
                || placeId <= 0
                || !item.TryGetProperty("universeId", out JsonElement universeElement)
                || !universeElement.TryGetInt64(out long universeId)
                || universeId <= 0
            )
                continue;
            _placeToUniverse[placeId] = universeId;
        }
    }

    private sealed class PlaceUniverseResponse
    {
        [JsonPropertyName("universeId")]
        public long UniverseId { get; set; }
    }

    private static void Store(long id, UniverseDetails details)
    {
        RememberRootPlace(id, details.Data?.RootPlaceId ?? 0);
        if (_cache.TryAdd(id, details))
        {
            _cacheOrder.Enqueue(id);
        }
        else
        {
            _cache[id] = details;
        }
        while (_cache.Count > MaxCacheEntries && _cacheOrder.TryDequeue(out long oldest))
        {
            _cache.TryRemove(oldest, out _);
        }
    }
}
