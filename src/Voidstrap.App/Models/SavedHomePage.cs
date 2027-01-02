namespace Voidstrap.Models;

internal sealed record SavedGame(
    long UniverseId,
    long PlaceId,
    string Name,
    string PlayerCount,
    string LikePercent,
    string? ThumbnailUrl,
    long? Price = null,
    string? Creator = null,
    bool Purchased = false
);

internal sealed record SavedHomePage(
    SavedGame? Featured,
    string? FeaturedVideoPath,
    List<SavedGame> Recommended,
    List<SavedGame>? History = null,
    string? Login = null,
    long UserId = 0,
    DateTime? SavedUtc = null
);
