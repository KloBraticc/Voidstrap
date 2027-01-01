namespace Voidstrap.Integrations;

public enum RandomGameRollStatus
{
    Ok,
    NotSignedIn,
    RateLimited,
    NoResult,
    Failed,
}

public readonly record struct RandomGameRollResult(RandomGameRollStatus Status, long UniverseId, long PlaceId, TimeSpan? RetryAfter);

public static class RobloxRandomGame
{
    private const string Endpoint = "https://apis.roblox.com/group-up/v1/get-lucky-recommendation";

    private const long MaxSafeId = 9007199254740991L;

    public static async Task<RandomGameRollResult> RollAsync(CancellationToken token)
    {
        const string LOG_IDENT = "RobloxRandomGame::RollAsync";

        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
            return new RandomGameRollResult(RandomGameRollStatus.NotSignedIn, 0, 0, null);

        RobloxApiResponse response;
        try
        {
            response = await RobloxCookie.SendGetWithCookieAsync(Endpoint, cookie, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The random game request failed: " + ex.Message);
            return new RandomGameRollResult(RandomGameRollStatus.Failed, 0, 0, null);
        }

        if (response.StatusCode == 429)
            return new RandomGameRollResult(RandomGameRollStatus.RateLimited, 0, 0, response.RetryAfter);

        if (response.StatusCode is 401 or 403)
            return new RandomGameRollResult(RandomGameRollStatus.NotSignedIn, 0, 0, null);

        if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
        {
            App.Logger.WriteWarning(LOG_IDENT, "The random game request returned " + response.StatusCode);
            return new RandomGameRollResult(RandomGameRollStatus.Failed, 0, 0, null);
        }

        if (!TryReadRecommendation(response.Body, out long universeId, out long placeId))
            return new RandomGameRollResult(RandomGameRollStatus.NoResult, 0, 0, null);

        return new RandomGameRollResult(RandomGameRollStatus.Ok, universeId, placeId, null);
    }

    private static bool TryReadRecommendation(string body, out long universeId, out long placeId)
    {
        universeId = 0;
        placeId = 0;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("recommendations", out JsonElement recommendations)
                || recommendations.ValueKind != JsonValueKind.Array)
                return false;
            foreach (JsonElement item in recommendations.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                long candidateUniverse = ReadPositiveId(item, "universeId");
                long candidatePlace = ReadPositiveId(item, "rootPlaceId");
                if (candidateUniverse <= 0 || candidatePlace <= 0)
                    continue;
                universeId = candidateUniverse;
                placeId = candidatePlace;
                return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }
        return false;
    }

    private static long ReadPositiveId(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value))
            return 0;
        long number;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long parsed))
            number = parsed;
        else if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long text))
            number = text;
        else
            return 0;
        return number > 0 && number <= MaxSafeId ? number : 0;
    }
}
