using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal sealed record RobloxChatPage(List<RobloxChatMessage> Messages, string? Cursor);

internal static class RobloxChatMemory
{
    private const int PreparedChats = 6;

    private const int MaxAvatars = 4000;

    private const int MaxChats = 60;

    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(60);

    private static readonly object Lock = new();

    private static readonly TimeSpan AskAvatarAgainAfter = TimeSpan.FromMinutes(5);

    private static readonly ConcurrentDictionary<long, string> Avatars = new();

    private static readonly ConcurrentDictionary<long, DateTime> AskedAvatars = new();

    private static readonly Dictionary<string, RobloxChatPage> Pages = new(StringComparer.Ordinal);

    private static long _userId;

    private static List<RobloxConversation>? _conversations;

    private static DateTime _conversationsUtc;

    private static List<RobloxChatUser>? _friends;

    public static List<RobloxConversation>? Conversations(long userId)
    {
        lock (Lock)
            return userId == _userId ? _conversations : null;
    }

    public static RobloxConversation? Direct(long userId, long friendId) =>
        Conversations(userId)?.Find(chat => !chat.IsGroup && chat.ParticipantIds.Contains(friendId));

    public static List<RobloxChatUser>? Friends(long userId)
    {
        lock (Lock)
            return userId == _userId ? _friends : null;
    }

    public static RobloxChatPage? Messages(long userId, string conversationId)
    {
        lock (Lock)
            return userId == _userId ? Pages.GetValueOrDefault(conversationId) : null;
    }

    public static string? AvatarOf(long userId) => Avatars.GetValueOrDefault(userId);

    public static void Remember(long userId, List<RobloxConversation> conversations)
    {
        lock (Lock)
        {
            Own(userId);
            _conversations = conversations;
            _conversationsUtc = DateTime.UtcNow;
        }
    }

    public static void Remember(long userId, List<RobloxChatUser> friends)
    {
        lock (Lock)
        {
            Own(userId);
            _friends = friends;
        }
    }

    public static void Remember(long userId, string conversationId, RobloxChatPage page)
    {
        if (userId <= 0)
            return;
        lock (Lock)
        {
            Own(userId);
            if (Pages.Count >= MaxChats && !Pages.ContainsKey(conversationId))
                Pages.Clear();
            Pages[conversationId] = page;
        }
    }

    public static async Task LoadAvatarsAsync(IEnumerable<long> userIds, CancellationToken token)
    {
        DateTime now = DateTime.UtcNow;
        List<long> missing = userIds
            .Where(id => id > 0 && !Avatars.ContainsKey(id) && now - AskedAvatars.GetValueOrDefault(id) > AskAvatarAgainAfter)
            .Distinct()
            .ToList();
        if (missing.Count == 0)
            return;
        Dictionary<long, string> urls = await RobloxChat.GetHeadshotUrlsAsync(missing, token).ConfigureAwait(false);
        if (Avatars.Count + urls.Count > MaxAvatars)
        {
            Avatars.Clear();
            AskedAvatars.Clear();
        }
        foreach (long id in missing.Where(id => urls.Count > 0 && !urls.ContainsKey(id)))
            AskedAvatars[id] = now;
        foreach ((long id, string url) in urls)
            Avatars[id] = url;
    }

    public static async Task<IReadOnlyList<string>> PrepareAsync(long userId, CancellationToken token)
    {
        lock (Lock)
        {
            if (userId == _userId && _conversations != null && DateTime.UtcNow - _conversationsUtc < FreshFor)
                return [];
        }
        RobloxChatResult<List<RobloxConversation>> chats = await RobloxChat.GetConversationsAsync(null, token).ConfigureAwait(false);
        if (chats.Status != RobloxChatStatus.Ready || chats.Value == null)
            return [];
        Remember(userId, chats.Value);
        List<RobloxConversation> recent = chats.Value.OrderByDescending(static chat => chat.UpdatedUtc).ToList();
        List<long> people = recent.SelectMany(static chat => chat.ParticipantIds).Distinct().ToList();
        Task avatars = LoadAvatarsAsync(people, token);
        foreach (RobloxConversation chat in recent.Take(PreparedChats))
        {
            RobloxChatResult<List<RobloxChatMessage>> messages = await RobloxChat.GetMessagesAsync(chat.Id, null, token).ConfigureAwait(false);
            if (messages.Status == RobloxChatStatus.RateLimited)
                break;
            if (messages.Status == RobloxChatStatus.Ready && messages.Value != null)
                Remember(userId, chat.Id, new RobloxChatPage(messages.Value, messages.Cursor));
        }
        await avatars.ConfigureAwait(false);
        return recent
            .Select(chat => AvatarOf(chat.PartnerOf(userId)))
            .OfType<string>()
            .ToList();
    }

    private static void Own(long userId)
    {
        if (userId == _userId)
            return;
        _userId = userId;
        _conversations = null;
        _friends = null;
        Pages.Clear();
    }
}
