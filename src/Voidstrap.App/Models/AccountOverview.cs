namespace Voidstrap.Models;

public sealed record SavedOutfit(long Id, string Name, string? ImageUrl);

public sealed record AccountOverview(
    long? Robux = null,
    bool? Premium = null,
    DateTime? Created = null,
    long? Friends = null,
    long? Followers = null,
    string? AvatarUrl = null,
    List<SavedOutfit>? Outfits = null
);
