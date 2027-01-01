namespace Voidstrap.Integrations;

public sealed record RobloxPurchase(long ItemId, string Name, string Type, long Amount, DateTime CreatedUtc, string? ImageUrl = null);

public static class RobloxEconomy
{
    private const string LOG_IDENT = "RobloxEconomy";
    private const int MaxApiResponseBytes = 2 * 1024 * 1024;
    private const int MaxTransactionPages = 5;
    private const int MaxPurchases = 500;
    private const int MaxProductPages = 3;
    private const int MaxIconsPerRequest = 100;
    private const string GamePassIconsUrl = "https://thumbnails.roblox.com/v1/game-passes?gamePassIds=";
    private const string ProductIconsUrl = "https://thumbnails.roblox.com/v1/developer-products/icons?developerProductIds=";
    private static readonly TimeSpan ImageTimeout = TimeSpan.FromSeconds(4);
    private static readonly HttpClient Client = CreateClient();

    public static async Task<long?> GetRobuxAsync(long userId, CancellationToken token)
    {
        try
        {
            if (userId <= 0)
                return null;
            string? cookie = RobloxCookie.Get();
            if (string.IsNullOrEmpty(cookie))
                return null;
            using JsonDocument? doc = await GetJsonAsync($"https://economy.roblox.com/v1/users/{userId}/currency", cookie, token).ConfigureAwait(false);
            return ReadNumber(doc?.RootElement, "robux");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Robux balance request failed: " + ex.Message);
            return null;
        }
    }

    public static async Task<IReadOnlyList<RobloxPurchase>?> GetGamePurchasesAsync(long userId, long universeId, long placeId, CancellationToken token)
    {
        List<RobloxPurchase> purchases = new();
        try
        {
            if (userId <= 0 || (universeId <= 0 && placeId <= 0))
                return Array.Empty<RobloxPurchase>();
            string? cookie = RobloxCookie.Get();
            if (string.IsNullOrEmpty(cookie))
                return null;

            string? cursor = null;
            long gameUniverseId = universeId;

            for (int page = 0; page < MaxTransactionPages && purchases.Count < MaxPurchases; page++)
            {
                string url = $"https://economy.roblox.com/v2/users/{userId}/transactions?transactionType=Purchase&limit=100";
                if (!string.IsNullOrEmpty(cursor))
                    url += "&cursor=" + Uri.EscapeDataString(cursor);

                using JsonDocument? doc = await GetJsonAsync(url, cookie, token).ConfigureAwait(false);
                if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    if (page == 0)
                        return null;
                    break;
                }

                if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in data.EnumerateArray())
                    {
                        if (purchases.Count >= MaxPurchases)
                            break;
                        try
                        {
                            if (item.ValueKind != JsonValueKind.Object)
                                continue;

                            if (!item.TryGetProperty("details", out JsonElement details) || details.ValueKind != JsonValueKind.Object)
                                continue;

                            if (!details.TryGetProperty("place", out JsonElement place) || place.ValueKind != JsonValueKind.Object)
                                continue;

                            long? itemUniverseId = ReadNumber(place, "universeId");
                            long? itemPlaceId = ReadNumber(place, "placeId");
                            bool matches = universeId > 0 ? itemUniverseId == universeId : itemPlaceId == placeId;
                            if (!matches)
                                continue;
                            gameUniverseId = itemUniverseId ?? gameUniverseId;

                            string createdRaw = ReadString(item, "created");
                            if (!DateTime.TryParse(createdRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime created))
                                continue;

                            long rawAmount = 0;
                            if (item.TryGetProperty("currency", out JsonElement currency) && currency.ValueKind == JsonValueKind.Object)
                                rawAmount = ReadNumber(currency, "amount") ?? 0;

                            long amount = rawAmount == long.MinValue ? 0 : Math.Abs(rawAmount);
                            string name = ReadString(details, "name").Trim();
                            string type = ReadString(details, "type");

                            purchases.Add(new RobloxPurchase(ReadNumber(details, "id") ?? 0, name, type, amount, created.ToUniversalTime()));
                        }
                        catch
                        {
                        }
                    }
                }

