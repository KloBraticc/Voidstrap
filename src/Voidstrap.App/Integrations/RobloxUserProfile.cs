using System.Collections.Concurrent;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.Integrations;

internal static class RobloxUserProfile
{
    private const string ProfileApi = "https://apis.roblox.com/profile-platform-api/v1/profiles/get";

    private const int ThumbnailBatch = 100;

    private const int PresenceSortLimit = 200;

    private const int PeoplePageSize = 100;

    private static readonly TimeSpan LongestRateLimitWait = TimeSpan.FromSeconds(6);

    private static readonly int[] ThumbnailRetryMs = [0, 1200, 2500, 5000];

    private static readonly ConcurrentDictionary<(string Type, long Id), string> Thumbnails = new();

    public static async Task<(UserProfileState State, UserProfileInfo? Profile)> GetAsync(long userId, CancellationToken token)
    {
        string? cookie = RobloxCookie.Get();
        string id = Text(userId);
        Task<RobloxApiResponse> detailsTask = SendAsync("https://users.roblox.com/v1/users/" + id, null, cookie, token);
        Task<RobloxApiResponse> profileTask = SendAsync(ProfileApi, ProfileBody(id), cookie, token);
        Task<ProfileFriendship> friendshipTask = GetFriendshipAsync(userId, token);
        await Task.WhenAll(detailsTask, profileTask, friendshipTask).ConfigureAwait(false);
        RobloxApiResponse detailsResponse = await detailsTask.ConfigureAwait(false);
        if (detailsResponse.StatusCode is 404 or 400)
            return (UserProfileState.NotFound, null);
        using JsonDocument? details = Parse(detailsResponse);
        using JsonDocument? profile = Parse(await profileTask.ConfigureAwait(false));
        if (details == null && profile == null)
            return (UserProfileState.Unavailable, null);
        JsonElement user = details?.RootElement ?? default;
        JsonElement components = Child(profile?.RootElement ?? default, "components");
        JsonElement header = Child(components, "UserProfileHeader");
        JsonElement names = Child(header, "names");
        JsonElement counts = Child(header, "counts");
        JsonElement about = Child(components, "About");
        string name = FirstText(RobloxChat.ReadString(user, "name"), RobloxChat.ReadString(names, "username"));
        ProfileFriendship friendship = await friendshipTask.ConfigureAwait(false);
        return (
            UserProfileState.Ready,
            new UserProfileInfo
            {
                UserId = userId,
                Name = name,
                DisplayName = FirstText(RobloxChat.ReadString(user, "displayName"), RobloxChat.ReadString(names, "displayName", "primaryName"), name),
                Description = FirstText(RobloxChat.ReadString(user, "description"), RobloxChat.ReadString(about, "description", "about", "bio")).Trim(),
                Created = RobloxChat.ReadTime(user, "created"),
                Verified = IsTrue(user, "hasVerifiedBadge") || IsTrue(header, "isVerified"),
                Premium = IsTrue(header, "isPremium"),
                Banned = IsTrue(user, "isBanned"),
                Friends = ReadCount(counts, "friendsCount"),
                Followers = ReadCount(counts, "followersCount"),
                Following = ReadCount(counts, "followingsCount"),
                MutualFriends = ReadCount(counts, "mutualFriendsCount") ?? 0,
                BackgroundAssetId = ReadCount(Child(components, "ProfileBackground"), "assetId") ?? 0,
                Friendship = friendship,
            }
        );
    }

    public static async Task<ProfileFriendship> GetFriendshipAsync(long userId, CancellationToken token)
    {
        RobloxChatResult<long> self = await RobloxChat.GetSelfAsync(token).ConfigureAwait(false);
        if (self.Status != RobloxChatStatus.Ready)
            return ProfileFriendship.Unknown;
        if (self.Value == userId)
            return ProfileFriendship.Self;
        (_, JsonDocument? document) = await RobloxChat
            .SendAsync(
                HttpMethod.Get,
                "https://friends.roblox.com/v1/users/" + Text(self.Value) + "/friends/statuses?userIds=" + Text(userId),
                null,
                RobloxCookie.Get(),
                token
            )
            .ConfigureAwait(false);
        using (document)
        {
            if (document == null || !RobloxChat.TryGetArray(document.RootElement, out JsonElement items, "data"))
                return ProfileFriendship.Unknown;
            foreach (JsonElement item in items.EnumerateArray())
                if (RobloxChat.ReadLong(item, "id") == userId)
                    return ReadFriendship(item);
        }
        return ProfileFriendship.Unknown;
    }

