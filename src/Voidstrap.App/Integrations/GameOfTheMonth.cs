using Voidstrap.Integrations.Plugins;
using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.Elements.Settings;

namespace Voidstrap.Integrations;

internal static class GameOfTheMonth
{
    private const string NotificationPrefix = "gotm:";

    private const string Endpoint = App.ProjectWebsite + "/api/game-of-the-month";

    private const int MaxResponseBytes = 512 * 1024;

    private const int MaxNameLength = 120;

    private const int VisibleTiles = 8;

    private const int TileIconSize = 56;

    private const int WinnerIconSize = 112;

    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(30);

    private static readonly int[] BrowserVotePollSeconds = [4, 5, 6, 10, 15, 20, 30, 30];

    private static readonly HttpClient Client = CreateClient();

    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    private static TimeSpan _clockOffset;

    private static int _watching;

    public static event Action? Changed;

    public static GameOfTheMonthState? Current { get; private set; }

    public static bool VotePending { get; private set; }

    private static DateTimeOffset Now => DateTimeOffset.UtcNow + _clockOffset;

    private static string SavedPath => Path.Combine(Paths.Cache, "GameOfTheMonth.json");

    public static bool IsOutdated => Current is not { } state || IsPast(state);

    private static bool IsPast(GameOfTheMonthState state) => Now.ToUnixTimeMilliseconds() >= (state.Locked ? state.ResetsAt : state.ClosesAt);

    public static bool CanVote =>
        !VotePending && Current is { Locked: false, Mine: null, SiteKey: not null } state && Now.ToUnixTimeMilliseconds() < state.ClosesAt;

    private static HttpClient CreateClient()
    {
        HttpClient client = VpnHttpClient.Create(TimeSpan.FromSeconds(15));
        client.DefaultRequestHeaders.UserAgent.ParseAdd(App.ProjectName + "/" + App.Version);
        return client;
    }

    public static bool IsNotification(string key) => key.StartsWith("info:" + NotificationPrefix, StringComparison.Ordinal);

    public static async Task<bool> RefreshAsync(CancellationToken token)
    {
        const string LOG_IDENT = "GameOfTheMonth::RefreshAsync";
        await RefreshGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using HttpResponseMessage response = await Client.GetAsync(Endpoint, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (!Http.IsJson(response.Content))
            {
                App.Logger.WriteLine(LOG_IDENT, "The website is not running the vote yet");
                return false;
            }
            GameOfTheMonthState state = Parse(await Http.ReadStringBoundedAsync(response.Content, MaxResponseBytes, token).ConfigureAwait(false));
            _clockOffset = DateTimeOffset.FromUnixTimeMilliseconds(state.Now) - DateTimeOffset.UtcNow;
            Current = state;
            NotifyWinner(state.Winner);
            Save(state);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Could not load the vote: " + ex.Message);
            return false;
        }
        finally
        {
            RefreshGate.Release();
        }
        Changed?.Invoke();
        return true;
    }