                cursor = ReadString(doc.RootElement, "nextPageCursor");
                if (string.IsNullOrEmpty(cursor))
                    break;
            }

            return await AddImagesAsync(purchases, gameUniverseId, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Purchases request failed: " + ex.Message);
            return purchases.Count > 0 ? purchases : null;
        }
    }

    private static async Task<IReadOnlyList<RobloxPurchase>> AddImagesAsync(List<RobloxPurchase> purchases, long universeId, CancellationToken token)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(ImageTimeout);
        try
        {
            Task<Dictionary<long, string>> passes = GetIconsAsync(GamePassIconsUrl, ItemIds(purchases, "GamePass"), limit.Token);
            Task<Dictionary<long, string>> products = GetProductIconsAsync(universeId, ItemIds(purchases, "DeveloperProduct"), limit.Token);
            await Task.WhenAll(passes, products).ConfigureAwait(false);

            return purchases.ConvertAll(purchase => purchase with
            {
                ImageUrl = purchase.Type switch
                {
                    "GamePass" => passes.Result.GetValueOrDefault(purchase.ItemId),
                    "DeveloperProduct" => products.Result.GetValueOrDefault(purchase.ItemId),
                    _ => null,
                },
            });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Purchase images took too long, showing the list without them");
            return purchases;
        }
    }

    private static long[] ItemIds(List<RobloxPurchase> purchases, string type) =>
        purchases.Where(purchase => purchase.ItemId > 0 && purchase.Type == type).Select(purchase => purchase.ItemId).Distinct().ToArray();

    private static async Task<Dictionary<long, string>> GetProductIconsAsync(long universeId, long[] purchasedIds, CancellationToken token)
    {
        Dictionary<long, long> productIds = new();
        string? cursor = null;
        for (int page = 0; page < MaxProductPages && universeId > 0 && productIds.Count < purchasedIds.Length; page++)
        {
            string url = $"https://apis.roblox.com/developer-products/v2/universes/{universeId}/developerproducts?limit=400";
            if (!string.IsNullOrEmpty(cursor))
                url += "&cursor=" + Uri.EscapeDataString(cursor);

            using JsonDocument? doc = await GetJsonAsync(url, null, token).ConfigureAwait(false);
            foreach (JsonElement product in ReadArray(doc, "developerProducts"))
            {
                if (ReadNumber(product, "DeveloperProductId") is not long productId)
                    continue;
                foreach (long id in new[] { productId, ReadNumber(product, "ProductId") ?? 0 })
                {
                    if (Array.IndexOf(purchasedIds, id) >= 0)
                        productIds.TryAdd(id, productId);
                }
            }

            cursor = ReadString(doc?.RootElement, "nextPageCursor");
            if (string.IsNullOrEmpty(cursor))
                break;
        }

        Dictionary<long, string> icons = await GetIconsAsync(ProductIconsUrl, productIds.Values.Distinct().ToArray(), token).ConfigureAwait(false);
        return productIds
            .Where(pair => icons.ContainsKey(pair.Value))
            .ToDictionary(pair => pair.Key, pair => icons[pair.Value]);
    }

    private static async Task<Dictionary<long, string>> GetIconsAsync(string baseUrl, long[] ids, CancellationToken token)
    {
        Dictionary<long, string> icons = new();
        foreach (long[] batch in ids.Chunk(MaxIconsPerRequest))
        {
            using JsonDocument? doc = await GetJsonAsync(
                baseUrl + string.Join(',', batch) + "&size=150x150&format=Png&isCircular=false",
                null,
                token
            ).ConfigureAwait(false);
            foreach (JsonElement icon in ReadArray(doc, "data"))
            {
                string imageUrl = ReadString(icon, "imageUrl");
                if (ReadNumber(icon, "targetId") is long id && imageUrl.Length > 0 && ReadString(icon, "state") == "Completed")
                    icons[id] = imageUrl;
            }
        }
        return icons;
    }

    private static IEnumerable<JsonElement> ReadArray(JsonDocument? doc, string name) =>
        doc?.RootElement is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static string ReadString(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e
        && e.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long? ReadNumber(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e
        && e.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long number)
            ? number
            : null;

    private static async Task<JsonDocument?> GetJsonAsync(string url, string? cookie, CancellationToken token)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(cookie))
                request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            using HttpResponseMessage response = await Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"{new Uri(url).Host} answered {(int)response.StatusCode} {response.StatusCode}");
                return null;
            }
            return JsonDocument.Parse(
                await Utility.Http.ReadStringBoundedAsync(response.Content, MaxApiResponseBytes, token).ConfigureAwait(false)
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Economy request failed: " + ex.Message);
            return null;
        }
    }

    private static HttpClient CreateClient()
    {
        HttpClient client = Voidstrap.Utility.VpnHttpClient.Create(
            TimeSpan.FromSeconds(10L),
            handler =>
            {
                handler.UseCookies = false;
                handler.AllowAutoRedirect = false;
                handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            }
        );
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Voidstrap/1.0");
        return client;
    }
}
