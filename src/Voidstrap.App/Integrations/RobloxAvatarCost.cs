using System.Collections.Concurrent;
using System.Numerics;

namespace Voidstrap.Integrations;

internal static class RobloxAvatarCost
{
    private const long DefaultMoodId = 14618207727;

    private const long RobloxCreatorId = 1;

    private const int MaxItems = 64;

    private const int MaxFailures = 3;

    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan BundlesFreshFor = TimeSpan.FromMinutes(10);

    private static readonly string[] BundleFirst = [.. RobloxAvatar.BodyTypes, .. RobloxAvatar.AnimationTypes];

    private static readonly string[] ClassicClothing = ["TShirt", "Shirt", "Pants"];

    private static readonly ConcurrentDictionary<long, (List<Product> Bundles, DateTime At)> BundlesOfAsset = new();

    private sealed record Product(long Id, string Name, long? Price, bool MadeByRoblox, List<long> Contents);

    private sealed record Offer(ulong Items, long Price, string? Bundle);

    public static async Task<AvatarCost?> GetAsync(IEnumerable<AvatarAsset> worn, CancellationToken token)
    {
        List<AvatarAsset> assets = worn.DistinctBy(static asset => asset.Id).OrderBy(LookupOrder).ToList();
        if (assets.Count > MaxItems)
            return null;
        Dictionary<long, Product>? items = await GetItemsAsync(assets, token).ConfigureAwait(false);
        if (items == null)
            return null;
        Dictionary<long, Product> bundles = new();
        HashSet<long> settled = new();
        foreach (AvatarAsset asset in assets)
        {
            if (settled.Contains(asset.Id) || !items.TryGetValue(asset.Id, out Product? item) || !NeedsBundle(asset, item))
                continue;
            List<Product>? found = await GetBundlesAsync(asset.Id, token).ConfigureAwait(false);
            if (found == null)
                return null;
            foreach (Product bundle in found)
                bundles[bundle.Id] = bundle;
            List<Product> sold = found.Where(static bundle => bundle.Price != null).ToList();
            Product? certain = sold.Find(static bundle => bundle.Price == 0) ?? (item.Price == null && sold.Count == 1 ? sold[0] : null);
            if (certain != null)
                settled.UnionWith(certain.Contents);
        }
        return Calculate(assets, items, bundles.Values);
    }

    private static AvatarCost Calculate(List<AvatarAsset> assets, Dictionary<long, Product> items, IEnumerable<Product> bundles)
    {
        List<Offer> offers = new();
        for (int index = 0; index < assets.Count; index++)
            if ((assets[index].Id == DefaultMoodId ? 0 : items.GetValueOrDefault(assets[index].Id)?.Price) is long price)
                offers.Add(new Offer(1UL << index, price, null));
        foreach (Product bundle in bundles)
            if (bundle.Price is long price && MaskOf(assets, bundle.Contents) is > 0 and ulong mask)
                offers.Add(new Offer(mask, price, bundle.Name));
        offers = offers.OrderBy(static offer => offer.Price).DistinctBy(static offer => offer.Items).ToList();
        ulong left = offers.Aggregate(0UL, static (all, offer) => all | offer.Items);
        List<Offer> chosen = new();
        foreach (Offer free in offers.Where(static offer => offer.Price == 0))
        {
            if ((left & free.Items) == 0)
                continue;
            chosen.Add(free);
            left &= ~free.Items;
        }
        chosen.AddRange(FindCheapest(left, offers, new()).Chosen);
        Dictionary<long, WornPrice> prices = new();
        for (int index = 0; index < assets.Count; index++)
            if (chosen.Find(offer => (offer.Items & (1UL << index)) != 0) is Offer paid)
                prices[assets[index].Id] = new WornPrice(paid.Price, paid.Bundle);
        return new AvatarCost(chosen.Sum(static offer => offer.Price), assets.Count - prices.Count, prices);
    }

    private static (long Price, List<Offer> Chosen) FindCheapest(ulong left, List<Offer> offers, Dictionary<ulong, (long Price, List<Offer> Chosen)> known)
    {
        if (left == 0)
            return (0, []);
        if (known.TryGetValue(left, out (long Price, List<Offer> Chosen) best))
            return best;
        ulong next = 1UL << BitOperations.TrailingZeroCount(left);
        best = (long.MaxValue, []);
        foreach (Offer offer in offers)
        {
            if ((offer.Items & next) == 0)
                continue;
            (long price, List<Offer> chosen) = FindCheapest(left & ~offer.Items, offers, known);
            if (offer.Price + price < best.Price)
                best = (offer.Price + price, [offer, .. chosen]);
        }
        known[left] = best;
        return best;
    }

