namespace Voidstrap.Integrations;

internal static class PrivateServerStore
{
    private const string LegacyFile = "PrivateServers.json";

    private const int ImagesPerRequest = 50;

    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan ImagesFreshFor = TimeSpan.FromDays(3);

    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    private static readonly SemaphoreSlim ImageGate = new(1, 1);

    private static readonly object StateLock = new();

    private static readonly Dictionary<long, (AccountPrivateServer Server, long At)> Edits = [];

    private static PrivateServersSnapshot? _snapshot;

    private static readonly HashSet<long> RequestedImages = [];

    private static long _activeUserId;

    private static (string Cookie, long UserId) _login;

    private static (long UserId, long StartedAt, PrivateServersStatus Status)? _lastRefresh;

    public static event Action? Changed;

    public static PrivateServersSnapshot? Current
    {
        get
        {
            lock (StateLock)
                return _snapshot;
        }
    }

    public static bool IsStale
    {
        get
        {
            lock (StateLock)
            {
                return _lastRefresh is not { Status: PrivateServersStatus.Ready } last
                    || last.UserId != _activeUserId
                    || Stopwatch.GetElapsedTime(last.StartedAt) > FreshFor;
            }
        }
    }

    public static Task LoadSavedAsync() => Task.Run(LoadSaved);

    private static void LoadSaved()
    {
        long userId = CurrentUserId();
        lock (StateLock)
        {
            _activeUserId = userId;
            if (_snapshot?.UserId == userId)
                return;
            bool hadOne = _snapshot != null;
            _snapshot = userId > 0 ? Read(userId) : null;
            if (_snapshot == null && !hadOne)
                return;
        }
        Changed?.Invoke();
    }

