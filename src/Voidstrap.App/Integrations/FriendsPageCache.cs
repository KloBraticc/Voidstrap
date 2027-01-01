namespace Voidstrap.Integrations;

internal static class FriendsPageCache
{
    private const int SavedAvatars = 40;

    private const int SavedGames = 12;

    private const int SavedRequestAvatars = 20;

    private const long MaxFileBytes = 8 * 1024 * 1024;

    private const string AvatarFolder = "Friends";

    private const string GameFolder = "FriendGames";

    private const string RequestFolder = "FriendRequests";

    private static readonly TimeSpan PresenceFreshFor = TimeSpan.FromMinutes(10);

    private static readonly Lock Gate = new();

    internal sealed record SavedList(List<FriendEntry> Friends, bool PresenceIsRecent, List<FriendEntry>? Requests);

    private sealed record SavedFriend(
        long UserId,
        string Name,
        string DisplayName,
        string Nickname,
        string AvatarUrl,
        string? GameImage,
        FriendPresenceInfo Presence,
        DateTimeOffset? LastOnline
    );

    private sealed record SavedRequest(long UserId, string Name, string DisplayName, string AvatarUrl, DateTimeOffset? RequestedUtc);

    private sealed record SavedAccountFriends(DateTimeOffset SavedUtc, List<SavedFriend> Friends, List<SavedRequest>? Requests = null);

    private static string FilePath => Path.Combine(Paths.Cache, "FriendsPage.json");

    public static SavedList? Find(long userId)
    {
        SavedAccountFriends? saved;
        lock (Gate)
            saved = Read().GetValueOrDefault(userId);
        if (saved?.Friends == null)
            return null;
        TimeSpan age = DateTimeOffset.UtcNow - saved.SavedUtc;
        bool recent = age >= TimeSpan.Zero && age < PresenceFreshFor;
        IEnumerable<FriendEntry> entries = saved.Friends.DistinctBy(static friend => friend.UserId).Select(friend => Restore(friend, recent, saved.SavedUtc));
        if (!recent)
            entries = entries.OrderByDescending(static entry => entry.LastOnline ?? DateTimeOffset.MinValue);
        List<FriendEntry> friends = entries.ToList();
        Dictionary<string, string> games = friends
            .Take(SavedGames)
            .Select(static entry => entry.GameImage)
            .OfType<string>()
            .Distinct()
            .ToDictionary(static url => url, static url => DiskImageCache.Resolve(url, GameFolder));
        return new SavedList(
            friends
                .Select((entry, index) =>
                    entry with
                    {
                        AvatarFile = index < SavedAvatars && entry.AvatarUrl.Length > 0 ? DiskImageCache.Resolve(entry.AvatarUrl, AvatarFolder) : null,
                        GameFile = entry.GameImage == null ? null : games.GetValueOrDefault(entry.GameImage),
                    }
                )
                .ToList(),
            recent,
            saved.Requests?.DistinctBy(static request => request.UserId).Select(Restore).ToList()
        );
    }

    public static void Save(long userId, IReadOnlyList<FriendEntry> friends)
    {
        foreach (string url in friends.Take(SavedAvatars).Select(static friend => friend.AvatarUrl).Where(static url => url.Length > 0))
            DiskImageCache.Resolve(url, AvatarFolder);
        foreach (string url in friends.Take(SavedGames).Select(static friend => friend.GameImage).OfType<string>())
            DiskImageCache.Resolve(url, GameFolder);
        List<SavedFriend> list = friends
            .Select(static friend => new SavedFriend(
                friend.UserId,
                friend.Name,
                friend.DisplayName,
                friend.Nickname,
                friend.AvatarUrl,
                friend.GameImage,
                friend.Presence,
                friend.LastOnline
            ))
            .ToList();
        lock (Gate)
        {
            Dictionary<long, SavedAccountFriends> accounts = Read();
            accounts[userId] = new SavedAccountFriends(DateTimeOffset.UtcNow, list, accounts.GetValueOrDefault(userId)?.Requests);
            Write(accounts);
        }
    }

    public static void SaveRequests(long userId, IReadOnlyList<FriendEntry> requests)
    {
        foreach (string url in requests.Take(SavedRequestAvatars).Select(static request => request.AvatarUrl).Where(static url => url.Length > 0))
            DiskImageCache.Resolve(url, RequestFolder);
        List<SavedRequest> list = requests
            .Select(static request => new SavedRequest(request.UserId, request.Name, request.DisplayName, request.AvatarUrl, request.RequestedUtc))
            .ToList();
        lock (Gate)
        {
            Dictionary<long, SavedAccountFriends> accounts = Read();
            accounts[userId] = (accounts.GetValueOrDefault(userId) ?? new SavedAccountFriends(default, [])) with { Requests = list };
            Write(accounts);
        }
    }

    public static void Forget(long userId)
    {
        lock (Gate)
        {
            Dictionary<long, SavedAccountFriends> accounts = Read();
            if (accounts.Remove(userId))
                Write(accounts);
        }
    }

    private static FriendEntry Restore(SavedFriend friend, bool recent, DateTimeOffset savedUtc)
    {
        FriendPresenceInfo presence = friend.Presence ?? new FriendPresenceInfo();
        return new FriendEntry
        {
            UserId = friend.UserId,
            Name = friend.Name ?? string.Empty,
            DisplayName = friend.DisplayName ?? string.Empty,
            Nickname = friend.Nickname ?? string.Empty,
            AvatarUrl = friend.AvatarUrl ?? string.Empty,
            GameImage = recent ? friend.GameImage : null,
            Presence = recent ? presence : new FriendPresenceInfo(),
            LastOnline = !recent && presence.Kind != FriendPresenceKind.Offline ? savedUtc : friend.LastOnline,
        };
    }

    private static FriendEntry Restore(SavedRequest request, int index)
    {
        string avatar = request.AvatarUrl ?? string.Empty;
        return new FriendEntry
        {
            UserId = request.UserId,
            Name = request.Name ?? string.Empty,
            DisplayName = request.DisplayName ?? string.Empty,
            AvatarUrl = avatar,
            AvatarFile = index < SavedRequestAvatars && avatar.Length > 0 ? DiskImageCache.Resolve(avatar, RequestFolder) : null,
            RequestedUtc = request.RequestedUtc,
        };
    }

    private static Dictionary<long, SavedAccountFriends> Read()
    {
        const string LOG_IDENT = "FriendsPageCache::Read";
        try
        {
            if (File.Exists(FilePath))
                return JsonFile.Deserialize<Dictionary<long, SavedAccountFriends>>(FilePath, JsonOptions.Tolerant, MaxFileBytes) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved friends could not be read, they are loaded again: " + ex.Message);
        }
        return [];
    }

    private static void Write(Dictionary<long, SavedAccountFriends> accounts)
    {
        const string LOG_IDENT = "FriendsPageCache::Write";
        try
        {
            JsonFile.WriteAtomicText(FilePath, JsonSerializer.Serialize(accounts), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The friends could not be saved for next time: " + ex.Message);
        }
    }
}