    private static async Task RestoreAsync(CancellationToken token)
    {
        const string LOG_IDENT = "GameOfTheMonth::RestoreAsync";
        await RefreshGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Current != null || !File.Exists(SavedPath))
                return;
            GameOfTheMonthState state = Parse(JsonFile.ReadText(SavedPath, MaxResponseBytes));
            if (IsPast(state))
                return;
            Current = state;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The saved vote could not be read: " + ex.Message);
            return;
        }
        finally
        {
            RefreshGate.Release();
        }
        Changed?.Invoke();
    }

    private static void Save(GameOfTheMonthState state)
    {
        const string LOG_IDENT = "GameOfTheMonth::Save";
        try
        {
            JsonFile.SerializeAtomic(SavedPath, state, createBackup: false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The vote could not be saved: " + ex.Message);
        }
    }

    public static void PrefetchIcons(double dpi)
    {
        if (Current is not { } state)
            return;
        if (state.Locked)
        {
            DynamicRenderSystem.PrefetchFor(state.Winner?.Icon, WinnerIconSize, WinnerIconSize, dpi);
            return;
        }
        foreach (GameOfTheMonthGame game in state.Games.Take(VisibleTiles))
            DynamicRenderSystem.PrefetchFor(game.Icon, TileIconSize, TileIconSize, dpi);
    }

    private static GameOfTheMonthState Parse(string json)
    {
        if (JsonSerializer.Deserialize<GameOfTheMonthState>(json) is not { ResetsAt: > 0, Month.Length: > 0 } state)
            throw new JsonException("The response is incomplete");
        Dictionary<long, GameOfTheMonthGame> known = Current?.Games.ToDictionary(static game => game.UniverseId) ?? [];
        state.Games = (state.Games ?? [])
            .Where(Clean)
            .DistinctBy(static game => game.UniverseId)
            .Select(game => known.TryGetValue(game.UniverseId, out GameOfTheMonthGame? shown) ? shown.Update(game) : game)
            .ToList();
        if (!Clean(state.Winner))
            state.Winner = null;
        if (App.State.Prop.GameOfTheMonthVoteMonth == state.Month && App.State.Prop.GameOfTheMonthVoteId > 0)
            state.Mine = App.State.Prop.GameOfTheMonthVoteId;
        return state;
    }

    private static bool Clean(GameOfTheMonthGame? game)
    {
        if (game == null || game.UniverseId <= 0 || string.IsNullOrWhiteSpace(game.Name))
            return false;
        game.Name = game.Name.Trim();
        if (game.Name.Length > MaxNameLength)
            game.Name = game.Name[..MaxNameLength];
        if (!IsRobloxImage(game.Icon))
            game.Icon = null;
        return true;
    }

    public static bool IsRobloxImage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase);

    public static async Task<List<GameOfTheMonthGame>> SearchAsync(string query, CancellationToken token)
    {
        if (Current is not { } state)
            return [];
        List<long> ids = await FindUniversesAsync(query, token).ConfigureAwait(false);
        Dictionary<long, GameDetailResponse> details = await RobloxGamesApi.GetManyAsync(ids, token).ConfigureAwait(false);
        if (ids.Count > 0 && details.Count == 0)
            throw new HttpRequestException("Roblox did not return the game details");
        List<GameOfTheMonthGame> found = [];
        foreach (long id in ids)
        {
            if (state.Games.Find(game => game.UniverseId == id) is { } known)
                found.Add(known);
            else if (details.TryGetValue(id, out GameDetailResponse? game) && game.Visits > state.MinVisits)
                found.Add(new GameOfTheMonthGame { UniverseId = id, Name = game.Name ?? string.Empty, Visits = game.Visits });
        }
        found = found.Where(Clean).ToList();
        IEnumerable<long> missing = found.Where(static game => game.Icon == null).Select(static game => game.UniverseId);
        Dictionary<long, string> icons = await UniverseDetails.FetchIconUrlsAsync(missing, token).ConfigureAwait(false);
        foreach (GameOfTheMonthGame game in found)
        {
            if (icons.TryGetValue(game.UniverseId, out string? icon) && IsRobloxImage(icon))
                game.Icon = icon;
        }
        return found;
    }

    private static async Task<List<long>> FindUniversesAsync(string query, CancellationToken token)
    {
        long placeId = MainWindow.ParseCommandPalettePlaceId(query);
        if (placeId > 0)
        {
            await UniverseDetails.ResolvePlacesToUniversesAsync([placeId], token).ConfigureAwait(false);
            if (UniverseDetails.TryGetUniverseForPlace(placeId, out long universeId) && universeId > 0)
                return [universeId];
        }
        List<ActivityData> results = await SessionGameBrowser.SearchGamesAsync(query, token).ConfigureAwait(false);
        return results.Select(static game => game.UniverseId).Where(static id => id > 0).Distinct().ToList();
    }

    public static void Vote(GameOfTheMonthGame game, Action<string?> finished)
    {
        if (!CanVote || Current is not { } state)
            return;
        VotePending = true;
        Changed?.Invoke();
        ModVoteWindow.Open(
            App.ProjectWebsite + "/vote?game=" + game.UniverseId.ToString(CultureInfo.InvariantCulture),
            (result, error) => finished(Finish(state, game.UniverseId, result, error))
        );
    }

    private static string? Finish(GameOfTheMonthState state, long universeId, IReadOnlyDictionary<string, string>? result, int error)
    {
        const string LOG_IDENT = "GameOfTheMonth::Finish";
        VotePending = false;
        bool saved = result != null && result.TryGetValue("game", out string? id) && id == universeId.ToString(CultureInfo.InvariantCulture);
        if (saved)
            RememberVote(state, universeId);
        else if (result != null)
            error = 503;
        App.Logger.WriteLine(LOG_IDENT, saved ? "Saved the vote for " + universeId : error == 0 ? "The vote window was closed" : error < 0 ? "Opened the vote in the browser" : "The vote failed with status " + error);
        Changed?.Invoke();
        if (error < 0)
            _ = WatchBrowserVoteAsync(state.Month, universeId);
        else if (saved || error is 409 or 423)
            _ = RefreshAsync(CancellationToken.None);
        return error switch
        {
            0 => null,
            < 0 => Strings.Ui_GameOfTheMonth_Browser,
            403 => Strings.Ui_VoidstrapMods_VoteBlocked,
            409 => Strings.Ui_GameOfTheMonth_AlreadyVoted,
            423 => Strings.Ui_GameOfTheMonth_Locked,
            429 => Strings.Ui_VoidstrapMods_VoteBusy,
            _ => Strings.Library_Vote_Failed,
        };
    }

    private static void RememberVote(GameOfTheMonthState state, long universeId)
    {
        state.Mine = universeId;
        App.State.Prop.GameOfTheMonthVoteMonth = state.Month;
        App.State.Prop.GameOfTheMonthVoteId = universeId;
        App.State.SaveDeferred();
    }

    private static async Task WatchBrowserVoteAsync(string month, long universeId)
    {
        foreach (int seconds in BrowserVotePollSeconds)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
            if (!await RefreshAsync(CancellationToken.None).ConfigureAwait(false) || Current is not { Mine: long mine } state)
                continue;
            if (mine == universeId && state.Month == month)
                RememberVote(state, universeId);
            return;
        }
    }

    internal static async Task WatchAsync(double dpi, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _watching, 1) != 0)
            return;
        try
        {
            await Task.Run(() => RestoreAsync(token), token).ConfigureAwait(false);
            PrefetchIcons(dpi);
            if (Current != null)
                await Task.Delay(FirstCheckDelay, token).ConfigureAwait(false);
            while (!token.IsCancellationRequested)
            {
                bool loaded = await RefreshAsync(token).ConfigureAwait(false);
                PrefetchIcons(dpi);
                await Task.Delay(loaded ? NextCheck() : RetryInterval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            Interlocked.Exchange(ref _watching, 0);
        }
    }

    private static TimeSpan NextCheck()
    {
        if (Current is not { } state)
            return RetryInterval;
        DateTimeOffset change = DateTimeOffset.FromUnixTimeMilliseconds(state.Locked ? state.ResetsAt : state.ClosesAt);
        TimeSpan wait = change - Now + TimeSpan.FromSeconds(Random.Shared.Next(10, 600));
        return wait > TimeSpan.Zero && wait < CheckInterval ? wait : CheckInterval;
    }

    private static void NotifyWinner(GameOfTheMonthGame? winner)
    {
        const string LOG_IDENT = "GameOfTheMonth::NotifyWinner";
        if (winner is not { Month: { Length: > 0 } month } || !Paths.Initialized || string.CompareOrdinal(month, App.State.Prop.GameOfTheMonthNotified) <= 0)
            return;
        App.State.Prop.GameOfTheMonthNotified = month;
        App.State.SaveDeferred();
        AppNotifications.RecordInfo(
            NotificationPrefix + month,
            string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_Won, winner.Name),
            winner.VotesText,
            winner.Icon ?? ""
        );
        App.Logger.WriteLine(LOG_IDENT, "Game " + winner.UniverseId + " won " + month);
    }
}