    public static async Task<PrivateServersStatus> RefreshAsync(CancellationToken token)
    {
        const string LOG_IDENT = "PrivateServerStore::RefreshAsync";
        long requestedAt = Stopwatch.GetTimestamp();
        await RefreshGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string? cookie = RobloxCookie.Get();
            if (string.IsNullOrEmpty(cookie))
                return PrivateServersStatus.NotSignedIn;
            lock (StateLock)
            {
                if (_lastRefresh is { } last && last.StartedAt >= requestedAt && string.Equals(_login.Cookie, cookie, StringComparison.Ordinal))
                    return last.Status;
            }
            long startedAt = Stopwatch.GetTimestamp();
            Task<RobloxAccount?> accountTask = RobloxCookie.GetAccountAsync(cookie, token);
            (PrivateServersStatus status, List<AccountPrivateServer> servers) = await RobloxServers
                .GetAccountPrivateServersAsync(cookie, token)
                .ConfigureAwait(false);
            long userId = (await accountTask.ConfigureAwait(false))?.UserId ?? CurrentUserId();
            if (userId <= 0)
                return status == PrivateServersStatus.Ready ? PrivateServersStatus.Unavailable : status;
            PrivateServersSnapshot? next = null;
            lock (StateLock)
            {
                _login = (cookie, userId);
                _activeUserId = userId;
                _lastRefresh = (userId, startedAt, status);
                PrivateServersSnapshot? previous = _snapshot?.UserId == userId ? _snapshot : Read(userId);
                if (status == PrivateServersStatus.Ready || (previous == null && servers.Count > 0))
                {
                    next = (previous ?? new PrivateServersSnapshot { UserId = userId }) with { Servers = ApplyEdits(servers, startedAt) };
                    _snapshot = next;
                }
                else
                    _snapshot = previous;
            }
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Roblox answered {status} with {servers.Count(server => server.IsMine)} of your private servers and {servers.Count(server => !server.IsMine)} shared ones in {(int)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds} ms"
            );
            Changed?.Invoke();
            if (next != null)
            {
                if (status == PrivateServersStatus.Ready)
                    Write(next);
                _ = Task.Run(() => RefreshImagesAsync(userId, CancellationToken.None), CancellationToken.None);
            }
            return status;
        }
        finally
        {
            RefreshGate.Release();
        }
    }

    public static void Update(AccountPrivateServer server)
    {
        PrivateServersSnapshot next;
        lock (StateLock)
        {
            Edits[server.Id] = (server, Stopwatch.GetTimestamp());
            if (_snapshot == null || !_snapshot.Servers.Exists(known => known.Id == server.Id))
                return;
            next = _snapshot with { Servers = _snapshot.Servers.ConvertAll(known => known.Id == server.Id ? server : known) };
            _snapshot = next;
        }
        Changed?.Invoke();
        _ = Task.Run(() => Write(next));
    }

    private static long CurrentUserId()
    {
        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
            return 0;
        lock (StateLock)
        {
            if (string.Equals(_login.Cookie, cookie, StringComparison.Ordinal))
                return _login.UserId;
        }
        return SavedAccounts.KnownUserId;
    }

    private static List<AccountPrivateServer> ApplyEdits(List<AccountPrivateServer> servers, long startedAt)
    {
        foreach (long id in Edits.Where(edit => edit.Value.At < startedAt).Select(edit => edit.Key).ToList())
            Edits.Remove(id);
        return Edits.Count == 0
            ? servers
            : servers.ConvertAll(server => Edits.TryGetValue(server.Id, out (AccountPrivateServer Server, long At) edit) ? edit.Server : server);
    }

    private static async Task RefreshImagesAsync(long userId, CancellationToken token)
    {
        const string LOG_IDENT = "PrivateServerStore::RefreshImagesAsync";
        await ImageGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            PrivateServersSnapshot? snapshot;
            lock (StateLock)
                snapshot = _snapshot;
            if (snapshot == null || snapshot.UserId != userId)
                return;
            bool expired = DateTime.UtcNow - snapshot.ImagesAt > ImagesFreshFor;
            List<long> games = snapshot.Servers.Select(server => server.UniverseId).Where(id => id > 0).Distinct().ToList();
            List<long> wanted = games.Where(id => expired || !RequestedImages.Contains(id)).ToList();
            List<long> icons = wanted.Where(id => expired || !snapshot.Icons.ContainsKey(id)).ToList();
            List<long> banners = wanted.Where(id => expired || !snapshot.Banners.ContainsKey(id)).ToList();
            if (icons.Count == 0 && banners.Count == 0)
                return;
            Task<Dictionary<long, string>> iconTask = FetchIconsAsync(icons, token);
            Task<Dictionary<long, string>[]> bannerTask = Task.WhenAll(
                banners.Chunk(ImagesPerRequest).Select(chunk => RobloxFriends.GetGameThumbnailsAsync(chunk, token))
            );
            Dictionary<long, string> foundIcons = await iconTask.ConfigureAwait(false);
            Dictionary<long, string> foundBanners = (await bannerTask.ConfigureAwait(false)).SelectMany(batch => batch).ToDictionary();
            RequestedImages.UnionWith(wanted);
            if (foundIcons.Count == 0 && foundBanners.Count == 0)
                return;
            HashSet<long> known = games.ToHashSet();
            lock (StateLock)
            {
                if (_snapshot == null || _snapshot.UserId != userId)
                    return;
                snapshot = _snapshot with
                {
                    Icons = Merge(_snapshot.Icons, foundIcons, known),
                    Banners = Merge(_snapshot.Banners, foundBanners, known),
                    ImagesAt = expired ? DateTime.UtcNow : _snapshot.ImagesAt,
                };
                _snapshot = snapshot;
            }
            Changed?.Invoke();
            Write(snapshot);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Game pictures could not be loaded: " + ex.Message);
        }
        finally
        {
            ImageGate.Release();
        }
    }

    private static async Task<Dictionary<long, string>> FetchIconsAsync(List<long> games, CancellationToken token)
    {
        const string LOG_IDENT = "PrivateServerStore::FetchIconsAsync";
        try
        {
            await Task.WhenAll(games.Chunk(ImagesPerRequest).Select(chunk => UniverseDetails.FetchBulk(string.Join(",", chunk), token))).ConfigureAwait(false);
            await UniverseDetails.RefreshMissingThumbnailsAsync(games, token).ConfigureAwait(false);
        }
        catch (InvalidHTTPResponseException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Some game icons could not be loaded: " + ex.Message);
        }
        Dictionary<long, string> icons = [];
        foreach (long id in games)
        {
            if (UniverseDetails.LoadFromCache(id)?.Thumbnail?.ImageUrl is { Length: > 0 } url)
                icons[id] = url;
        }
        return icons;
    }

    private static Dictionary<long, string> Merge(Dictionary<long, string> current, Dictionary<long, string> found, HashSet<long> known)
    {
        Dictionary<long, string> merged = current.Where(entry => known.Contains(entry.Key)).ToDictionary();
        foreach ((long id, string url) in found)
            merged[id] = url;
        return merged;
    }

    private static string FileFor(long userId) =>
        Path.Combine(Paths.Cache, "PrivateServers", userId.ToString(CultureInfo.InvariantCulture) + ".json");

    private static PrivateServersSnapshot? Read(long userId)
    {
        const string LOG_IDENT = "PrivateServerStore::Read";
        try
        {
            string path = FileFor(userId);
            if (!File.Exists(path))
                path = Path.Combine(Paths.Cache, LegacyFile);
            if (!File.Exists(path))
                return null;
            PrivateServersSnapshot snapshot = JsonFile.Deserialize<PrivateServersSnapshot>(path);
            return snapshot.UserId == userId ? snapshot : null;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved private server list could not be read: " + ex.Message);
            return null;
        }
    }

    private static void Write(PrivateServersSnapshot snapshot)
    {
        const string LOG_IDENT = "PrivateServerStore::Write";
        try
        {
            string path = FileFor(snapshot.UserId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            JsonFile.SerializeAtomic(path, snapshot, createBackup: false);
            File.Delete(Path.Combine(Paths.Cache, LegacyFile));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The private server list could not be saved: " + ex.Message);
        }
    }
}
