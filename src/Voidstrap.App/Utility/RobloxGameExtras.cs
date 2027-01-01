using System.Collections.Concurrent;
using Voidstrap.Integrations;

namespace Voidstrap.Utility;

internal static class RobloxGameExtras
{
    private static readonly ConcurrentDictionary<string, byte> MissingInvites = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<List<GameSocialLink>> GetSocialLinksAsync(long universeId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameExtras::GetSocialLinksAsync";
        List<GameSocialLink> links = new();
        try
        {
            string? body = await RobloxCookie
                .GetAuthenticatedStringAsync("https://games.roblox.com/v1/games/" + universeId + "/social-links/list", token)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(body))
                return links;
            using JsonDocument doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                return links;
            foreach (JsonElement item in data.EnumerateArray())
            {
                string url = Text(item, "url");
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                    continue;
                links.Add(new GameSocialLink { Type = Text(item, "type"), Title = Text(item, "title"), Url = uri.AbsoluteUri });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Social links could not be loaded for " + universeId + ": " + ex.Message);
        }
        return links;
    }

    public static Task ResolveLinkIconsAsync(IReadOnlyList<GameSocialLink> links, CancellationToken token) =>
        Task.WhenAll(links.Where(static link => link.IconUrl.Length == 0).Select(link => ResolveLinkIconAsync(link, token)));

    private static async Task ResolveLinkIconAsync(GameSocialLink link, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameExtras::ResolveLinkIconAsync";
        string? code = DiscordInviteCode(link.Url);
        if (code == null || MissingInvites.ContainsKey(code))
            return;
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, "https://discord.com/api/v10/invites/" + Uri.EscapeDataString(code));
            request.Options.Set(HttpClientLoggingHandler.NotFoundExpected, true);
            using HttpResponseMessage response = await App.HttpClient.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                MissingInvites.TryAdd(code, 0);
            if (!response.IsSuccessStatusCode)
                return;
            await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("guild", out JsonElement guild) || guild.ValueKind != JsonValueKind.Object)
                return;
            string id = Text(guild, "id");
            string icon = Text(guild, "icon");
            if (id.Length == 0 || icon.Length == 0 || !id.All(char.IsAsciiDigit) || !icon.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                return;
            link.IconUrl = "https://cdn.discordapp.com/icons/" + id + "/" + icon + ".png?size=128";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Discord server icon could not be loaded: " + ex.Message);
        }
    }

    private static string? DiscordInviteCode(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            return null;
        string host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];
        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? code = host switch
        {
            "discord.gg" when parts.Length >= 1 => parts[0],
            "discord.com" or "discordapp.com" when parts.Length >= 2 && parts[0] == "invite" => parts[1],
            _ => null,
        };
        return code != null && code.Length is > 0 and <= 64 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? code : null;
    }

    public static async Task<List<GameUpdatePost>> GetUpdatesAsync(long universeId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameExtras::GetUpdatesAsync";
        List<GameUpdatePost> posts = new();
        try
        {
            string since = DateTime.UtcNow.AddYears(-2).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string? body = await RobloxCookie
                .GetAuthenticatedStringAsync(
                    "https://notifications.roblox.com/v2/stream-notifications/get-latest-game-updates?universeIds="
                        + universeId
                        + "&sinceDateTime="
                        + Uri.EscapeDataString(since),
                    token
                )
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(body))
                return posts;
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out JsonElement data))
                root = data;
            if (root.ValueKind != JsonValueKind.Array)
                return posts;
            foreach (JsonElement item in root.EnumerateArray())
            {
                string content = Text(item, "content");
                if (string.IsNullOrWhiteSpace(content))
                    continue;
                DateTime.TryParse(
                    Text(item, "createdOn"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out DateTime created
                );
                posts.Add(new GameUpdatePost { Content = content.Trim(), CreatedUtc = created });
            }
            posts.Sort(static (a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Game updates could not be loaded for " + universeId + ": " + ex.Message);
        }
        return posts;
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
