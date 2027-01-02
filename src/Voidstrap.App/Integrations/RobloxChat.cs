using System.Text.Json.Nodes;

namespace Voidstrap.Integrations;

public static class RobloxChat
{
    private const string ChatApi = "https://apis.roblox.com/platform-chat-api/v1/";

    private const int MaxResponseBytes = 4 * 1024 * 1024;

    private const int PageSize = 30;

    private const int BatchSize = 100;

    private const int MaxKnownUsers = 4096;

    public const int MaxMessageLength = 500;

    private static readonly HttpClient Client = CreateClient();

    private static readonly Lock UserGate = new();

    private static readonly Dictionary<long, RobloxChatUser> Users = [];

    private static readonly HashSet<string> LoggedShapes = new(StringComparer.Ordinal);

    private static string _csrf = string.Empty;

    private static (int CookieHash, long UserId)? _self;

    private static HttpClient CreateClient()
    {
        HttpClient client = VpnHttpClient.Create(
            TimeSpan.FromSeconds(12),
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

    public static RobloxChatUser? GetCachedUser(long id)
    {
        lock (UserGate)
            return Users.GetValueOrDefault(id);
    }

    public static long KnownSelf() => RobloxCookie.Get() is { Length: > 0 } cookie ? KnownSelf(cookie) : 0;

    private static long KnownSelf(string cookie) =>
        _self is { } known && known.CookieHash == StringComparer.Ordinal.GetHashCode(cookie) ? known.UserId : 0;

    public static async Task<RobloxChatResult<long>> GetSelfAsync(CancellationToken token)
    {
        string? cookie = await Task.Run(RobloxCookie.Get, token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
            return RobloxChatResult<long>.Fail(RobloxChatStatus.NotSignedIn);
        if (KnownSelf(cookie) is > 0 and long known)
            return new RobloxChatResult<long> { Status = RobloxChatStatus.Ready, Value = known };
        RobloxChatResult<RobloxChatUser> self = await AskAsync(
                HttpMethod.Get,
                "https://users.roblox.com/v1/users/authenticated",
                null,
                static root => ReadUser(root, RobloxJson.ReadLong(root, "id")),
                token,
                cookie
            )
            .ConfigureAwait(false);
        if (self.Value == null)
            return RobloxChatResult<long>.Fail(self.Status);
        RememberUser(self.Value);
        _self = (StringComparer.Ordinal.GetHashCode(cookie), self.Value.Id);
        return new RobloxChatResult<long> { Status = RobloxChatStatus.Ready, Value = self.Value.Id };
    }

    public static async Task<RobloxChatResult<List<RobloxConversation>>> GetConversationsAsync(string? cursor, CancellationToken token)
    {
        RobloxChatResult<List<RobloxConversation>> result = await AskAsync(
                HttpMethod.Get,
                ChatApi + "get-user-conversations?include_user_data=true&pageSize=" + PageSize + CursorPart(cursor),
                null,
                static root => ReadList(root, "conversations", ReadConversation),
                token,
                null,
                static root => RobloxJson.ReadString(root, "next_cursor", "nextCursor", "nextPageCursor")
            )
            .ConfigureAwait(false);
        if (result.Value != null)
            await ResolveUsersAsync(result.Value.SelectMany(static chat => chat.ParticipantIds), token).ConfigureAwait(false);
        return result;
    }

    public static async Task<RobloxChatResult<List<RobloxChatMessage>>> GetMessagesAsync(string conversationId, string? cursor, CancellationToken token)
    {
        RobloxChatResult<List<RobloxChatMessage>> result = await AskAsync(
                HttpMethod.Get,
                ChatApi + "get-conversation-messages?conversation_id=" + Uri.EscapeDataString(conversationId) + "&pageSize=" + PageSize + CursorPart(cursor),
                null,
                static root => ReadList(root, "messages", ReadMessage),
                token
            )
            .ConfigureAwait(false);
        if (result.Value == null)
            return result;
        result.Value.Sort(static (first, second) => first.CreatedUtc.CompareTo(second.CreatedUtc));
        await ResolveUsersAsync(result.Value.Select(static message => message.SenderId), token).ConfigureAwait(false);
        return result;
    }

    public static Task<RobloxChatResult<RobloxChatMessage>> SendMessageAsync(string conversationId, string text, CancellationToken token) =>
        AskAsync(
            HttpMethod.Post,
            ChatApi + "send-messages",
            new JsonObject { ["conversation_id"] = conversationId, ["messages"] = new JsonArray(new JsonObject { ["content"] = text }) },
            static root => ReadList(root, "messages", ReadMessage).FirstOrDefault(),
            token
        );

    public static async Task<RobloxChatResult<RobloxConversation>> OpenDirectAsync(long userId, CancellationToken token)
    {
        RobloxChatResult<RobloxConversation> result = await AskAsync(
                HttpMethod.Post,
                ChatApi + "create-conversations",
                new JsonObject
                {
                    ["conversations"] = new JsonArray(new JsonObject { ["type"] = "one_to_one", ["participant_user_ids"] = new JsonArray(userId) }),
                    ["include_user_data"] = true,
                },
                static root => ReadList(root, "conversations", ReadConversation).FirstOrDefault(),
                token
            )
            .ConfigureAwait(false);
        if (result.Value == null)
            return result.Status == RobloxChatStatus.Ready ? RobloxChatResult<RobloxConversation>.Fail(RobloxChatStatus.Unavailable) : result;
        await ResolveUsersAsync(result.Value.ParticipantIds, token).ConfigureAwait(false);
        return result;
    }

    public static Task SendTypingAsync(string conversationId, CancellationToken token) =>
        TellAsync("update-typing-status", new JsonObject { ["conversation_id"] = conversationId }, token);

    public static Task MarkReadAsync(string conversationId, CancellationToken token) =>
        TellAsync("mark-conversations", new JsonObject { ["conversation_ids"] = new JsonArray(conversationId) }, token);

    private static Task TellAsync(string operation, JsonObject body, CancellationToken token) =>
        AskAsync<object>(HttpMethod.Post, ChatApi + operation, body, static _ => null, token);

    public static async Task<RobloxChatResult<List<RobloxChatUser>>> GetFriendsAsync(long userId, CancellationToken token)
    {
        RobloxChatResult<List<RobloxChatUser>> result = await AskAsync(
                HttpMethod.Get,
                "https://friends.roblox.com/v1/users/" + userId.ToString(CultureInfo.InvariantCulture) + "/friends",
                null,
                static root =>
                    ReadList(
                        root,
                        "data",
                        static item => RobloxJson.ReadLong(item, "id") is > 0 and long id ? ReadUser(item, id) ?? new RobloxChatUser { Id = id } : null
                    ),
                token
            )
            .ConfigureAwait(false);
        if (result.Value == null)
            return result;
        foreach (RobloxChatUser friend in result.Value)
            RememberUser(friend);
        await ResolveUsersAsync(result.Value.Select(static friend => friend.Id), token).ConfigureAwait(false);
        List<RobloxChatUser> friends = result
            .Value.DistinctBy(static friend => friend.Id)
            .Select(static friend => GetCachedUser(friend.Id) ?? new RobloxChatUser { Id = friend.Id, Name = friend.Id.ToString(CultureInfo.InvariantCulture) })
            .OrderBy(static friend => friend.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new RobloxChatResult<List<RobloxChatUser>> { Status = RobloxChatStatus.Ready, Value = friends };
    }

    public static Task<Dictionary<long, string>> GetHeadshotUrlsAsync(IEnumerable<long> userIds, CancellationToken token) =>
        GetPictureUrlsAsync("avatar-headshot", "&size=48x48&format=Png&isCircular=true", userIds, token);

    public static Task<Dictionary<long, string>> GetAvatarUrlsAsync(IEnumerable<long> userIds, CancellationToken token) =>
        GetPictureUrlsAsync("avatar", "&size=420x420&format=Png&isCircular=false", userIds, token);

    private static async Task<Dictionary<long, string>> GetPictureUrlsAsync(string kind, string shape, IEnumerable<long> userIds, CancellationToken token)
    {
        Dictionary<long, string> urls = [];
        foreach (long[] batch in userIds.Where(static id => id > 0).Distinct().Chunk(BatchSize))
        {
            string url = "https://thumbnails.roblox.com/v1/users/" + kind + "?userIds=" + string.Join(",", batch) + shape;
            (_, JsonDocument? document) = await SendAsync(HttpMethod.Get, url, null, null, token).ConfigureAwait(false);
            using (document)
            {
                if (document == null || !RobloxJson.TryGetArray(document.RootElement, out JsonElement items, "data"))
                    continue;
                foreach (JsonElement item in items.EnumerateArray())
                {
                    long id = RobloxJson.ReadLong(item, "targetId");
                    string image = RobloxJson.ReadString(item, "imageUrl");
                    if (id > 0 && image.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        urls[id] = image;
                }
            }
        }
        return urls;
    }

    internal static async Task ResolveUsersAsync(IEnumerable<long> userIds, CancellationToken token)
    {
        List<long> missing;
        lock (UserGate)
            missing = userIds.Where(static id => id > 0 && !Users.ContainsKey(id)).Distinct().ToList();
        foreach (long[] batch in missing.Chunk(BatchSize))
        {
            string body = JsonSerializer.Serialize(new Dictionary<string, object> { ["userIds"] = batch, ["excludeBannedUsers"] = false });
            (_, JsonDocument? document) = await SendAsync(HttpMethod.Post, "https://users.roblox.com/v1/users", body, null, token).ConfigureAwait(false);
            using (document)
            {
                if (document == null || !RobloxJson.TryGetArray(document.RootElement, out JsonElement items, "data"))
                    continue;
                foreach (JsonElement item in items.EnumerateArray())
                    RememberUser(ReadUser(item, RobloxJson.ReadLong(item, "id")));
            }
        }
    }

    internal static void RememberUser(RobloxChatUser? user)
    {
        if (user is not { Id: > 0 } || user.Label.Length == 0)
            return;
        lock (UserGate)
        {
            if (Users.Count > MaxKnownUsers)
                Users.Clear();
            Users[user.Id] = user;
        }
    }

    private static async Task<RobloxChatResult<T>> AskAsync<T>(
        HttpMethod method,
        string url,
        JsonObject? body,
        Func<JsonElement, T?> read,
        CancellationToken token,
        string? cookie = null,
        Func<JsonElement, string?>? readCursor = null
    )
        where T : class
    {
        cookie ??= await Task.Run(RobloxCookie.Get, token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
            return RobloxChatResult<T>.Fail(RobloxChatStatus.NotSignedIn);
        (RobloxChatStatus status, JsonDocument? document) = await SendAsync(method, url, body?.ToJsonString(), cookie, token).ConfigureAwait(false);
        using (document)
        {
            if (document == null)
                return RobloxChatResult<T>.Fail(status);
            return new RobloxChatResult<T>
            {
                Status = RobloxChatStatus.Ready,
                Value = read(document.RootElement),
                Cursor = (readCursor ?? RobloxJson.ReadCursor)(document.RootElement),
            };
        }
    }

    private static string CursorPart(string? cursor) => string.IsNullOrEmpty(cursor) ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor);

    private static List<T> ReadList<T>(JsonElement root, string name, Func<JsonElement, T?> read)
        where T : class
    {
        if (RobloxJson.TryGetArray(root, out JsonElement items, name, "data"))
            return items.EnumerateArray().Select(read).OfType<T>().ToList();
        LogShape(name, root);
        return [];
    }

    private static RobloxChatUser? ReadUser(JsonElement item, long id)
    {
        RobloxChatUser user = new()
        {
            Id = id,
            Name = RobloxJson.ReadString(item, "name", "username"),
            DisplayName = RobloxJson.ReadString(item, "display_name", "displayName", "combined_name"),
        };
        return id > 0 && user.Label.Length > 0 ? user : null;
    }

    private static RobloxConversation? ReadConversation(JsonElement item)
    {
        string id = RobloxJson.ReadString(item, "id", "conversation_id", "conversationId");
        if (id.Length == 0)
            return null;
        List<long> participants = [];
        if (RobloxJson.TryGetProperty(item, out JsonElement ids, "participant_user_ids", "participantUserIds") && ids.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement value in ids.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long participant) && participant > 0)
                    participants.Add(participant);
            }
        }
        if (RobloxJson.TryGetProperty(item, out JsonElement people, "user_data", "userData") && people.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty person in people.EnumerateObject())
            {
                if (!long.TryParse(person.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out long userId) || person.Value.ValueKind != JsonValueKind.Object)
                    continue;
                RememberUser(ReadUser(person.Value, userId));
                if (!participants.Contains(userId))
                    participants.Add(userId);
            }
        }
        RobloxChatMessage? last = null;
        if (RobloxJson.TryGetProperty(item, out JsonElement messages, "messages") && messages.ValueKind == JsonValueKind.Array)
            last = messages.EnumerateArray().Select(ReadMessage).OfType<RobloxChatMessage>().MaxBy(static message => message.CreatedUtc);
        if (last == null && RobloxJson.TryGetProperty(item, out JsonElement preview, "preview_message"))
            last = ReadMessage(preview);
        string type = RobloxJson.ReadString(item, "type", "conversation_type");
        return new RobloxConversation
        {
            Id = id,
            IsGroup = type.Length > 0 ? !type.Equals("one_to_one", StringComparison.OrdinalIgnoreCase) : participants.Count > 2,
            Name = RobloxJson.ReadString(item, "name", "title"),
            ParticipantIds = participants,
            LastMessage = last,
            Unread = (int)Math.Clamp(RobloxJson.ReadLong(item, "unread_message_count", "unreadMessageCount"), 0, 9999),
            UpdatedUtc = RobloxJson.ReadTime(item, "updated_at", "updatedAt", "last_updated") ?? last?.CreatedUtc ?? DateTimeOffset.MinValue,
        };
    }

    private static RobloxChatMessage? ReadMessage(JsonElement item)
    {
        string id = RobloxJson.ReadString(item, "id", "message_id", "messageId");
        if (id.Length == 0)
            return null;
        string content = RobloxJson.ReadString(item, "content", "text", "content_text", "message", "body");
        string status = RobloxJson.ReadString(item, "moderation_type", "status");
        return new RobloxChatMessage
        {
            Id = id,
            SenderId = RobloxJson.ReadLong(item, "sender_user_id", "senderUserId", "sender_target_id", "senderTargetId", "sender_id", "senderId", "user_id"),
            Content = content,
            CreatedUtc = RobloxJson.ReadTime(item, "created_at", "createdAt", "sent") ?? DateTimeOffset.UtcNow,
            Moderated = content.Length == 0
                || status.Contains("moderat", StringComparison.OrdinalIgnoreCase) && !status.StartsWith("not", StringComparison.OrdinalIgnoreCase),
        };
    }

    internal static async Task<(RobloxChatStatus Status, JsonDocument? Document)> SendAsync(
        HttpMethod method,
        string url,
        string? body,
        string? cookie,
        CancellationToken token
    )
    {
        const string LOG_IDENT = "RobloxChat::SendAsync";
        Uri uri = new(url);
        if (!RobloxCookie.IsRobloxUrl(uri))
            throw new InvalidOperationException("Refusing to send a chat request outside roblox.com");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpRequestMessage request = new(method, uri);
            if (body != null)
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            if (!string.IsNullOrEmpty(cookie))
                request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            request.Headers.TryAddWithoutValidation("Origin", "https://www.roblox.com");
            request.Headers.TryAddWithoutValidation("Referer", "https://www.roblox.com/");
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            string csrf = _csrf;
            if (method != HttpMethod.Get && csrf.Length > 0)
                request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrf);
            using HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (
                response.StatusCode == HttpStatusCode.Forbidden
                && response.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? values)
                && values.FirstOrDefault() is { Length: > 0 } fresh
                && fresh != csrf
            )
            {
                _csrf = fresh;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return (RobloxChatStatus.SignInExpired, null);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return (RobloxChatStatus.RateLimited, null);
            if (!response.IsSuccessStatusCode)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"{uri.Host}{uri.AbsolutePath} answered {(int)response.StatusCode} {response.StatusCode}");
                return (RobloxChatStatus.Unavailable, null);
            }
            string text = await Http.ReadStringBoundedAsync(response.Content, MaxResponseBytes, token).ConfigureAwait(false);
            try
            {
                return (RobloxChatStatus.Ready, JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text));
            }
            catch (JsonException ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"{uri.AbsolutePath} returned unreadable data: " + ex.Message);
                return (RobloxChatStatus.Unavailable, null);
            }
        }
        return (RobloxChatStatus.Unavailable, null);
    }

    private static void LogShape(string operation, JsonElement root)
    {
        const string LOG_IDENT = "RobloxChat::LogShape";
        string shape = DescribeShape(root, 0);
        lock (LoggedShapes)
        {
            if (LoggedShapes.Count > 64 || !LoggedShapes.Add(operation + shape))
                return;
        }
        App.Logger.WriteLine(LOG_IDENT, operation + " could not be read, response shape " + shape);
    }

    private static string DescribeShape(JsonElement element, int depth) =>
        element.ValueKind switch
        {
            JsonValueKind.Object when depth < 3 => "{"
                + string.Join(",", element.EnumerateObject().Take(16).Select(field => field.Name + ":" + DescribeShape(field.Value, depth + 1)))
                + "}",
            JsonValueKind.Array when depth < 3 => "["
                + (element.GetArrayLength() > 0 ? DescribeShape(element[0], depth + 1) : string.Empty)
                + "]x"
                + element.GetArrayLength(),
            _ => element.ValueKind.ToString(),
        };
}
