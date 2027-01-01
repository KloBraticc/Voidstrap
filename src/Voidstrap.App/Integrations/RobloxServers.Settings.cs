namespace Voidstrap.Integrations;

public static partial class RobloxServers
{
    private const string VipServersEndpoint = "https://games.roblox.com/v1/vip-servers/";
    private const string ShutDownEndpoint = "https://apis.roblox.com/matchmaking-api/v1/game-instances/shutdown";

    public static async Task<PrivateServerSettings?> GetPrivateServerSettingsAsync(long serverId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxServers::GetPrivateServerSettingsAsync";
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie) || serverId <= 0)
            return null;
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(VipServersEndpoint + serverId, cookie, token).ConfigureAwait(false);
        if (!response.Succeeded || string.IsNullOrEmpty(response.Body))
        {
            App.Logger.WriteWarning(LOG_IDENT, $"Loading private server {serverId} answered {response.StatusCode}: {ReadApiError(response.Body)}");
            return null;
        }
        return ReadSettings(response.Body);
    }

    public static async Task<string> UpdatePrivateServerAsync(long serverId, string name, bool active, CancellationToken token)
    {
        string payload = JsonSerializer.Serialize(new { name, active });
        (bool ok, _, string error) = await PatchAsync(serverId, "", payload, token).ConfigureAwait(false);
        return ok ? string.Empty : NonEmptyError(error);
    }

    public static async Task<string> SetPrivateServerActiveAsync(long serverId, bool active, CancellationToken token)
    {
        string payload = JsonSerializer.Serialize(new { active });
        (bool ok, _, string error) = await PatchAsync(serverId, "", payload, token).ConfigureAwait(false);
        return ok ? string.Empty : NonEmptyError(error);
    }

    public static async Task<(string Link, string Error)> RenewPrivateServerLinkAsync(PrivateServerSettings current, CancellationToken token)
    {
        string payload = JsonSerializer.Serialize(new { name = current.Name, active = current.Active, newJoinCode = true });
        (bool ok, string? body, string error) = await PatchAsync(current.Id, "", payload, token).ConfigureAwait(false);
        if (!ok)
            return (string.Empty, NonEmptyError(error));
        string link = string.IsNullOrEmpty(body) ? string.Empty : ReadSettings(body)?.Link ?? string.Empty;
        if (link.Length == 0 || string.Equals(link, current.Link, StringComparison.Ordinal))
            link = (await GetPrivateServerSettingsAsync(current.Id, token).ConfigureAwait(false))?.Link ?? string.Empty;
        return (link, link.Length > 0 ? string.Empty : Strings.Common_NetworkError);
    }

    public static async Task<string> ShutDownPrivateServerAsync(long placeId, string jobId, long serverId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxServers::ShutDownPrivateServerAsync";
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
            return Strings.PrivateServers_SignIn;
        string payload = JsonSerializer.Serialize(new { placeId, gameId = jobId, privateServerId = serverId });
        RobloxApiResponse response = await RobloxCookie.SendPostWithCookieAsync(ShutDownEndpoint, payload, cookie, token).ConfigureAwait(false);
        if (response.Succeeded)
            return string.Empty;
        string error = ReadApiError(response.Body);
        App.Logger.WriteWarning(LOG_IDENT, $"Shutting down private server {serverId} answered {response.StatusCode}: {error}");
        return error.Length > 0 ? error : Strings.PrivateServers_ChangeFailed;
    }

    public static async Task<string> UpdatePrivateServerPermissionsAsync(
        PrivateServerSettings current,
        bool friendsAllowed,
        IReadOnlyList<long> usersToAdd,
        IReadOnlyList<long> usersToRemove,
        CancellationToken token
    )
    {
        string payload = JsonSerializer.Serialize(
            new
            {
                clanAllowed = current.ClanAllowed,
                enemyClanId = current.EnemyClanId,
                friendsAllowed,
                usersToAdd,
                usersToRemove,
            }
        );
        (bool ok, _, string error) = await PatchAsync(current.Id, "/permissions", payload, token).ConfigureAwait(false);
        return ok ? string.Empty : NonEmptyError(error);
    }

    public static async Task<string> UpdatePrivateServerRenewalAsync(PrivateServerSettings current, bool active, CancellationToken token)
    {
        string payload = JsonSerializer.Serialize(new { active, price = current.Price });
        (bool ok, _, string error) = await PatchAsync(current.Id, "/subscription", payload, token).ConfigureAwait(false);
        return ok ? string.Empty : NonEmptyError(error);
    }

    private static string NonEmptyError(string error) => error.Length > 0 ? error : Strings.Common_NetworkError;

    private static async Task<(bool Ok, string? Body, string Error)> PatchAsync(long serverId, string path, string payload, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxServers::PatchAsync";
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie) || serverId <= 0)
            return (false, null, Strings.PrivateServers_SignIn);
        RobloxApiResponse response = await RobloxCookie
            .SendPatchWithCookieAsync(VipServersEndpoint + serverId + path, payload, cookie, token)
            .ConfigureAwait(false);
        if (response.Succeeded)
            return (true, response.Body, string.Empty);
        string error = ReadApiError(response.Body);
        App.Logger.WriteWarning(LOG_IDENT, $"Changing private server {serverId}{path} answered {response.StatusCode}: {error}");
        return (false, null, error);
    }

    private static PrivateServerSettings? ReadSettings(string body)
    {
        const string LOG_IDENT = "RobloxServers::ReadSettings";
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            JsonElement permissions = root.TryGetProperty("permissions", out JsonElement p) && p.ValueKind == JsonValueKind.Object ? p : default;
            JsonElement subscription = root.TryGetProperty("subscription", out JsonElement s) && s.ValueKind == JsonValueKind.Object ? s : default;
            List<PrivateServerMember> users = [];
            if (
                permissions.ValueKind == JsonValueKind.Object
                && permissions.TryGetProperty("users", out JsonElement list)
                && list.ValueKind == JsonValueKind.Array
            )
            {
                foreach (JsonElement user in list.EnumerateArray())
                {
                    long id = ReadLong(user, "id");
                    if (id > 0)
                        users.Add(new PrivateServerMember(id, ReadString(user, "name"), ReadString(user, "displayName")));
                }
            }
            long enemyClan = permissions.ValueKind == JsonValueKind.Object ? ReadLong(permissions, "enemyClanId") : 0;
            string expires = subscription.ValueKind == JsonValueKind.Object ? ReadString(subscription, "expirationDate") : string.Empty;
            return new PrivateServerSettings
            {
                Id = ReadLong(root, "id"),
                Name = ReadString(root, "name"),
                Active = ReadBool(root, "active"),
                Link = ReadString(root, "link"),
                FriendsAllowed = permissions.ValueKind == JsonValueKind.Object && ReadBool(permissions, "friendsAllowed"),
                ClanAllowed = permissions.ValueKind == JsonValueKind.Object && ReadBool(permissions, "clanAllowed"),
                EnemyClanId = enemyClan > 0 ? enemyClan : null,
                Users = users,
                RenewActive = subscription.ValueKind == JsonValueKind.Object && ReadBool(subscription, "active"),
                Expired = subscription.ValueKind == JsonValueKind.Object && ReadBool(subscription, "expired"),
                Expires = DateTime.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime when)
                    ? when
                    : null,
                Price = subscription.ValueKind == JsonValueKind.Object ? Math.Max(0, ReadLong(subscription, "price")) : 0,
            };
        }
        catch (JsonException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The private server settings could not be read: " + ex.Message);
            return null;
        }
    }

    private static bool ReadBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
}