    public static async Task<ProfilePageResult?> GetGamesAsync(long userId, bool favorites, string? cursor, CancellationToken token)
    {
        string url =
            "https://games.roblox.com/v2/users/"
            + Text(userId)
            + (favorites ? "/favorite/games?limit=50&sortOrder=Desc" : "/games?accessFilter=Public&limit=50&sortOrder=Desc")
            + CursorQuery(cursor);
        using JsonDocument? document = Parse(await SendAsync(url, null, null, token).ConfigureAwait(false));
        if (document == null)
            return null;
        List<ProfileTile> games = new();
        foreach (JsonElement item in Items(document))
        {
            long universeId = RobloxChat.ReadLong(item, "id");
            if (universeId <= 0)
                continue;
            string creator = RobloxChat.ReadString(Child(item, "creator"), "name");
            long visits = RobloxChat.ReadLong(item, "placeVisits");
            games.Add(
                new ProfileTile(
                    universeId,
                    RobloxChat.ReadString(item, "name").Trim(),
                    favorites && creator.Length > 0 ? () => creator : () => string.Format(Strings.Ui_Profile_Visits, LibraryViewModel.FormatCount(visits))
                )
                {
                    PlaceId = RobloxChat.ReadLong(Child(item, "rootPlace"), "id"),
                }
            );
        }
        return new ProfilePageResult(games, RobloxChat.ReadCursor(document.RootElement));
    }

    public static async Task<ProfilePageResult?> GetCommunitiesAsync(long userId, CancellationToken token)
    {
        using JsonDocument? document = Parse(
            await SendAsync("https://groups.roblox.com/v1/users/" + Text(userId) + "/groups/roles", null, null, token).ConfigureAwait(false)
        );
        if (document == null)
            return null;
        List<ProfileTile> groups = new();
        foreach (JsonElement item in Items(document))
        {
            JsonElement group = Child(item, "group");
            long id = RobloxChat.ReadLong(group, "id");
            if (id <= 0)
                continue;
            string role = RobloxChat.ReadString(Child(item, "role"), "name").Trim();
            long members = RobloxChat.ReadLong(group, "memberCount");
            groups.Add(
                new ProfileTile(
                    id,
                    RobloxChat.ReadString(group, "name").Trim(),
                    () => string.Join("  ·  ", new[] { role, string.Format(Strings.Ui_Profile_Members, LibraryViewModel.FormatCount(members)) }.Where(static part => part.Length > 0))
                )
                {
                    Verified = IsTrue(group, "hasVerifiedBadge"),
                }
            );
        }
        return new ProfilePageResult(groups, null);
    }

    public static async Task<ProfilePageResult?> GetBadgesAsync(long userId, string? cursor, CancellationToken token)
    {
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
            return new ProfilePageResult([], null);
        using JsonDocument? document = Parse(
            await SendAsync("https://badges.roblox.com/v1/users/" + Text(userId) + "/badges?limit=100&sortOrder=Desc" + CursorQuery(cursor), null, cookie, token)
                .ConfigureAwait(false)
        );
        if (document == null)
            return null;
        List<ProfileTile> badges = new();
        foreach (JsonElement item in Items(document))
            if (RobloxChat.ReadLong(item, "id") is > 0 and long id)
                badges.Add(new ProfileTile(id, FirstText(RobloxChat.ReadString(item, "displayName"), RobloxChat.ReadString(item, "name")).Trim()));
        return new ProfilePageResult(badges, RobloxChat.ReadCursor(document.RootElement));
    }

