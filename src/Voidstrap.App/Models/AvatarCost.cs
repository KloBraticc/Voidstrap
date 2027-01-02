namespace Voidstrap.Models;

internal sealed record WornPrice(long Robux, string? Bundle);

internal sealed record AvatarCost(long Total, int NotForSale, Dictionary<long, WornPrice> Prices);
