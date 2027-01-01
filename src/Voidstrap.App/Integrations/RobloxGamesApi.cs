namespace Voidstrap.Integrations;

internal static class RobloxGamesApi
{
    public const int MaxIdsPerRequest = 50;

    private const string Endpoint = "https://games.roblox.com/v1/games?universeIds=";

    private const int MaxAttempts = 3;

    private const int MaxRecentGames = 512;

    private static readonly TimeSpan BatchDelay = TimeSpan.FromMilliseconds(30);

    private static readonly TimeSpan RequestSpacing = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(10);

    private static readonly object Sync = new();

    private static readonly Dictionary<long, (GameDetailResponse? Game, long At)> Recent = new();

    private static readonly Dictionary<long, TaskCompletionSource<GameDetailResponse?>> Pending = new();

    private static readonly Queue<long> Waiting = new();

    private static bool _sending;

    public static bool IsRateLimited => Http.IsRateLimited(Endpoint);

    public static async Task<GameDetailResponse?> GetAsync(long universeId, CancellationToken token, bool waitForRateLimit = true)
    {
        if (universeId <= 0)
            return null;
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            Task<GameDetailResponse?> lookup = Request(universeId, waitForRateLimit);
            try
            {
                return await lookup.WaitAsync(token).ConfigureAwait(false);
            }
            catch (Http.RateLimitedException) when (waitForRateLimit && attempt < MaxAttempts) { }
        }
    }

    public static async Task<Dictionary<long, GameDetailResponse>> GetManyAsync(IEnumerable<long> universeIds, CancellationToken token)
    {
        GameDetailResponse?[] games = await Task.WhenAll(
                universeIds.Where(static id => id > 0).Distinct().Select(id => GetAsync(id, token))
            )
            .ConfigureAwait(false);
        return games.OfType<GameDetailResponse>().ToDictionary(static game => game.Id);
    }

    private static Task<GameDetailResponse?> Request(long universeId, bool waitForRateLimit)
    {
        lock (Sync)
        {
            if (Recent.TryGetValue(universeId, out (GameDetailResponse? Game, long At) recent) && IsFresh(recent.At))
                return Task.FromResult(recent.Game);
            if (!waitForRateLimit && IsRateLimited)
                return Task.FromException<GameDetailResponse?>(new Http.RateLimitedException());
            if (Pending.TryGetValue(universeId, out TaskCompletionSource<GameDetailResponse?>? pending))
                return pending.Task;
            TaskCompletionSource<GameDetailResponse?> lookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending[universeId] = lookup;
            Waiting.Enqueue(universeId);
            if (!_sending)
            {
                _sending = true;
                _ = Task.Run(SendBatchesAsync);
            }
            return lookup.Task;
        }
    }

    private static bool IsFresh(long at) => Stopwatch.GetElapsedTime(at) < FreshFor;

    private static async Task SendBatchesAsync()
    {
        await Task.Delay(BatchDelay).ConfigureAwait(false);
        while (TakeBatch() is { Length: > 0 } batch)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                Complete(batch, await FetchAsync(batch).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                Fail(batch, ex);
            }
            TimeSpan pause = RequestSpacing - Stopwatch.GetElapsedTime(started);
            if (pause > TimeSpan.Zero)
                await Task.Delay(pause).ConfigureAwait(false);
        }
    }

    private static long[] TakeBatch()
    {
        lock (Sync)
        {
            long[] batch = new long[Math.Min(Waiting.Count, MaxIdsPerRequest)];
            for (int index = 0; index < batch.Length; index++)
                batch[index] = Waiting.Dequeue();
            _sending = batch.Length > 0;
            return batch;
        }
    }

    private static async Task<Dictionary<long, GameDetailResponse>> FetchAsync(long[] batch)
    {
        ApiArrayResponse<JsonElement> response = await Http.GetJson<ApiArrayResponse<JsonElement>>(Endpoint + string.Join(',', batch))
            .ConfigureAwait(false);
        Dictionary<long, GameDetailResponse> games = new();
        foreach (JsonElement item in response.Data ?? [])
        {
            if (Read(item) is not { Id: > 0 } game)
                continue;
            games[game.Id] = game;
            UniverseDetails.RememberRootPlace(game.Id, game.RootPlaceId);
        }
        return games;
    }

    private static GameDetailResponse? Read(JsonElement item)
    {
        const string LOG_IDENT = "RobloxGamesApi::Read";

        try
        {
            return item.Deserialize<GameDetailResponse>();
        }
        catch (JsonException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Skipped a game Roblox described in an unexpected way: " + ex.Message);
            return null;
        }
    }

    private static void Complete(long[] batch, Dictionary<long, GameDetailResponse> games)
    {
        lock (Sync)
        {
            if (Recent.Count + batch.Length > MaxRecentGames)
            {
                foreach (long stale in Recent.Where(static entry => !IsFresh(entry.Value.At)).Select(static entry => entry.Key).ToArray())
                    Recent.Remove(stale);
            }
            long now = Stopwatch.GetTimestamp();
            foreach (long universeId in batch)
            {
                games.TryGetValue(universeId, out GameDetailResponse? game);
                Recent[universeId] = (game, now);
                if (Pending.Remove(universeId, out TaskCompletionSource<GameDetailResponse?>? lookup))
                    lookup.TrySetResult(game);
            }
        }
    }

    private static void Fail(long[] batch, Exception error)
    {
        lock (Sync)
        {
            foreach (long universeId in batch)
            {
                if (!Pending.Remove(universeId, out TaskCompletionSource<GameDetailResponse?>? lookup))
                    continue;
                lookup.TrySetException(error);
                _ = lookup.Task.Exception;
            }
        }
    }
}
