using Voidstrap.Integrations;

namespace Voidstrap.Utility;

internal enum BadgeProbeResult
{
    Owned,
    NotOwned,
    RateLimited,
    Hidden,
}

internal sealed class BadgeProbe
{
    private const int MaxResponseBytes = 256 * 1024;

    private static readonly HttpClient Client = CreateClient();

    public static readonly IReadOnlyList<BadgeProbe> Routes =
    [
        new(100, true, "https://badges.roblox.com/v1/users/{0}/badges/{1}/awarded-date", ReadAwardedDate),
        new(60, false, "https://inventory.roblox.com/v1/users/{0}/items/Badge/{1}/is-owned", ReadIsOwned),
        new(60, false, "https://inventory.roblox.com/v1/users/{0}/items/Badge/{1}", ReadItems),
    ];

    private readonly string _format;

    private readonly Func<string, (bool Owned, DateTime When)> _read;

    private BadgeProbe(int perMinute, bool readsPrivateInventories, string format, Func<string, (bool Owned, DateTime When)> read)
    {
        Budget = new RateBudget(perMinute);
        ReadsPrivateInventories = readsPrivateInventories;
        _format = format;
        _read = read;
    }

    public RateBudget Budget { get; }

    public bool ReadsPrivateInventories { get; }

    public async Task<(BadgeProbeResult Result, DateTime When)> CheckAsync(long userId, long badgeId, CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, string.Format(CultureInfo.InvariantCulture, _format, userId, badgeId));
        if (RobloxCookie.Get() is { Length: > 0 } cookie)
            request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
        using HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        Budget.Observe(response);
        switch (response.StatusCode)
        {
            case HttpStatusCode.TooManyRequests:
                return (BadgeProbeResult.RateLimited, DateTime.MinValue);
            case HttpStatusCode.Forbidden when ReadsPrivateInventories:
                Budget.Drain();
                break;
            case HttpStatusCode.Forbidden:
                return (BadgeProbeResult.Hidden, DateTime.MinValue);
            case HttpStatusCode.NoContent:
            case HttpStatusCode.BadRequest:
            case HttpStatusCode.NotFound:
                return (BadgeProbeResult.NotOwned, DateTime.MinValue);
        }
        response.EnsureSuccessStatusCode();
        (bool owned, DateTime when) = _read(await Http.ReadStringBoundedAsync(response.Content, MaxResponseBytes, token).ConfigureAwait(false));
        return (owned ? BadgeProbeResult.Owned : BadgeProbeResult.NotOwned, when);
    }

    private static (bool Owned, DateTime When) ReadAwardedDate(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return (false, DateTime.MinValue);
        using JsonDocument document = JsonDocument.Parse(payload);
        return
            document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("awardedDate", out JsonElement date)
            && date.ValueKind == JsonValueKind.String
            && date.TryGetDateTime(out DateTime when)
            ? (true, when.ToUniversalTime())
            : (false, DateTime.MinValue);
    }

    private static (bool Owned, DateTime When) ReadIsOwned(string payload) =>
        (payload.Trim().Equals("true", StringComparison.OrdinalIgnoreCase), DateTime.MinValue);

    private static (bool Owned, DateTime When) ReadItems(string payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        return (
            document.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0,
            DateTime.MinValue
        );
    }

    private static HttpClient CreateClient()
    {
        HttpClient client = VpnHttpClient.Create(
            TimeSpan.FromSeconds(10),
            static handler =>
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
