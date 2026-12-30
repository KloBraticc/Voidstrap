namespace Voidstrap.Integrations;

internal static class RobloxUserSearch
{
    private const string Endpoint = "https://apis.roblox.com/search-api/omni-search?verticalType=user&pageType=all&searchQuery=";

    private static readonly string SessionId = Guid.NewGuid().ToString();

    public static async Task<List<RobloxUser>> FindAsync(string query, int limit, CancellationToken token)
    {
        string name = query.Trim().TrimStart('@');
        if (name.Length == 0)
            return [];
        string url = Endpoint + Uri.EscapeDataString(name) + "&sessionId=" + SessionId;
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(url, null, token).ConfigureAwait(false);
        if (response.Body == null)
            throw new HttpRequestException("Roblox answered the user search with status " + response.StatusCode);
        using JsonDocument answer = JsonDocument.Parse(response.Body);
        return Read(answer.RootElement).DistinctBy(static user => user.Id).Take(limit).ToList();
    }

    private static IEnumerable<RobloxUser> Read(JsonElement answer)
    {
        if (!RobloxChat.TryGetArray(answer, out JsonElement results, "searchResults"))
            yield break;
        foreach (JsonElement result in results.EnumerateArray())
        {
            if (!RobloxChat.TryGetArray(result, out JsonElement contents, "contents"))
                continue;
            foreach (JsonElement content in contents.EnumerateArray())
            {
                long id = RobloxChat.ReadLong(content, "contentId");
                string name = RobloxChat.ReadString(content, "username");
                string displayName = RobloxChat.ReadString(content, "displayName");
                if (id > 0 && name.Length > 0)
                    yield return new RobloxUser(id, name, displayName.Length > 0 ? displayName : name);
            }
        }
    }
}
