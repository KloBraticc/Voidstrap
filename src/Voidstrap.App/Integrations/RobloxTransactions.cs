namespace Voidstrap.Integrations;

public sealed record RobloxTransactionSummary(long Incoming, long Outgoing, long Pending);

public sealed record RobloxTransactionEntry(string Name, string Type, string AgentName, long Amount, bool Pending, DateTime CreatedUtc);

public sealed record RobloxTransactionFeed(IReadOnlyList<RobloxTransactionEntry> Entries, string? NextCursor);

public enum RobloxTransactionStatus
{
    Ok,
    NoLogin,
    Unauthorized,
    RateLimited,
    Failed,
}

public sealed record RobloxTransactionResult<T>(RobloxTransactionStatus Status, T? Value)
{
    public bool Ok => Status == RobloxTransactionStatus.Ok && Value != null;
}

public static class RobloxTransactions
{
    private const string BaseUrl = "https://economy.roblox.com/v2/users/";

    private const int FeedPageLimit = 100;

    private const int MaxRateLimitRetries = 2;

    public static Task<RobloxTransactionResult<RobloxTransactionSummary>> GetSummaryAsync(long userId, string? cookie, string timeFrame, CancellationToken token)
    {
        string url = BaseUrl + userId.ToString(CultureInfo.InvariantCulture) + "/transaction-totals?transactionType=summary&timeFrame=" + Uri.EscapeDataString(timeFrame);
        return GetAsync(url, userId, cookie, ReadSummary, "RobloxTransactions::GetSummaryAsync", token);
    }

    public static Task<RobloxTransactionResult<RobloxTransactionFeed>> GetFeedAsync(long userId, string? cookie, string transactionType, string? cursor, CancellationToken token)
    {
        string url = BaseUrl + userId.ToString(CultureInfo.InvariantCulture) + "/transactions?limit=" + FeedPageLimit.ToString(CultureInfo.InvariantCulture)
            + "&sortOrder=Desc&transactionType=" + Uri.EscapeDataString(transactionType);
        if (!string.IsNullOrEmpty(cursor))
            url += "&cursor=" + Uri.EscapeDataString(cursor);
        return GetAsync(url, userId, cookie, ReadFeed, "RobloxTransactions::GetFeedAsync", token);
    }

    private static async Task<RobloxTransactionResult<T>> GetAsync<T>(string url, long userId, string? cookie, Func<JsonElement, T?> read, string logIdent, CancellationToken token) where T : class
    {
        if (userId <= 0 || string.IsNullOrEmpty(cookie))
            return new(RobloxTransactionStatus.NoLogin, null);
        RobloxApiResponse response;
        int attempt = 0;
        while (true)
        {
            try
            {
                response = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(logIdent, "The request failed: " + ex.Message);
                return new(RobloxTransactionStatus.Failed, null);
            }
            if (response.StatusCode != 429 || attempt >= MaxRateLimitRetries)
                break;
            attempt++;
            TimeSpan wait = response.RetryAfter is TimeSpan retryAfter && retryAfter > TimeSpan.Zero
                ? TimeSpan.FromSeconds(Math.Min(retryAfter.TotalSeconds, 10))
                : TimeSpan.FromSeconds(2 * attempt);
            App.Logger?.WriteWarning(logIdent, "Roblox is limiting requests, retrying in " + wait.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " seconds");
            await Task.Delay(wait, token).ConfigureAwait(false);
        }
        if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
        {
            App.Logger?.WriteWarning(logIdent, "The economy service answered " + response.StatusCode);
            return new(response.StatusCode switch
            {
                401 or 403 => RobloxTransactionStatus.Unauthorized,
                429 => RobloxTransactionStatus.RateLimited,
                _ => RobloxTransactionStatus.Failed,
            }, null);
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
            T? value = document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : null;
            if (value == null)
                App.Logger?.WriteLine(logIdent, "The economy service answered without the expected data");
            return new(value == null ? RobloxTransactionStatus.Failed : RobloxTransactionStatus.Ok, value);
        }
        catch (JsonException ex)
        {
            App.Logger?.WriteWarning(logIdent, "The response could not be read: " + ex.Message);
            return new(RobloxTransactionStatus.Failed, null);
        }
    }

    private static RobloxTransactionSummary? ReadSummary(JsonElement root)
    {
        long? incoming = ReadNumber(root, "incomingRobuxTotal");
        long? outgoing = ReadNumber(root, "outgoingRobuxTotal");
        long? pending = ReadNumber(root, "pendingRobuxTotal");
        if (incoming == null && outgoing == null && pending == null)
            return null;
        return new RobloxTransactionSummary(Magnitude(incoming), Magnitude(outgoing), Magnitude(pending));
    }

    private static RobloxTransactionFeed? ReadFeed(JsonElement root)
    {
        if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            return null;
        List<RobloxTransactionEntry> entries = new();
        foreach (JsonElement item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !DateTimeOffset.TryParse(ReadString(item, "created"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset created))
                continue;
            JsonElement details = Child(item, "details");
            string type = ReadString(item, "transactionType");
            if (type.Length == 0)
                type = ReadString(details, "type");
            entries.Add(new RobloxTransactionEntry(
                ReadString(details, "name"),
                type,
                ReadString(Child(item, "agent"), "name"),
                ReadNumber(Child(item, "currency"), "amount") ?? 0,
                item.TryGetProperty("isPending", out JsonElement pending) && pending.ValueKind == JsonValueKind.True,
                created.UtcDateTime));
        }
        string next = ReadString(root, "nextPageCursor");
        return new RobloxTransactionFeed(entries, next.Length == 0 ? null : next);
    }

    private static long Magnitude(long? value) => value is null or long.MinValue ? 0 : Math.Abs(value.Value);

    private static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object ? value : default;

    private static string ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

    private static long? ReadNumber(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : null;
}
