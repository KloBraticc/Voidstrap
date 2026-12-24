using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.Elements.Settings;

namespace Voidstrap.Integrations;

internal static class GameSuggestionSearch
{
    private const int MaxResults = 8;

    internal static async Task<List<GameSuggestion>> FindAsync(string query, CancellationToken token)
    {
        long placeId = MainWindow.ParseCommandPalettePlaceId(query);
        List<ActivityData> games = placeId > 0
            ? [new ActivityData { PlaceId = placeId }]
            : (await SessionGameBrowser.SearchGamesAsync(query, token).ConfigureAwait(false)).Take(MaxResults).ToList();
        if (games.Count == 0)
            return [];
        await UniverseDetails.FetchForEntriesAsync(games, token).ConfigureAwait(false);
        List<GameSuggestion> found = games
            .Where(static game => !string.IsNullOrWhiteSpace(game.UniverseDetails?.Data?.Name))
            .Select(static game => new GameSuggestion(
                game.PlaceId,
                game.UniverseId,
                game.UniverseDetails!.Data.Name,
                game.UniverseDetails.Data.Creator?.Name ?? "",
                game.UniverseDetails.Thumbnail?.ImageUrl))
            .ToList();
        if (found.Count == 0 && placeId <= 0)
            throw new HttpRequestException("Roblox did not return the game details");
        return found;
    }
}
