using Voidstrap.Models.Entities;

namespace Voidstrap.Integrations;

internal static class GameSuggestionSearch
{
    private const int MaxResults = 8;

    internal static async Task<List<GameSuggestion>> FindAsync(string query, CancellationToken token)
    {
        List<RobloxGame> games = await RobloxGameSearch.FindAsync(query, MaxResults, token).ConfigureAwait(false);
        Dictionary<long, string> icons = await UniverseDetails.FetchIconUrlsAsync(games.Select(static game => game.UniverseId), token).ConfigureAwait(false);
        return games.ConvertAll(game => new GameSuggestion(game.PlaceId, game.UniverseId, game.Name, game.Creator, icons.GetValueOrDefault(game.UniverseId)));
    }
}