    private static ulong MaskOf(List<AvatarAsset> assets, List<long> ids)
    {
        ulong mask = 0;
        for (int index = 0; index < assets.Count; index++)
            if (ids.Contains(assets[index].Id))
                mask |= 1UL << index;
        return mask;
    }

    private static int LookupOrder(AvatarAsset asset) => Array.IndexOf(BundleFirst, asset.TypeName) is >= 0 and int order ? order : BundleFirst.Length;

    private static bool NeedsBundle(AvatarAsset asset, Product item) =>
        item.Price != 0 && asset.Id != DefaultMoodId && (item.MadeByRoblox || (item.Price == null && !ClassicClothing.Contains(asset.TypeName)));

    private static async Task<Dictionary<long, Product>?> GetItemsAsync(List<AvatarAsset> assets, CancellationToken token)
    {
        if (assets.Count == 0)
            return new();
        string body = JsonSerializer.Serialize(new { items = assets.Select(static asset => new { itemType = "Asset", id = asset.Id }) });
        using JsonDocument? document = await ReadAsync("https://catalog.roblox.com/v1/catalog/items/details", body, token).ConfigureAwait(false);
        return document == null
            ? null
            : RobloxUserProfile
                .Items(document)
                .Select(static item => new Product(
                    RobloxJson.ReadLong(item, "id"),
                    RobloxJson.ReadString(item, "name").Trim(),
                    ReadPrice(item, !RobloxUserProfile.IsTrue(item, "isOffSale") && RobloxJson.ReadString(item, "priceStatus") != "Off Sale"),
                    RobloxJson.ReadString(item, "creatorType") == "User" && RobloxJson.ReadLong(item, "creatorTargetId") == RobloxCreatorId,
                    []
                ))
                .DistinctBy(static item => item.Id)
                .ToDictionary(static item => item.Id);
    }

    private static async Task<List<Product>?> GetBundlesAsync(long assetId, CancellationToken token)
    {
        if (BundlesOfAsset.TryGetValue(assetId, out (List<Product> Bundles, DateTime At) known) && DateTime.UtcNow - known.At < BundlesFreshFor)
            return known.Bundles;
        string url = "https://catalog.roblox.com/v1/assets/" + assetId.ToString(CultureInfo.InvariantCulture) + "/bundles?limit=100&sortOrder=Asc";
        using JsonDocument? document = await ReadAsync(url, null, token).ConfigureAwait(false);
        if (document == null)
            return null;
        List<Product> bundles = RobloxUserProfile.Items(document).Select(ReadBundle).ToList();
        BundlesOfAsset[assetId] = (bundles, DateTime.UtcNow);
        return bundles;
    }

    private static Product ReadBundle(JsonElement bundle)
    {
        JsonElement product = RobloxUserProfile.Child(bundle, "product");
        bool onSale = RobloxUserProfile.IsTrue(product, "isForSale");
        JsonElement sale = RobloxUserProfile.Child(bundle, "collectibleItemDetail");
        long? price =
            sale.ValueKind == JsonValueKind.Object ? ReadPrice(sale, onSale)
            : onSale ? RobloxUserProfile.ReadCount(product, "priceInRobux")
            : null;
        List<long> contents = RobloxJson.TryGetArray(bundle, out JsonElement parts, "items")
            ? parts.EnumerateArray().Where(static part => RobloxJson.ReadString(part, "type") == "Asset").Select(static part => RobloxJson.ReadLong(part, "id")).ToList()
            : [];
        return new Product(RobloxJson.ReadLong(bundle, "id"), RobloxJson.ReadString(bundle, "name").Trim(), price, false, contents);
    }

    private static long? ReadPrice(JsonElement item, bool onSale) =>
        onSale ? RobloxUserProfile.ReadCount(item, "lowestPrice")
        : RobloxUserProfile.IsTrue(item, "hasResellers") && RobloxUserProfile.ReadCount(item, "lowestResalePrice") is > 0 and long resale ? resale
        : null;

    private static async Task<JsonDocument?> ReadAsync(string url, string? body, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        int failures = 0;
        while (true)
        {
            RobloxApiResponse response = await (
                body == null ? RobloxCookie.SendGetWithCookieAsync(url, null, token) : RobloxCookie.SendPostWithCookieAsync(url, body, null, token)
            ).ConfigureAwait(false);
            if (response.Succeeded)
            {
                JsonDocument? document = RobloxUserProfile.Parse(response);
                if (document != null && RobloxJson.TryGetArray(document.RootElement, out _, "data"))
                    return document;
                document?.Dispose();
                return null;
            }
            if ((!response.RateLimited && ++failures >= MaxFailures) || Stopwatch.GetElapsedTime(started) > Patience)
                return null;
            TimeSpan wait = response.RetryAfter ?? DefaultWait;
            await Task.Delay(wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > LongestWait ? LongestWait : wait, token).ConfigureAwait(false);
        }
    }
}
