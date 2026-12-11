namespace Voidstrap.Integrations;

public sealed record RobloxTransactionSummaryRow(string Label, long Amount);

public sealed record RobloxTransactionSummary(
    long IncomingTotal,
    long OutgoingTotal,
    long PendingTotal,
    IReadOnlyList<RobloxTransactionSummaryRow> Incoming,
    IReadOnlyList<RobloxTransactionSummaryRow> Outgoing
);

public sealed record RobloxTransactionEntry(
    long Id,
    string Name,
    string Type,
    string AgentName,
    long Amount,
    bool Pending,
    DateTime CreatedUtc
);

public sealed record RobloxTransactionFeed(IReadOnlyList<RobloxTransactionEntry> Entries, string? NextCursor);

public enum RobloxTransactionStatus
{
    Ok,
    NoLogin,
    Unauthorized,
    RateLimited,
    Failed,
}

public sealed record RobloxTransactionResult<T>(RobloxTransactionStatus Status, T? Value, int StatusCode)
{
    public bool Ok => Status == RobloxTransactionStatus.Ok;
}

public static class RobloxTransactions
{
    private const int FeedPageLimit = 100;

    public static async Task<RobloxTransactionResult<RobloxTransactionSummary>> GetSummaryAsync(
        long userId,
        string? cookie,
        string timeFrame,
        CancellationToken token
    )
    {
        const string LOG_IDENT = "RobloxTransactions::GetSummaryAsync";
        if (userId <= 0 || string.IsNullOrEmpty(cookie))
            return new RobloxTransactionResult<RobloxTransactionSummary>(RobloxTransactionStatus.NoLogin, null, 0);
        string url =
            "https://economy.roblox.com/v2/users/"
            + userId.ToString(CultureInfo.InvariantCulture)
            + "/transaction-totals?timeFrame="
            + Uri.EscapeDataString(string.IsNullOrEmpty(timeFrame) ? "Month" : timeFrame)
            + "&transactionType=summary";
        RobloxApiResponse response;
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
            App.Logger?.WriteLine(LOG_IDENT, "The Robux summary request failed: " + ex.Message);
            return new RobloxTransactionResult<RobloxTransactionSummary>(RobloxTransactionStatus.Failed, null, 0);
        }
        if (!TryReadDocument(response, out JsonDocument? document, out RobloxTransactionStatus status, out string? error))
        {
            App.Logger?.WriteLine(LOG_IDENT, error ?? "The Robux summary could not be read");
            return new RobloxTransactionResult<RobloxTransactionSummary>(status, null, response.StatusCode);
        }
        if (document == null)
            return new RobloxTransactionResult<RobloxTransactionSummary>(RobloxTransactionStatus.Failed, null, response.StatusCode);
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new RobloxTransactionResult<RobloxTransactionSummary>(RobloxTransactionStatus.Failed, null, response.StatusCode);
            long? incomingTotal = ReadNumber(root, "incomingRobuxTotal");
            long? outgoingTotal = ReadNumber(root, "outgoingRobuxTotal");
            long? pendingTotal = ReadNumber(root, "pendingRobuxTotal");
            if (incomingTotal == null && outgoingTotal == null && pendingTotal == null)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The Robux summary answered without the expected totals");
                return new RobloxTransactionResult<RobloxTransactionSummary>(RobloxTransactionStatus.Failed, null, response.StatusCode);
            }
            List<RobloxTransactionSummaryRow> incoming = new();
            AddSummaryRow(incoming, root, "salesTotal", Strings.Transactions_Summary_Sales);
            AddSummaryRow(incoming, root, "currencyPurchasesTotal", Strings.Transactions_Summary_CurrencyPurchases);
            AddSummaryRow(incoming, root, "premiumStipendsTotal", Strings.Transactions_Summary_PremiumStipends);
            AddSummaryRow(incoming, root, "premiumPayoutsTotal", Strings.Transactions_Summary_PremiumPayouts);
            AddSummaryRow(incoming, root, "groupPremiumPayoutsTotal", Strings.Transactions_Summary_GroupPremiumPayouts);
            AddSummaryRow(incoming, root, "groupPayoutsTotal", Strings.Transactions_Summary_GroupPayouts);
            AddSummaryRow(incoming, root, "tradeSystemEarningsTotal", Strings.Transactions_Summary_TradeEarnings);
            AddSummaryRow(incoming, root, "affiliateSalesTotal", Strings.Transactions_Summary_AffiliateSales);
            AddSummaryRow(incoming, root, "adsRevsharePayoutsTotal", Strings.Transactions_Summary_AdRevenue);
            AddSummaryRow(incoming, root, "groupAdsRevsharePayoutsTotal", Strings.Transactions_Summary_GroupAdRevenue);
            List<RobloxTransactionSummaryRow> outgoing = new();
            AddSummaryRow(outgoing, root, "purchasesTotal", Strings.Transactions_Summary_Purchases);
            AddSummaryRow(outgoing, root, "tradeSystemCostsTotal", Strings.Transactions_Summary_TradeCosts);
            AddSummaryRow(outgoing, root, "adSpendTotal", Strings.Transactions_Summary_AdSpend);
            AddSummaryRow(outgoing, root, "developerExchangeTotal", Strings.Transactions_Summary_DeveloperExchange);
            return new RobloxTransactionResult<RobloxTransactionSummary>(
                RobloxTransactionStatus.Ok,
                new RobloxTransactionSummary(
                    Magnitude(incomingTotal ?? incoming.Sum(row => row.Amount)),
                    Magnitude(outgoingTotal ?? outgoing.Sum(row => row.Amount)),
                    Magnitude(pendingTotal ?? 0),
                    incoming,
                    outgoing
                ),
                response.StatusCode
            );
        }
    }

    public static async Task<RobloxTransactionResult<RobloxTransactionFeed>> GetFeedAsync(
        long userId,
        string? cookie,
        string transactionType,
        string? cursor,
        CancellationToken token
    )
    {
        const string LOG_IDENT = "RobloxTransactions::GetFeedAsync";
        if (userId <= 0 || string.IsNullOrEmpty(cookie))
            return new RobloxTransactionResult<RobloxTransactionFeed>(RobloxTransactionStatus.NoLogin, null, 0);
        StringBuilder url = new();
        url.Append("https://economy.roblox.com/v2/users/");
        url.Append(userId.ToString(CultureInfo.InvariantCulture));
        url.Append("/transactions?limit=");
        url.Append(FeedPageLimit.ToString(CultureInfo.InvariantCulture));
        url.Append("&sortOrder=Desc&transactionType=");
        url.Append(Uri.EscapeDataString(string.IsNullOrEmpty(transactionType) ? "Purchase" : transactionType));
        if (!string.IsNullOrEmpty(cursor))
        {
            url.Append("&cursor=");
            url.Append(Uri.EscapeDataString(cursor));
        }
        RobloxApiResponse response;
        try
        {
            response = await RobloxCookie.SendGetWithCookieAsync(url.ToString(), cookie, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "The transaction history request failed: " + ex.Message);
            return new RobloxTransactionResult<RobloxTransactionFeed>(RobloxTransactionStatus.Failed, null, 0);
        }
        if (!TryReadDocument(response, out JsonDocument? document, out RobloxTransactionStatus status, out string? error))
        {
            App.Logger?.WriteLine(LOG_IDENT, error ?? "The transaction history could not be read");
            return new RobloxTransactionResult<RobloxTransactionFeed>(status, null, response.StatusCode);
        }
        if (document == null)
            return new RobloxTransactionResult<RobloxTransactionFeed>(RobloxTransactionStatus.Failed, null, response.StatusCode);
        using (document)
        {
            JsonElement root = document.RootElement;
            if (
                root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("data", out JsonElement data)
                || data.ValueKind != JsonValueKind.Array
            )
            {
                App.Logger?.WriteLine(LOG_IDENT, "The transaction history answered without a list");
                return new RobloxTransactionResult<RobloxTransactionFeed>(RobloxTransactionStatus.Failed, null, response.StatusCode);
            }
            string next = ReadString(root, "nextPageCursor");
            return new RobloxTransactionResult<RobloxTransactionFeed>(
                RobloxTransactionStatus.Ok,
                new RobloxTransactionFeed(ReadEntries(data), string.IsNullOrEmpty(next) ? null : next),
                response.StatusCode
            );
        }
    }

    private static bool TryReadDocument(
        RobloxApiResponse response,
        out JsonDocument? document,
        out RobloxTransactionStatus status,
        out string? error
    )
    {
        document = null;
        error = null;
        status = MapStatus(response.StatusCode);
        if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
        {
            error = "The economy service answered " + response.StatusCode;
            return false;
        }
        try
        {
            document = JsonDocument.Parse(response.Body);
            status = RobloxTransactionStatus.Ok;
            return true;
        }
        catch (JsonException ex)
        {
            error = "The transactions response could not be read: " + ex.Message;
            status = RobloxTransactionStatus.Failed;
            return false;
        }
    }

    private static RobloxTransactionStatus MapStatus(int statusCode) =>
        statusCode switch
        {
            401 or 403 => RobloxTransactionStatus.Unauthorized,
            429 => RobloxTransactionStatus.RateLimited,
            _ => RobloxTransactionStatus.Failed,
        };

    private static void AddSummaryRow(List<RobloxTransactionSummaryRow> rows, JsonElement root, string propertyName, string label)
    {
        long? amount = ReadNumber(root, propertyName);
        if (amount == null || amount.Value == 0)
            return;
        rows.Add(new RobloxTransactionSummaryRow(label, Magnitude(amount.Value)));
    }

    private static long Magnitude(long value) => value == long.MinValue ? long.MaxValue : Math.Abs(value);

    private static List<RobloxTransactionEntry> ReadEntries(JsonElement data)
    {
        List<RobloxTransactionEntry> entries = new();
        foreach (JsonElement item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            if (
                !DateTimeOffset.TryParse(
                    ReadString(item, "created"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out DateTimeOffset created
                )
            )
                continue;
            string name = string.Empty;
            string type = ReadString(item, "transactionType").Trim();
            if (item.TryGetProperty("details", out JsonElement details) && details.ValueKind == JsonValueKind.Object)
            {
                name = ReadString(details, "name").Trim();
                if (type.Length == 0)
                    type = ReadString(details, "type").Trim();
            }
            string agent = string.Empty;
            if (item.TryGetProperty("agent", out JsonElement agentElement) && agentElement.ValueKind == JsonValueKind.Object)
                agent = ReadString(agentElement, "name").Trim();
            long amount = 0;
            if (item.TryGetProperty("currency", out JsonElement currency) && currency.ValueKind == JsonValueKind.Object)
                amount = ReadNumber(currency, "amount") ?? 0;
            bool pending = item.TryGetProperty("isPending", out JsonElement pendingElement) && pendingElement.ValueKind == JsonValueKind.True;
            entries.Add(
                new RobloxTransactionEntry(
                    ReadNumber(item, "id") ?? 0,
                    name,
                    type,
                    agent,
                    amount,
                    pending,
                    created.UtcDateTime
                )
            );
        }
        return entries;
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long? ReadNumber(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : null;
}
