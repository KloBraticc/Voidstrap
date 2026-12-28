using Voidstrap.Models.APIs.Roblox;
using Voidstrap.Models.Entities;

namespace Voidstrap.Integrations;

internal static class RobloxGameSearch
{
    private const string Endpoint = "https://apis.roblox.com/search-api/omni-search?pageType=all&searchQuery=";

    private const int MaxPages = 4;

    private static readonly string SessionId = Guid.NewGuid().ToString();

    public static async Task<List<RobloxGame>> FindAsync(string query, int limit, CancellationToken token)
    {
        long placeId = RobloxPlaceLink.Read(query);
        if (placeId <= 0)
            return await FindByNameAsync(query, limit, token).ConfigureAwait(false);
        Task<RobloxGame?> place = FindByPlaceAsync(placeId, token);
        Task<List<RobloxGame>> named = RobloxPlaceLink.IsPlaceId(query)
            ? FindByNameAsync(query, limit, token)
            : Task.FromResult(new List<RobloxGame>());
        await Task.WhenAll(place, named).ConfigureAwait(false);
        List<RobloxGame> games = await named.ConfigureAwait(false);
        if (await place.ConfigureAwait(false) is not { } exact)
            return games;
        games.RemoveAll(game => game.UniverseId == exact.UniverseId);
        games.Insert(0, exact);
        return Limit(games, limit);
    }

    public static async Task<List<RobloxGame>> FindByNameAsync(string name, int limit, CancellationToken token)
    {
        List<RobloxGame> games = [];
        HashSet<long> seen = [];
        string pageToken = "";
        for (int page = 0; page < MaxPages && games.Count < limit; page++)
        {
            string url = Endpoint + Uri.EscapeDataString(name) + "&pageToken=" + Uri.EscapeDataString(pageToken) + "&sessionId=" + SessionId;
            using JsonDocument? answer = await ReadAsync(url, required: page == 0, token).ConfigureAwait(false);
            if (answer == null)
                break;
            games.AddRange(ReadGames(answer.RootElement).Where(game => seen.Add(game.UniverseId)));
            pageToken = ReadText(answer.RootElement, "nextPageToken");
            if (pageToken.Length == 0)
                break;
        }
        return Limit(games, limit);
    }

    public static async Task<RobloxGame?> FindByPlaceAsync(long placeId, CancellationToken token)
    {
        long universeId;
        using (JsonDocument? place = await ReadAsync($"https://apis.roblox.com/universes/v1/places/{placeId}/universe", required: true, token).ConfigureAwait(false))
            universeId = place == null ? 0 : ReadNumber(place.RootElement, "universeId");
        if (universeId <= 0)
            return null;
        Task<GameDetailResponse?> details = RobloxGamesApi.GetAsync(universeId, token);
        Task<JsonDocument?> votes = ReadAsync($"https://games.roblox.com/v1/games/votes?universeIds={universeId}", required: false, token);
        await Task.WhenAll(details, votes).ConfigureAwait(false);
        using JsonDocument? rating = await votes.ConfigureAwait(false);
        if (await details.ConfigureAwait(false) is not { } game)
            return null;
        GameLiveData.RememberPrice(universeId, game.Price is > 0 ? game.Price : null);
        UniverseDetails.RememberRootPlace(universeId, game.RootPlaceId);
        JsonElement voted = rating == null ? default : ReadItems(rating.RootElement, "data").FirstOrDefault();
        return new RobloxGame(
            placeId,
            universeId,
            game.Name ?? "",
            game.Creator?.Name ?? "",
            game.Playing,
            ReadNumber(voted, "upVotes"),
            ReadNumber(voted, "downVotes")
        );
    }

    public static RobloxGame? ReadGame(JsonElement game)
    {
        RobloxGame read = new(
            ReadNumber(game, "rootPlaceId"),
            ReadNumber(game, "universeId"),
            ReadText(game, "name"),
            ReadText(game, "creatorName"),
            ReadNumber(game, "playerCount"),
            ReadNumber(game, "totalUpVotes"),
            ReadNumber(game, "totalDownVotes")
        );
        return read is { PlaceId: > 0, UniverseId: > 0, Name.Length: > 0 } ? read : null;
    }

    private static IEnumerable<RobloxGame> ReadGames(JsonElement answer) =>
        from result in ReadItems(answer, "searchResults")
        from content in ReadItems(result, "contents")
        where !(content.TryGetProperty("isSponsored", out JsonElement sponsored) && sponsored.ValueKind == JsonValueKind.True)
        let game = ReadGame(content)
        where game != null
        select game;

    private static async Task<JsonDocument?> ReadAsync(string url, bool required, CancellationToken token)
    {
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(url, null, token).ConfigureAwait(false);
        if (response.Body != null)
            return JsonDocument.Parse(response.Body);
        return required ? throw new HttpRequestException("Roblox answered the search with status " + response.StatusCode) : null;
    }

    private static IEnumerable<JsonElement> ReadItems(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out JsonElement items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray()
            : [];

    private static long ReadNumber(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long number)
            ? number
            : 0;

    private static string ReadText(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static List<RobloxGame> Limit(List<RobloxGame> games, int limit) => games.Count > limit ? games.GetRange(0, limit) : games;
}
