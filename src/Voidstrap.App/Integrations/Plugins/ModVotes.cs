using System.Text.Json.Nodes;

namespace Voidstrap.Integrations.Plugins;

internal static class ModVotes
{
    public sealed record Tally(int Likes, int Dislikes, int Mine);

    private const int MaxResponseBytes = 2 * 1024 * 1024;

    private static readonly HttpClient Client = CreateClient();

    private static readonly Dictionary<string, Tally> Tallies = new(StringComparer.Ordinal);

    private static readonly Uri Website = new(App.ProjectWebsite);

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    private static readonly int[] BrowserVotePollSeconds = [3, 4, 5, 8, 12, 20, 30];

    private static DateTime _lastRefresh = DateTime.MinValue;

    private static string? _browserVoteModId;

    private static int _browserVoteExpected;

    private static DateTime _browserVoteUntil = DateTime.MinValue;

    private static DateTime _lastActivatedRefresh = DateTime.MinValue;

    private static int _browserVoteGeneration;

    public static event Action? Changed;

    public static bool Available { get; private set; }

    private static HttpClient CreateClient()
    {
        HttpClient client = new(
            new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            }
        )
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(App.ProjectName + "/" + App.Version);
        return client;
    }

    public static Tally Get(string modId)
    {
        lock (Tallies)
            return Tallies.TryGetValue(modId, out Tally? tally) ? tally : new Tally(0, 0, 0);
    }

    public static async Task RefreshAsync(CancellationToken token, bool force = false)
    {
        const string LOG_IDENT = "ModVotes::RefreshAsync";
        lock (Tallies)
        {
            if (!force && DateTime.UtcNow - _lastRefresh < RefreshInterval)
                return;
            _lastRefresh = DateTime.UtcNow;
        }
        bool loaded = false;
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, App.ProjectWebsite + "/api/mod-votes");
            if (force)
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using HttpResponseMessage response = await Client.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (!Http.IsJson(response.Content))
            {
                App.Logger.WriteLine(LOG_IDENT, "The website is not running mod votes yet");
                MarkUnavailable();
                return;
            }
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            if (JsonNode.Parse(bytes) is not JsonObject root)
            {
                MarkUnavailable();
                return;
            }
            Dictionary<string, Tally> fresh = new(StringComparer.Ordinal);
            JsonObject? mine = root["votes"] as JsonObject;
            if (root["totals"] is JsonArray totals)
                foreach (JsonObject row in totals.OfType<JsonObject>())
                    if (row["mod_id"]?.GetValue<string>() is { } id)
                        fresh[id] = new Tally(Count(row["likes"]), Count(row["dislikes"]), VoteOf(mine?[id]));
            if (mine != null)
                foreach ((string id, JsonNode? vote) in mine)
                    if (!fresh.ContainsKey(id))
                        fresh[id] = new Tally(0, 0, VoteOf(vote));
            lock (Tallies)
            {
                Tallies.Clear();
                foreach ((string id, Tally tally) in fresh)
                    Tallies[id] = tally;
            }
            Available = root["siteKey"] is JsonValue siteKey && siteKey.TryGetValue(out string? key) && !string.IsNullOrEmpty(key);
            loaded = true;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not load mod votes: " + ex.Message);
            MarkUnavailable();
        }
        finally
        {
            if (!loaded)
                lock (Tallies)
                    _lastRefresh = DateTime.MinValue;
        }
    }

    public static void MarkUnavailable()
    {
        if (!Available)
            return;
        Available = false;
        Changed?.Invoke();
    }

    private static int Count(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int count) ? Math.Max(0, count) : 0;

    private static int VoteOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int vote) ? Math.Clamp(vote, -1, 1) : 0;

    public static string VoteUrl(string modId, int vote) =>
        App.ProjectWebsite + "/vote?mod=" + Uri.EscapeDataString(modId) + "&v=" + Math.Clamp(vote, -1, 1);

    public static bool IsWebsite(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals(Website.Host, StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedFrame(string url) =>
        url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("blob:https://", StringComparison.OrdinalIgnoreCase)
        || IsWebsite(url)
        || Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("challenges.cloudflare.com", StringComparison.OrdinalIgnoreCase);

    public static bool TryReadResult(string url, out IReadOnlyDictionary<string, string>? result, out int error)
    {
        result = null;
        error = 0;
        if (!IsWebsite(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || !uri.AbsolutePath.TrimEnd('/').Equals("/vote/done", StringComparison.Ordinal))
            return false;
        Dictionary<string, string> query = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Uri.UnescapeDataString(group.First()[1]), StringComparer.Ordinal);
        if (query.TryGetValue("error", out string? code))
        {
            error = int.TryParse(code, out int status) && status > 0 ? status : 503;
            return true;
        }
        result = query;
        return true;
    }

    public static Tally? ReadTally(IReadOnlyDictionary<string, string> query)
    {
        if (query.TryGetValue("likes", out string? likes) && int.TryParse(likes, out int likeCount)
            && query.TryGetValue("dislikes", out string? dislikes) && int.TryParse(dislikes, out int dislikeCount)
            && query.TryGetValue("vote", out string? vote) && int.TryParse(vote, out int mine))
            return new Tally(Math.Max(0, likeCount), Math.Max(0, dislikeCount), Math.Clamp(mine, -1, 1));
        return null;
    }

    public static void Apply(string modId, Tally tally)
    {
        lock (Tallies)
        {
            Tallies[modId] = tally;
            if (string.Equals(_browserVoteModId, modId, StringComparison.Ordinal) && tally.Mine == _browserVoteExpected)
                _browserVoteUntil = DateTime.MinValue;
        }
        Changed?.Invoke();
    }

    public static void WatchBrowserVote(string modId, int expectedVote)
    {
        int generation;
        lock (Tallies)
        {
            _browserVoteModId = modId;
            _browserVoteExpected = Math.Clamp(expectedVote, -1, 1);
            _browserVoteUntil = DateTime.UtcNow.AddMinutes(2);
            generation = ++_browserVoteGeneration;
        }
        _ = PollBrowserVoteAsync(modId, Math.Clamp(expectedVote, -1, 1), generation);
    }

    public static void NotifyWindowActivated()
    {
        string? modId;
        int expected;
        lock (Tallies)
        {
            DateTime now = DateTime.UtcNow;
            if (_browserVoteModId == null || now > _browserVoteUntil || now - _lastActivatedRefresh < TimeSpan.FromSeconds(1))
                return;
            _lastActivatedRefresh = now;
            modId = _browserVoteModId;
            expected = _browserVoteExpected;
        }
        _ = RefreshBrowserVoteOnceAsync(modId, expected);
    }

    private static async Task PollBrowserVoteAsync(string modId, int expectedVote, int generation)
    {
        foreach (int seconds in BrowserVotePollSeconds)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
            lock (Tallies)
            {
                if (generation != _browserVoteGeneration || DateTime.UtcNow > _browserVoteUntil)
                    return;
            }
            if (await RefreshBrowserVoteOnceAsync(modId, expectedVote).ConfigureAwait(false))
                return;
        }
    }

    private static async Task<bool> RefreshBrowserVoteOnceAsync(string modId, int expectedVote)
    {
        await RefreshAsync(CancellationToken.None, true).ConfigureAwait(false);
        lock (Tallies)
        {
            if (Tallies.TryGetValue(modId, out Tally? tally) && tally.Mine == expectedVote)
            {
                if (string.Equals(_browserVoteModId, modId, StringComparison.Ordinal))
                    _browserVoteUntil = DateTime.MinValue;
                return true;
            }
        }
        return false;
    }
}