    public static async Task<List<string>> GetPreviousNamesAsync(long userId, CancellationToken token)
    {
        using JsonDocument? document = Parse(
            await SendAsync("https://users.roblox.com/v1/users/" + Text(userId) + "/username-history?limit=50&sortOrder=Desc", null, null, token).ConfigureAwait(false)
        );
        return document == null
            ? []
            : Items(document).Select(static item => RobloxChat.ReadString(item, "name")).Where(static name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<(RobloxChatStatus Status, List<ProfileTile> People, string? Cursor)> GetPeopleAsync(
        long userId,
        ProfilePeopleKind kind,
        string? cursor,
        CancellationToken token
    )
    {
        if (kind == ProfilePeopleKind.Friends)
        {
            RobloxChatResult<List<RobloxChatUser>> friends = await RobloxChat.GetFriendsAsync(userId, token).ConfigureAwait(false);
            if (friends.Status != RobloxChatStatus.Ready || friends.Value == null)
                return (friends.Status, [], null);
            List<ProfileTile> people = friends.Value.Select(ToPerson).ToList();
            await FillPresenceAsync(people.Take(PresenceSortLimit).ToList(), token).ConfigureAwait(false);
            return (RobloxChatStatus.Ready, people.OrderBy(static person => person.PresenceRank).ToList(), null);
        }
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
            return (RobloxChatStatus.NotSignedIn, [], null);
        string url =
            "https://friends.roblox.com/v1/users/"
            + Text(userId)
            + (kind == ProfilePeopleKind.Followers ? "/followers" : "/followings")
            + "?limit="
            + PeoplePageSize.ToString(CultureInfo.InvariantCulture)
            + "&sortOrder=Desc"
            + CursorQuery(cursor);
        (RobloxChatStatus status, JsonDocument? document) = await RobloxChat.SendAsync(HttpMethod.Get, url, null, cookie, token).ConfigureAwait(false);
        using (document)
        {
            if (document == null)
                return (status, [], null);
            List<long> ids = Items(document).Select(static item => RobloxChat.ReadLong(item, "id")).Where(static id => id > 0).Distinct().ToList();
            await RobloxChat.ResolveUsersAsync(ids, token).ConfigureAwait(false);
            List<ProfileTile> people = ids.Select(RobloxChat.GetCachedUser).OfType<RobloxChatUser>().Select(ToPerson).ToList();
            return (RobloxChatStatus.Ready, people, RobloxChat.ReadCursor(document.RootElement));
        }
    }

    public static async Task FillPresenceAsync(IReadOnlyList<ProfileTile> people, CancellationToken token)
    {
        if (people.Count == 0 || string.IsNullOrEmpty(RobloxCookie.Get()))
            return;
        Dictionary<long, FriendPresenceInfo> presence = await RobloxFriends
            .GetPresenceAsync(people.Select(static person => person.Id).ToList(), token, null, false)
            .ConfigureAwait(false);
        foreach (ProfileTile person in people)
            if (presence.TryGetValue(person.Id, out FriendPresenceInfo? info))
                person.SetPresence(info);
    }

    public static async Task FillImagesAsync(IReadOnlyList<ProfileTile> tiles, string type, CancellationToken token)
    {
        Dictionary<long, ProfileTile> waiting = new();
        foreach (ProfileTile tile in tiles)
            if (Thumbnails.TryGetValue((type, tile.Id), out string? known))
                tile.ImageUrl = known;
            else
                waiting[tile.Id] = tile;
        foreach (int delay in ThumbnailRetryMs)
        {
            if (waiting.Count == 0)
                return;
            if (delay > 0)
                await Task.Delay(delay, token).ConfigureAwait(false);
            HashSet<long> pending = new();
            foreach (long[] batch in waiting.Keys.Chunk(ThumbnailBatch).ToList())
            {
                Dictionary<long, string> found = new();
                pending.UnionWith(await RobloxOutfits.RequestThumbnailBatchAsync([.. batch], found, token, type).ConfigureAwait(false));
                foreach ((long id, string url) in found)
                {
                    Thumbnails[(type, id)] = url;
                    if (waiting.TryGetValue(id, out ProfileTile? tile))
                        tile.ImageUrl = url;
                }
            }
            foreach (long done in waiting.Keys.Where(id => !pending.Contains(id)).ToList())
                waiting.Remove(done);
        }
    }

    public static async Task FillPricesAsync(IReadOnlyList<ProfileTile> items, CancellationToken token)
    {
        if (items.Count == 0)
            return;
        string body = JsonSerializer.Serialize(new { items = items.Select(static item => new { itemType = "Asset", id = item.Id }) });
        using JsonDocument? document = Parse(await SendAsync("https://catalog.roblox.com/v1/catalog/items/details", body, null, token).ConfigureAwait(false));
        if (document == null)
            return;
        Dictionary<long, ProfileTile> byId = items.ToDictionary(static item => item.Id);
        foreach (JsonElement item in Items(document))
        {
            if (!byId.TryGetValue(RobloxChat.ReadLong(item, "id"), out ProfileTile? tile))
                continue;
            long? price = ReadCount(item, "lowestPrice") is > 0 and long lowest ? lowest : ReadCount(item, "price");
            tile.SetPrice(price, price == null || IsTrue(item, "isOffSale"));
        }
    }

    public static async Task<string?> GetHeadshotAsync(long userId, CancellationToken token)
    {
        ProfileTile tile = new(userId, string.Empty);
        await FillImagesAsync([tile], "AvatarHeadShot", token).ConfigureAwait(false);
        return tile.ImageUrl;
    }

    public static async Task<string?> GetBackgroundAsync(long assetId, CancellationToken token)
    {
        using JsonDocument? document = Parse(
            await SendAsync(
                    "https://thumbnails.roblox.com/v1/assets?assetIds=" + Text(assetId) + "&returnPolicy=PlaceHolder&size=768x432&format=Png&isCircular=false",
                    null,
                    null,
                    token
                )
                .ConfigureAwait(false)
        );
        return document == null
            ? null
            : Items(document).Select(static item => RobloxChat.ReadString(item, "imageUrl")).FirstOrDefault(static url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    private static ProfileTile ToPerson(RobloxChatUser user)
    {
        string handle = "@" + user.Name;
        return new ProfileTile(user.Id, user.Label, () => handle);
    }

    private static string ProfileBody(string id) =>
        JsonSerializer.Serialize(
            new
            {
                profileId = id,
                profileType = "User",
                components = new[] { new { component = "UserProfileHeader" }, new { component = "About" }, new { component = "ProfileBackground" } },
                includeComponentOrdering = false,
            }
        );

    private static async Task<RobloxApiResponse> SendAsync(string url, string? body, string? cookie, CancellationToken token)
    {
        RobloxApiResponse response = await SendOnceAsync(url, body, cookie, token).ConfigureAwait(false);
        if (response.StatusCode == 401 && !string.IsNullOrEmpty(cookie))
            response = await SendOnceAsync(url, body, null, token).ConfigureAwait(false);
        if (!response.RateLimited)
            return response;
        TimeSpan wait = response.RetryAfter ?? TimeSpan.FromSeconds(2);
        await Task.Delay(wait > LongestRateLimitWait ? LongestRateLimitWait : wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait, token).ConfigureAwait(false);
        return await SendOnceAsync(url, body, cookie, token).ConfigureAwait(false);
    }

    private static Task<RobloxApiResponse> SendOnceAsync(string url, string? body, string? cookie, CancellationToken token) =>
        body == null ? RobloxCookie.SendGetWithCookieAsync(url, cookie, token) : RobloxCookie.SendPostWithCookieAsync(url, body, cookie, token);

    private static JsonDocument? Parse(RobloxApiResponse response)
    {
        const string LOG_IDENT = "RobloxUserProfile::Parse";
        if (!response.Succeeded || string.IsNullOrWhiteSpace(response.Body))
            return null;
        try
        {
            return JsonDocument.Parse(response.Body);
        }
        catch (JsonException ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "A profile response could not be read: " + ex.Message);
            return null;
        }
    }

    private static List<JsonElement> Items(JsonDocument document) =>
        RobloxChat.TryGetArray(document.RootElement, out JsonElement items, "data") ? items.EnumerateArray().ToList() : [];

    private static ProfileFriendship ReadFriendship(JsonElement item)
    {
        if (item.TryGetProperty("status", out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int code))
            return code switch
            {
                0 => ProfileFriendship.None,
                1 => ProfileFriendship.Friends,
                2 => ProfileFriendship.RequestSent,
                3 => ProfileFriendship.RequestReceived,
                _ => ProfileFriendship.Unknown,
            };
        return RobloxChat.ReadString(item, "status") switch
        {
            "NotFriends" => ProfileFriendship.None,
            "Friends" => ProfileFriendship.Friends,
            "RequestSent" => ProfileFriendship.RequestSent,
            "RequestReceived" => ProfileFriendship.RequestReceived,
            _ => ProfileFriendship.Unknown,
        };
    }

    private static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement child) ? child : default;

    private static bool IsTrue(JsonElement element, string name) => Child(element, name).ValueKind == JsonValueKind.True;

    private static long? ReadCount(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long number) ? number : null;

    private static string FirstText(params string[] values) => values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static string CursorQuery(string? cursor) => string.IsNullOrEmpty(cursor) ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor);

    private static string Text(long id) => id.ToString(CultureInfo.InvariantCulture);
}
