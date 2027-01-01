using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Security.Cryptography;
using System.Web;

namespace Voidstrap.Integrations;

public static partial class RoReviewService
{
    private const string ApiHost = "hermivore.cat";
    private const string ApiBase = "https://" + ApiHost;
    private const string RobloxAuthorizeUrl = "https://apis.roblox.com/oauth/v1/authorizations";
    private const string RobloxAvatarUrl = "https://thumbnails.roblox.com/v1/users/avatar-headshot?size=150x150&format=Png&isCircular=true&userIds=";
    private const string RobloxUsersUrl = "https://users.roblox.com/v1/users";
    private const int MaxResponseBytes = 512 * 1024;
    private const int MaxReviewBytes = 8 * 1024 * 1024;
    public const int MaxReviewLength = 8000;
    private const int MaxReasonLength = 200;
    private const int MaxLookupIds = 100;
    private const int MaxFetchAttempts = 3;
    internal const int MaxConcurrentRequests = 3;
    private const long MaxUnixTime = 32503680000;
    private const int MaxUserCacheEntries = 4000;
    private const int MaxRecentPlaces = 64;
    private const int AuthOutageCooldownMs = 60000;
    private const int AuthFailureCooldownMs = 10000;

    private static readonly TimeSpan AuthTimeout = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan HeadlessApprovalWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BrowserApprovalWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PrefetchFreshFor = TimeSpan.FromSeconds(60);

    private static readonly HttpClient Client = VpnHttpClient.Create(
        TimeSpan.FromSeconds(12),
        handler =>
        {
            handler.UseCookies = false;
            handler.AllowAutoRedirect = false;
            handler.MaxConnectionsPerServer = MaxConcurrentRequests;
        }
    );

    private static readonly HttpClient RobloxClient = VpnHttpClient.Create(
        TimeSpan.FromSeconds(12),
        handler =>
        {
            handler.UseCookies = false;
            handler.AllowAutoRedirect = false;
        }
    );

    private static readonly ConcurrentDictionary<long, string> _avatarCache = new();
    private static readonly ConcurrentDictionary<long, string> _nameCache = new();
    private static readonly ConcurrentDictionary<long, long> _revisions = new();
    private static readonly ConcurrentDictionary<long, Task<RoReviewData?>> _inFlightFetches = new();
    private static readonly ConcurrentDictionary<long, (RoReviewData Data, DateTime At)> _recent = new();
    private static readonly object _sessionStoreGate = new();
    private static long _cooldownUntilTicks;
    private static long _backgroundCooldownUntilTicks;
    private static int _rateLimitStrikes;

    private static string? _sessionToken;
    private static long _sessionUserId;
    private static string? _sessionUsername;
    private static long _sessionGeneration;
    private static long _identityGeneration;
    private static long _restoreAttemptedIdentity = -1;
    private static DateTimeOffset _sessionValidatedAt;
    private static readonly object _authLockObj = new();
    private static Task<bool>? _currentAuthTask;
    private static CancellationTokenSource? _currentAuthCancellation;
    private static MutationContext? _currentAuthContext;
    private static bool _currentAuthAllowsBrowser;
    private static long _silentSignInFailedIdentity = -1;
    private static long _authUnavailableUntil;

    private sealed record SessionSnapshot(string Token, long UserId, string? Username, long Generation);

    private sealed record OAuthChallenge(string SessionId, Uri AuthUrl);

    private sealed class StoredSession
    {
        public string Token { get; set; } = string.Empty;
        public string? Username { get; set; }
    }

    private sealed record MutationContext(long IdentityGeneration, long UserId);

    [GeneratedRegex("@<([0-9]{1,18})>(?![\\p{L}\\p{N}_])", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern { get; }

    public static TimeSpan CooldownRemaining
    {
        get
        {
            long until = Math.Max(Interlocked.Read(ref _cooldownUntilTicks), Interlocked.Read(ref _backgroundCooldownUntilTicks));
            long remaining = until - DateTime.UtcNow.Ticks;
            return remaining > 0 ? TimeSpan.FromTicks(remaining) : TimeSpan.Zero;
        }
    }

    public static async Task WaitForCooldownAsync(CancellationToken ct)
    {
        TimeSpan remaining = CooldownRemaining;
        if (remaining > TimeSpan.Zero)
            await Task.Delay(remaining, ct).ConfigureAwait(false);
    }

    private static bool InCooldown(ref long untilTicks) => DateTime.UtcNow.Ticks < Interlocked.Read(ref untilTicks);

    private static bool NoteRateLimit(HttpResponseMessage response, ref long untilTicks)
    {
        const string LOG_IDENT = "RoReviewService::NoteRateLimit";

        if (response.StatusCode != HttpStatusCode.TooManyRequests && response.StatusCode != HttpStatusCode.ServiceUnavailable)
        {
            Interlocked.Exchange(ref _rateLimitStrikes, 0);
            return false;
        }
        int strikes = Math.Min(Interlocked.Increment(ref _rateLimitStrikes), 6);
        TimeSpan wait = response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date is DateTimeOffset date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(2 << strikes));
        if (wait < TimeSpan.FromSeconds(1))
            wait = TimeSpan.FromSeconds(1);
        if (wait > TimeSpan.FromSeconds(120))
            wait = TimeSpan.FromSeconds(120);
        long until = DateTime.UtcNow.Add(wait).Ticks;
        long current = Interlocked.Read(ref untilTicks);
        if (until > current)
            Interlocked.Exchange(ref untilTicks, until);
        App.Logger.WriteWarning(LOG_IDENT, "Rate limited, cooling down for " + (int)wait.TotalSeconds + " seconds");
        return true;
    }

    public static bool IsAuthenticated
    {
        get
        {
            lock (_authLockObj)
                return !string.IsNullOrEmpty(_sessionToken);
        }
    }

    public static bool IsAuthenticating
    {
        get
        {
            lock (_authLockObj)
                return _currentAuthTask is { IsCompleted: false };
        }
    }

    public static long SessionUserId
    {
        get
        {
            lock (_authLockObj)
                return _sessionUserId;
        }
    }

    public static string? SessionUsername
    {
        get
        {
            lock (_authLockObj)
                return _sessionUsername;
        }
    }

    public static long SessionGeneration
    {
        get
        {
            lock (_authLockObj)
                return _sessionGeneration;
        }
    }

    public static event Action? AuthenticationChanged;
    public static event Action? AuthStateChanged;
    public static event Action<RoReviewData>? ReviewsUpdated;
    public static event Action<RoReviewEntry, string?>? ReviewChanged;

    public static string? GetCachedAvatar(long userId) => _avatarCache.TryGetValue(userId, out string? url) && url.Length > 0 ? url : null;

    private static void CacheUser(ConcurrentDictionary<long, string> cache, long userId, string value)
    {
        if (cache.Count >= MaxUserCacheEntries)
            cache.Clear();
        cache[userId] = value;
    }

    private static SessionSnapshot? CaptureSession()
    {
        lock (_authLockObj)
        {
            if (string.IsNullOrEmpty(_sessionToken))
                return null;
            return new SessionSnapshot(_sessionToken, _sessionUserId, _sessionUsername, _sessionGeneration);
        }
    }

    private static bool IsCurrentSession(SessionSnapshot session)
    {
        lock (_authLockObj)
        {
            return _sessionGeneration == session.Generation
                && _sessionUserId == session.UserId
                && string.Equals(_sessionToken, session.Token, StringComparison.Ordinal);
        }
    }

    private static MutationContext CaptureMutationContext()
    {
        lock (_authLockObj)
        {
            long userId = string.IsNullOrEmpty(_sessionToken) ? 0 : _sessionUserId;
            return new MutationContext(_identityGeneration, userId);
        }
    }

    private static bool IsMutationContextCurrent(MutationContext context, SessionSnapshot? session = null)
    {
        lock (_authLockObj)
        {
            if (_identityGeneration != context.IdentityGeneration)
                return false;
            if (context.UserId > 0 && (string.IsNullOrEmpty(_sessionToken) || _sessionUserId != context.UserId))
                return false;
            if (
                session != null
                && (
                    _sessionGeneration != session.Generation
                    || _sessionUserId != session.UserId
                    || !string.Equals(_sessionToken, session.Token, StringComparison.Ordinal)
                )
            )
                return false;
            return true;
        }
    }

    private static bool IsSameMutationIdentity(MutationContext left, MutationContext right) =>
        left.IdentityGeneration == right.IdentityGeneration
        && (left.UserId <= 0 || right.UserId <= 0 || left.UserId == right.UserId);

    private static bool IsSessionGenerationCurrent(long generation)
    {
        lock (_authLockObj)
            return _sessionGeneration == generation;
    }

    private static async Task<SessionSnapshot?> ValidateSessionAsync(CancellationToken ct, bool force = false)
    {
        SessionSnapshot? snapshot = CaptureSession();
        if (snapshot == null)
            return await TryRestoreSessionAsync(false, ct).ConfigureAwait(false);

        lock (_authLockObj)
        {
            if (_sessionGeneration != snapshot.Generation || !string.Equals(_sessionToken, snapshot.Token, StringComparison.Ordinal))
                return null;
            if (!force && DateTimeOffset.UtcNow - _sessionValidatedAt < TimeSpan.FromSeconds(15))
                return snapshot;
        }

        string? cookie = await Task.Run(() => RobloxCookie.Get(), ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
        {
            ClearSessionIfCurrent(snapshot);
            return null;
        }

        RobloxAccount? account = await RobloxCookie.GetAccountAsync(cookie, ct).ConfigureAwait(false);
        if (account == null)
            return null;
        if (account.UserId != snapshot.UserId)
        {
            ClearSessionIfCurrent(snapshot);
            return await TryRestoreSessionAsync(false, ct).ConfigureAwait(false);
        }

        lock (_authLockObj)
        {
            if (_sessionGeneration != snapshot.Generation || !string.Equals(_sessionToken, snapshot.Token, StringComparison.Ordinal))
                return null;
            _sessionValidatedAt = DateTimeOffset.UtcNow;
            return snapshot;
        }
    }

    private static async Task<SessionSnapshot?> TryRestoreSessionAsync(bool force, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::TryRestoreSessionAsync";

        long identity;
        long generation;
        lock (_authLockObj)
        {
            if (!string.IsNullOrEmpty(_sessionToken))
                return new SessionSnapshot(_sessionToken, _sessionUserId, _sessionUsername, _sessionGeneration);
            if (!force && _restoreAttemptedIdentity == _identityGeneration)
                return null;
            _restoreAttemptedIdentity = _identityGeneration;
            identity = _identityGeneration;
            generation = _sessionGeneration;
        }

        bool finished = false;
        try
        {
            string? cookie = await Task.Run(() => RobloxCookie.Get(), ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(cookie))
            {
                finished = true;
                return null;
            }
            RobloxAccount? account = await RobloxCookie.GetAccountAsync(cookie, ct).ConfigureAwait(false);
            if (account == null || account.UserId <= 0)
                return null;
            finished = true;
            StoredSession? stored = LoadStoredSession(account.UserId);
            if (stored == null)
                return null;

            SessionSnapshot snapshot;
            lock (_authLockObj)
            {
                if (_identityGeneration != identity || _sessionGeneration != generation || !string.IsNullOrEmpty(_sessionToken))
                    return null;
                _sessionToken = stored.Token;
                _sessionUserId = account.UserId;
                _sessionUsername = string.IsNullOrWhiteSpace(stored.Username) ? account.Username : stored.Username;
                _sessionValidatedAt = DateTimeOffset.UtcNow;
                _sessionGeneration++;
                snapshot = new SessionSnapshot(_sessionToken, _sessionUserId, _sessionUsername, _sessionGeneration);
            }
            App.Logger.WriteLine(LOG_IDENT, "Restored the saved RoReview sign in");
            AuthenticationChanged?.Invoke();
            return snapshot;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not restore the saved sign in: " + ex.Message);
            return null;
        }
        finally
        {
            if (!finished)
            {
                lock (_authLockObj)
                {
                    if (_restoreAttemptedIdentity == identity)
                        _restoreAttemptedIdentity = -1;
                }
            }
        }
    }

    private static bool ClearSessionIfCurrent(SessionSnapshot session, bool cancelPendingAuthentication = true, bool forget = false)
    {
        CancellationTokenSource? cancellation = null;
        lock (_authLockObj)
        {
            if (_sessionGeneration != session.Generation || !string.Equals(_sessionToken, session.Token, StringComparison.Ordinal))
                return false;

            _sessionGeneration++;
            _identityGeneration++;
            _sessionToken = null;
            _sessionUserId = 0;
            _sessionUsername = null;
            _sessionValidatedAt = default;

            if (cancelPendingAuthentication)
            {
                cancellation = _currentAuthCancellation;
                _currentAuthCancellation = null;
                _currentAuthTask = null;
                _currentAuthContext = null;
            }
        }

        if (forget)
            ForgetStoredSession(session.UserId);
        CancelAuthentication(cancellation);
        AuthenticationChanged?.Invoke();
        if (cancellation != null)
            AuthStateChanged?.Invoke();
        return true;
    }

    private static void CancelAuthentication(CancellationTokenSource? cancellation)
    {
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    public static void InvalidateSession()
    {
        CancellationTokenSource? cancellation;
        lock (_authLockObj)
        {
            _sessionGeneration++;
            _identityGeneration++;
            _sessionToken = null;
            _sessionUserId = 0;
            _sessionUsername = null;
            _sessionValidatedAt = default;
            _restoreAttemptedIdentity = -1;
            cancellation = _currentAuthCancellation;
            _currentAuthCancellation = null;
            _currentAuthTask = null;
            _currentAuthContext = null;
        }

        Interlocked.Exchange(ref _authUnavailableUntil, 0);
        CancelAuthentication(cancellation);
        AuthenticationChanged?.Invoke();
        AuthStateChanged?.Invoke();
    }

    private static string SessionStorePath => Path.Combine(Paths.Config, "RoReviewSessions.dat");

    private static Dictionary<long, StoredSession> ReadSessionStoreLocked()
    {
        const string LOG_IDENT = "RoReviewService::ReadSessionStoreLocked";

        try
        {
            if (!File.Exists(SessionStorePath))
                return new();
            byte[] bytes = File.ReadAllBytes(SessionStorePath);
            if (OperatingSystem.IsWindows())
                bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<long, StoredSession>>(bytes) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not read the saved sign in: " + ex.GetType().Name);
            return new();
        }
    }

    private static void WriteSessionStoreLocked(Dictionary<long, StoredSession> store)
    {
        const string LOG_IDENT = "RoReviewService::WriteSessionStoreLocked";

        try
        {
            if (store.Count == 0)
            {
                if (File.Exists(SessionStorePath))
                    File.Delete(SessionStorePath);
                return;
            }
            Directory.CreateDirectory(Paths.Config);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(store);
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllBytes(SessionStorePath, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
                return;
            }
            using (
                FileStream stream = new(
                    SessionStorePath,
                    new FileStreamOptions
                    {
                        Mode = FileMode.Create,
                        Access = FileAccess.Write,
                        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    }
                )
            )
            {
                stream.Write(plain);
            }
            File.SetUnixFileMode(SessionStorePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not save the sign in: " + ex.GetType().Name);
        }
    }

    private static StoredSession? LoadStoredSession(long userId)
    {
        lock (_sessionStoreGate)
        {
            return ReadSessionStoreLocked().TryGetValue(userId, out StoredSession? stored) && !string.IsNullOrWhiteSpace(stored.Token)
                ? stored
                : null;
        }
    }

    private static void SaveStoredSession(long userId, string token, string? username)
    {
        lock (_sessionStoreGate)
        {
            Dictionary<long, StoredSession> store = ReadSessionStoreLocked();
            store[userId] = new StoredSession { Token = token, Username = username };
            WriteSessionStoreLocked(store);
        }
    }

    private static void ForgetStoredSession(long userId)
    {
        lock (_sessionStoreGate)
        {
            Dictionary<long, StoredSession> store = ReadSessionStoreLocked();
            if (store.Remove(userId))
                WriteSessionStoreLocked(store);
        }
    }

    private static async Task<JsonDocument?> LookupAsync(HttpMethod method, string url, string? body, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::LookupAsync";

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(LookupTimeout);
        try
        {
            using HttpRequestMessage req = new(method, url);
            if (body != null)
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage res = await RobloxClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (res.IsSuccessStatusCode)
                return JsonDocument.Parse(await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, timeout.Token).ConfigureAwait(false));
            App.Logger.WriteWarning(LOG_IDENT, "Roblox lookup returned " + (int)res.StatusCode);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Roblox lookup failed: " + ex.Message);
        }
        return null;
    }

    private static async Task CacheAvatarsAsync(IEnumerable<long> userIds, CancellationToken ct)
    {
        foreach (long[] ids in userIds.Where(static id => id > 0 && !_avatarCache.ContainsKey(id)).Distinct().Chunk(MaxLookupIds))
        {
            using JsonDocument? doc = await LookupAsync(HttpMethod.Get, RobloxAvatarUrl + string.Join(",", ids), null, ct).ConfigureAwait(false);
            if (doc == null)
                return;
            foreach (JsonElement item in ReadList(doc.RootElement, "data"))
            {
                if (ReadNumber(item, "targetId") is > 0 and long id && ReadText(item, "imageUrl") is var url && (url.Length > 0 || ReadText(item, "state") == "Blocked"))
                    CacheUser(_avatarCache, id, url);
            }
        }
    }

    private static async Task CacheNamesAsync(IEnumerable<long> userIds, CancellationToken ct)
    {
        foreach (long[] ids in userIds.Where(static id => id > 0 && !_nameCache.ContainsKey(id)).Distinct().Chunk(MaxLookupIds))
        {
            string body = JsonSerializer.Serialize(new Dictionary<string, object> { ["userIds"] = ids, ["excludeBannedUsers"] = false });
            using JsonDocument? doc = await LookupAsync(HttpMethod.Post, RobloxUsersUrl, body, ct).ConfigureAwait(false);
            if (doc == null)
                return;
            foreach (JsonElement item in ReadList(doc.RootElement, "data"))
            {
                if (ReadNumber(item, "id") is > 0 and long id && ReadText(item, "name") is { Length: > 0 } name)
                    CacheUser(_nameCache, id, ProfanityFilter.Clean(name));
            }
        }
    }

    public static bool IsCurrent(RoReviewData data) =>
        data.Revision == RevisionOf(data.PlaceId) && (data.SessionGeneration is not long generation || IsSessionGenerationCurrent(generation));

    private static long RevisionOf(long placeId) => _revisions.GetValueOrDefault(placeId);

    public static RoReviewData? GetRecent(long placeId) =>
        _recent.TryGetValue(placeId, out (RoReviewData Data, DateTime At) recent) && recent.Data.Revision == RevisionOf(placeId) ? recent.Data : null;

    public static async Task PrefetchAsync(long placeId)
    {
        if (GetRecent(placeId) != null && DateTime.UtcNow - _recent.GetValueOrDefault(placeId).At < PrefetchFreshFor)
            return;
        await FetchReviewsAsync(placeId, CancellationToken.None).ConfigureAwait(false);
    }

    private static void Remember(RoReviewData data)
    {
        if (_recent.Count >= MaxRecentPlaces && !_recent.ContainsKey(data.PlaceId))
            _recent.Clear();
        _recent[data.PlaceId] = (data, DateTime.UtcNow);
    }

    private static void Publish(RoReviewData data)
    {
        if (!IsCurrent(data))
            return;
        Remember(data);
        ReviewsUpdated?.Invoke(data);
    }

    public static async Task<RoReviewData?> FetchReviewsAsync(long placeId, CancellationToken ct)
    {
        if (placeId <= 0)
            return null;
        try
        {
            return await SharedFetch(placeId).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public static async Task<RoReviewData?> FetchPublicReviewsAsync(long placeId, CancellationToken ct)
    {
        if (placeId <= 0)
            return null;
        try
        {
            return await FetchCoreAsync(placeId, false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static Task<RoReviewData?> SharedFetch(long placeId)
    {
        TaskCompletionSource<RoReviewData?> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<RoReviewData?> existing = _inFlightFetches.GetOrAdd(placeId, gate.Task);
        if (!ReferenceEquals(existing, gate.Task))
            return existing;
        _ = RunSharedFetchAsync(placeId, gate);
        return gate.Task;
    }

    private static async Task RunSharedFetchAsync(long placeId, TaskCompletionSource<RoReviewData?> gate)
    {
        RoReviewData? result = null;
        try
        {
            for (int attempt = 0; attempt < MaxFetchAttempts && result == null; attempt++)
            {
                long generation = SessionGeneration;
                long revision = RevisionOf(placeId);
                result = await FetchCoreAsync(placeId, true, CancellationToken.None).ConfigureAwait(false);
                if (SessionGeneration == generation && RevisionOf(placeId) == revision)
                    break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _inFlightFetches.TryRemove(new KeyValuePair<long, Task<RoReviewData?>>(placeId, gate.Task));
            gate.TrySetResult(result);
        }
    }

    private static async Task<RoReviewData?> FetchCoreAsync(long placeId, bool signedIn, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::FetchCoreAsync";

        if (signedIn ? InCooldown(ref _cooldownUntilTicks) : InCooldown(ref _backgroundCooldownUntilTicks))
            return null;

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FetchTimeout);
        try
        {
            SessionSnapshot? session = signedIn ? await ValidateSessionAsync(timeout.Token).ConfigureAwait(false) : null;
            long? generation = signedIn ? session?.Generation ?? SessionGeneration : null;
            long revision = RevisionOf(placeId);
            string url = ReviewUrl(placeId);

            string? json = await GetReviewJsonAsync(url, session, placeId, signedIn, timeout.Token).ConfigureAwait(false);
            if (json == null && session != null && !IsCurrentSession(session))
            {
                session = null;
                generation = SessionGeneration;
                json = await GetReviewJsonAsync(url, null, placeId, signedIn, timeout.Token).ConfigureAwait(false);
            }
            if (json == null)
                return null;

            RoReviewData data = await ParseReviewsAsync(json, placeId, session?.UserId ?? SessionUserId, revision, generation, timeout.Token).ConfigureAwait(false);
            if (!IsCurrent(data))
                return null;
            if (signedIn)
                Publish(data);
            return data;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Review fetch timed out for place " + placeId.ToString(CultureInfo.InvariantCulture));
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Review fetch failed: " + ex.Message);
            return null;
        }
    }

    private static async Task<string?> GetReviewJsonAsync(string url, SessionSnapshot? session, long placeId, bool signedIn, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::GetReviewJsonAsync";

        using HttpRequestMessage req = new(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
        if (session != null)
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + session.Token);

        using HttpResponseMessage res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (res.IsSuccessStatusCode)
        {
            Interlocked.Exchange(ref _rateLimitStrikes, 0);
            return await Utility.Http.ReadStringBoundedAsync(res.Content, MaxReviewBytes, ct).ConfigureAwait(false);
        }

        if (session != null && res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            App.Logger.WriteWarning(LOG_IDENT, "RoReview rejected the saved sign in, signing out");
            ClearSessionIfCurrent(session, true, true);
            return null;
        }
        if (signedIn ? NoteRateLimit(res, ref _cooldownUntilTicks) : NoteRateLimit(res, ref _backgroundCooldownUntilTicks))
            return null;
        App.Logger.WriteLine(LOG_IDENT, "Review fetch returned " + (int)res.StatusCode + " for place " + placeId.ToString(CultureInfo.InvariantCulture));
        return null;
    }

    private static async Task<RoReviewData> ParseReviewsAsync(string json, long placeId, long viewerId, long revision, long? generation, CancellationToken ct)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        RoReviewRating rating = new(placeId);
        LoadRating(rating, doc.RootElement, "profile_score", "profile_rating", viewerId);
        List<RoReviewEntry> reviews = new();
        foreach (JsonElement item in ReadList(doc.RootElement, "reviews"))
        {
            if (ParseReview(item, placeId, viewerId) is { } entry)
                reviews.Add(entry);
        }
        reviews.Sort(static (a, b) => b.UnixTime.CompareTo(a.UnixTime));

        await CacheNamesAsync(reviews.SelectMany(static entry => MentionPattern.Matches(entry.Content)).Select(ReadMention), ct).ConfigureAwait(false);
        foreach (RoReviewEntry entry in reviews)
        {
            ShowMentions(entry);
            entry.AvatarUrl = GetCachedAvatar(entry.AuthorId);
        }
        RoReviewData data = new() { Rating = rating, Reviews = reviews, Revision = revision, SessionGeneration = generation };
        if (generation != null && GetRecent(placeId) == null)
            Publish(data);
        await CacheAvatarsAsync(reviews.Select(static entry => entry.AuthorId).Append(viewerId), ct).ConfigureAwait(false);
        foreach (RoReviewEntry entry in reviews)
            entry.AvatarUrl = GetCachedAvatar(entry.AuthorId);
        return data;
    }

    private static RoReviewEntry? ParseReview(JsonElement item, long placeId, long viewerId)
    {
        string content = ProfanityFilter.Clean(WebUtility.HtmlDecode(ReadText(item, "content")).Trim());
        if (content.Length == 0)
            return null;

        JsonElement author = ReadObject(item, "from");
        long authorId = ReadNumber(author, "id");
        string authorName = ReadText(author, "name");
        if (authorId <= 0)
        {
            author = ReadObject(item, "author");
            authorId = ReadNumber(author, "roblox_id");
            if (authorName.Length == 0)
                authorName = ReadText(author, "roblox_username");
        }
        authorName = ProfanityFilter.Clean(authorName.Length > 0 ? authorName : authorId.ToString(CultureInfo.InvariantCulture));
        if (authorId > 0)
            CacheUser(_nameCache, authorId, authorName);

        string id = ReadText(item, "id");
        if (id.Length == 0)
            id = ReadText(item, "_id");
        if (id.Length == 0)
            id = "anon_" + authorId.ToString(CultureInfo.InvariantCulture) + "_" + content.GetHashCode(StringComparison.Ordinal).ToString(CultureInfo.InvariantCulture);

        RoReviewEntry entry = new(placeId, id, authorId)
        {
            AuthorName = authorName,
            Content = content,
            IsEdited = item.TryGetProperty("edited", out JsonElement edited) && edited.ValueKind == JsonValueKind.True,
            UnixTime = ReadTime(item),
        };
        LoadRating(entry.Rating, item, "score", "rating", viewerId);
        entry.SetViewer(SessionUserId);
        return entry;
    }

    private static long ReadTime(JsonElement item)
    {
        long seconds = ReadNumber(item, "time");
        if (seconds > 1_000_000_000_000)
            seconds /= 1000;
        if (
            seconds <= 0
            && DateTimeOffset.TryParse(
                ReadText(item, "created_at"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset created
            )
        )
            seconds = created.ToUnixTimeSeconds();
        return seconds is > 0 and < MaxUnixTime ? seconds : 0;
    }

    private static void LoadRating(RoReviewRating rating, JsonElement source, string scoreName, string votersName, long viewerId)
    {
        JsonElement score = ReadObject(source, scoreName);
        JsonElement voters = ReadObject(source, votersName);
        List<long> up = ReadList(voters, "up").Select(ReadNumber).ToList();
        List<long> down = ReadList(voters, "down").Select(ReadNumber).ToList();
        bool? vote = viewerId <= 0 ? null : up.Contains(viewerId) ? true : down.Contains(viewerId) ? false : null;
        rating.Load(ReadCount(score, "up", up.Count), ReadCount(score, "down", down.Count), vote, viewerId);
    }

    private static int ReadCount(JsonElement score, string name, int voters) =>
        ReadNumber(score, name) is > 0 and long count ? (int)Math.Min(count, int.MaxValue) : voters;

    private static JsonElement ReadObject(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object ? value : default;

    private static IEnumerable<JsonElement> ReadList(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static string ReadText(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long ReadNumber(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) ? ReadNumber(value) : 0;

    private static long ReadNumber(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out long number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) => parsed,
            _ => 0,
        };

    private static long ReadMention(Match mention) => long.Parse(mention.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    private static void ShowMentions(RoReviewEntry entry)
    {
        Dictionary<string, long> shown = new(StringComparer.OrdinalIgnoreCase);
        entry.Content = MentionPattern.Replace(
            entry.Content,
            mention =>
            {
                long id = ReadMention(mention);
                return _nameCache.TryGetValue(id, out string? name) && (shown.TryAdd(name, id) || shown[name] == id) ? "@" + name : mention.Value;
            }
        );
        if (shown.Count > 0)
            entry.Mentions = shown;
    }

    private static string StoreMentions(string content, IReadOnlyDictionary<string, long>? mentions)
    {
        if (mentions == null)
            return content;
        foreach ((string name, long id) in mentions.OrderByDescending(static mention => mention.Key.Length))
        {
            content = Regex.Replace(
                content,
                "@" + Regex.Escape(name) + "(?![\\p{L}\\p{N}_])",
                "@<" + id.ToString(CultureInfo.InvariantCulture) + ">",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            );
        }
        return content;
    }

    public static string NormalizeReviewContent(string content) => ProfanityFilter.Clean(content.ReplaceLineEndings("\n").Trim()).Trim();

    public static bool IsValidReviewContent(string content) => ReviewLength(content) is > 0 and <= MaxReviewLength;

    public static string FormatLength(string content) => string.Format(Locale.CurrentCulture, "{0:N0} / {1:N0}", ReviewLength(content), MaxReviewLength);

    private static int ReviewLength(string content) => content.ReplaceLineEndings("\n").Trim().Length;

    public static bool IsServerReviewId(string reviewId) =>
        !string.IsNullOrWhiteSpace(reviewId)
        && !reviewId.StartsWith("temp_", StringComparison.Ordinal)
        && !reviewId.StartsWith("anon_", StringComparison.Ordinal);

    private static string ReviewUrl(long placeId, string? reviewId = null, string action = "") =>
        ApiBase
        + "/api/roblox/reviews/"
        + placeId.ToString(CultureInfo.InvariantCulture)
        + (reviewId == null ? string.Empty : "/" + Uri.EscapeDataString(reviewId))
        + action
        + "?game=true";

    public static Task<RoReviewResult> VoteAsync(long placeId, string? reviewId, bool up) =>
        MutateAsync(HttpMethod.Post, placeId, ReviewUrl(placeId, reviewId, "/rate"), "vote", up ? "up" : "down", SessionUserId);

    public static Task<RoReviewResult> SubmitReviewAsync(long placeId, string content) =>
        MutateAsync(HttpMethod.Post, placeId, ReviewUrl(placeId), "content", NormalizeReviewContent(content), SessionUserId);

    public static async Task<RoReviewResult> EditReviewAsync(RoReviewEntry review, string content)
    {
        RoReviewResult result = await MutateAsync(
                HttpMethod.Put,
                review.PlaceId,
                ReviewUrl(review.PlaceId, review.Id),
                "content",
                StoreMentions(content, review.Mentions),
                review.AuthorId
            )
            .ConfigureAwait(false);
        if (result.Ok)
            RaiseReviewChanged(review, content);
        return result;
    }

    public static async Task<RoReviewResult> DeleteReviewAsync(RoReviewEntry review)
    {
        RoReviewResult result = await MutateAsync(HttpMethod.Delete, review.PlaceId, ReviewUrl(review.PlaceId, review.Id), null, null, review.AuthorId)
            .ConfigureAwait(false);
        if (result.Ok)
            RaiseReviewChanged(review, null);
        return result;
    }

    private static void RaiseReviewChanged(RoReviewEntry review, string? content)
    {
        RoReviewCommunityFeed.StoreChange(review, content);
        ReviewChanged?.Invoke(review, content);
    }

    private static string? ReadServerError(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out JsonElement error) || error.ValueKind != JsonValueKind.True)
                return null;
            string reason = string.Join(' ', ReadText(root, "reason").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return reason.Length > MaxReasonLength ? reason[..MaxReasonLength] : reason;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsSessionRejection(string? reason) =>
        reason != null
        && (
            reason.Contains("Invalid JWT", StringComparison.OrdinalIgnoreCase)
            || reason.Contains("Validation Required", StringComparison.OrdinalIgnoreCase)
        );

    private static async Task<RoReviewResult> MutateAsync(HttpMethod method, long placeId, string url, string? field, string? value, long userId)
    {
        const string LOG_IDENT = "RoReviewService::MutateAsync";

        try
        {
            for (bool retried = false; ; retried = true)
            {
                MutationContext context = CaptureMutationContext();
                RoReviewResult ready = await EnsureSignedInAsync(context).ConfigureAwait(false);
                if (!ready.Ok)
                    return ready;
                SessionSnapshot? session = await ValidateSessionAsync(CancellationToken.None, true).ConfigureAwait(false);
                if (session == null || !IsMutationContextCurrent(context, session) || (userId > 0 && session.UserId != userId))
                {
                    App.Logger.WriteWarning(LOG_IDENT, method + " skipped because the RoReview session could not be confirmed");
                    return RoReviewResult.Failed();
                }
                userId = session.UserId;

                using HttpRequestMessage req = new(method, url);
                if (field != null)
                    req.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string?> { [field] = value }), Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + session.Token);
                req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
                using HttpResponseMessage res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                string? reason = ReadServerError(await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, CancellationToken.None).ConfigureAwait(false));
                if (res.IsSuccessStatusCode && reason == null)
                    return RoReviewResult.Success;

                App.Logger.WriteLine(LOG_IDENT, method + " returned " + (int)res.StatusCode + ": " + (string.IsNullOrEmpty(reason) ? "no reason" : reason));
                bool expired = res.StatusCode == HttpStatusCode.Unauthorized || IsSessionRejection(reason);
                if (expired)
                    ClearSessionIfCurrent(session, true, true);
                if (!expired || retried)
                    return RoReviewResult.Failed(reason);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, method + " failed: " + ex.Message);
            return RoReviewResult.Failed();
        }
        finally
        {
            _revisions.AddOrUpdate(placeId, 1, static (_, revision) => revision + 1);
            RoReviewCommunityFeed.MarkStale(placeId);
        }
    }

    public static Task<RoReviewResult> EnsureSignedInAsync() => EnsureSignedInAsync(CaptureMutationContext());

    private static async Task<RoReviewResult> EnsureSignedInAsync(MutationContext context)
    {
        if (IsAuthenticated)
            return RoReviewResult.Success;
        string? cookie = await Task.Run(() => RobloxCookie.Get()).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
            return RoReviewResult.NeedsAccount;
        return await AuthenticateAsync(context).ConfigureAwait(false) ? RoReviewResult.Success : RoReviewResult.Failed();
    }

    public static async Task<bool> TrySilentSignInAsync()
    {
        if (IsAuthenticated)
            return true;
        MutationContext context = CaptureMutationContext();
        if (Interlocked.Read(ref _silentSignInFailedIdentity) == context.IdentityGeneration)
            return false;
        string? cookie = await Task.Run(() => RobloxCookie.Get()).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
            return false;
        bool ok = await AuthenticateAsync(context, false).ConfigureAwait(false);
        if (!ok && IsMutationContextCurrent(context))
            Interlocked.Exchange(ref _silentSignInFailedIdentity, context.IdentityGeneration);
        return ok;
    }

    private static Task<bool> AuthenticateAsync(MutationContext expectedContext, bool allowBrowser = true)
    {
        const string LOG_IDENT = "RoReviewService::AuthenticateAsync";

        if (!IsMutationContextCurrent(expectedContext))
        {
            App.Logger.WriteWarning(LOG_IDENT, "Sign in skipped because the account changed");
            return Task.FromResult(false);
        }
        if (Environment.TickCount64 < Interlocked.Read(ref _authUnavailableUntil))
        {
            App.Logger.WriteWarning(LOG_IDENT, "Sign in is paused after a recent failure");
            return Task.FromResult(false);
        }

        Task<bool> authenticationTask;
        lock (_authLockObj)
        {
            if (_currentAuthTask != null && !_currentAuthTask.IsCompleted)
            {
                authenticationTask = _currentAuthTask;
                if (_currentAuthContext != null && IsSameMutationIdentity(expectedContext, _currentAuthContext) && (_currentAuthAllowsBrowser || !allowBrowser))
                    return CompleteAuthenticationAsync(authenticationTask, expectedContext);
                return AuthenticateAfterCurrentAsync(authenticationTask, expectedContext, allowBrowser);
            }

            CancellationTokenSource cancellation = new();
            cancellation.CancelAfter(AuthTimeout);
            long generation = _sessionGeneration;
            _currentAuthCancellation = cancellation;
            _currentAuthContext = expectedContext;
            _currentAuthAllowsBrowser = allowBrowser;
            _currentAuthTask = Task.Run(() => RunAuthenticationAsync(generation, expectedContext, cancellation, allowBrowser));
            authenticationTask = _currentAuthTask;
        }

        AuthStateChanged?.Invoke();
        return CompleteAuthenticationAsync(authenticationTask, expectedContext);
    }

    private static async Task<bool> CompleteAuthenticationAsync(Task<bool> authenticationTask, MutationContext context)
    {
        if (!await authenticationTask.ConfigureAwait(false) || !IsMutationContextCurrent(context))
            return false;
        SessionSnapshot? session = CaptureSession();
        return session != null && IsCurrentSession(session) && IsMutationContextCurrent(context, session);
    }

    private static async Task<bool> AuthenticateAfterCurrentAsync(Task<bool> authenticationTask, MutationContext context, bool allowBrowser)
    {
        await authenticationTask.ConfigureAwait(false);
        if (!IsMutationContextCurrent(context))
            return false;
        if (IsAuthenticated)
            return await CompleteAuthenticationAsync(Task.FromResult(true), context).ConfigureAwait(false);
        if (allowBrowser)
            Interlocked.Exchange(ref _authUnavailableUntil, 0);
        return await AuthenticateAsync(context, allowBrowser).ConfigureAwait(false);
    }

    private static async Task<bool> RunAuthenticationAsync(long generation, MutationContext context, CancellationTokenSource cancellation, bool allowBrowser)
    {
        const string LOG_IDENT = "RoReviewService::RunAuthenticationAsync";

        CancellationToken ct = cancellation.Token;
        try
        {
            if (!IsMutationContextCurrent(context))
                return false;
            if (CaptureSession() != null)
                return await ValidateSessionAsync(ct, true).ConfigureAwait(false) != null;
            if (await TryRestoreSessionAsync(true, ct).ConfigureAwait(false) != null)
                return true;
            if (!IsSessionGenerationCurrent(generation) || !IsMutationContextCurrent(context))
                return false;

            bool authenticated = await DoAuthenticateAsync(generation, context, allowBrowser, ct).ConfigureAwait(false);
            if (!authenticated && allowBrowser && !ct.IsCancellationRequested)
            {
                long until = Environment.TickCount64 + AuthFailureCooldownMs;
                if (until > Interlocked.Read(ref _authUnavailableUntil))
                    Interlocked.Exchange(ref _authUnavailableUntil, until);
            }
            return authenticated;
        }
        catch (OperationCanceledException)
        {
            App.Logger.WriteWarning(LOG_IDENT, ct.IsCancellationRequested ? "Sign in was cancelled or ran out of time" : "Sign in timed out");
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Sign in failed: " + ex.Message);
            return false;
        }
        finally
        {
            lock (_authLockObj)
            {
                if (ReferenceEquals(_currentAuthCancellation, cancellation))
                {
                    _currentAuthCancellation = null;
                    _currentAuthTask = null;
                    _currentAuthContext = null;
                }
            }
            cancellation.Dispose();
            _ = Task.Run(RaiseAuthStateChanged);
        }
    }

    private static void RaiseAuthStateChanged() => AuthStateChanged?.Invoke();

    private static async Task<bool> DoAuthenticateAsync(long generation, MutationContext context, bool allowBrowser, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::DoAuthenticateAsync";

        string? cookie = RobloxCookie.Get();
        if (string.IsNullOrEmpty(cookie))
        {
            App.Logger.WriteLine(LOG_IDENT, "No Roblox account is signed in");
            return false;
        }

        RobloxAccount? account = await RobloxCookie.GetAccountAsync(cookie, ct).ConfigureAwait(false);
        if (account == null || account.UserId <= 0 || (context.UserId > 0 && account.UserId != context.UserId))
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not resolve the signed in Roblox account");
            return false;
        }

        OAuthChallenge? challenge = await StartOAuthChallengeAsync(ct).ConfigureAwait(false);
        if (challenge == null || !IsSessionGenerationCurrent(generation) || !IsMutationContextCurrent(context))
            return false;

        bool authorized = await AuthorizeWithAccountAsync(challenge, account.UserId, ct).ConfigureAwait(false);
        if (!authorized && !allowBrowser)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Automatic sign in could not approve RoReview for this account");
            return false;
        }
        if (!authorized)
        {
            App.Logger.WriteLine(LOG_IDENT, "Opening the RoReview approval page in the browser");
            Utilities.OpenWebLink(challenge.AuthUrl.AbsoluteUri);
        }

        TimeSpan window = authorized ? HeadlessApprovalWindow : BrowserApprovalWindow;
        DateTime deadline = DateTime.UtcNow + window;
        bool loggedPollFailure = false;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
            if (!IsSessionGenerationCurrent(generation) || !IsMutationContextCurrent(context))
            {
                App.Logger.WriteLine(LOG_IDENT, "Sign in stopped because the account changed");
                return false;
            }

            using HttpRequestMessage statusReq = new(HttpMethod.Get, ApiBase + "/api/roblox/oauth/status/" + Uri.EscapeDataString(challenge.SessionId));
            statusReq.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage statusRes = await Client.SendAsync(statusReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!statusRes.IsSuccessStatusCode)
            {
                if (!loggedPollFailure)
                    App.Logger.WriteLine(LOG_IDENT, "Sign in status returned " + (int)statusRes.StatusCode + ", still waiting");
                loggedPollFailure = true;
                continue;
            }

            string statusJson = await Utility.Http.ReadStringBoundedAsync(statusRes.Content, MaxResponseBytes, ct).ConfigureAwait(false);
            using JsonDocument statusDoc = JsonDocument.Parse(statusJson);
            JsonElement sRoot = statusDoc.RootElement;
            string status = sRoot.TryGetProperty("status", out JsonElement stEl) && stEl.ValueKind == JsonValueKind.String ? stEl.GetString() ?? string.Empty : string.Empty;
            if (string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase))
            {
                App.Logger.WriteLine(LOG_IDENT, "The RoReview sign in request expired");
                return false;
            }
            if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                continue;

            string? token = sRoot.TryGetProperty("session_token", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
            long userId = ReadNumber(sRoot, "user_id");
            if (string.IsNullOrWhiteSpace(token) || userId <= 0)
            {
                App.Logger.WriteWarning(LOG_IDENT, "RoReview approved the sign in without a session");
                return false;
            }
            if (userId != account.UserId)
            {
                App.Logger.WriteWarning(LOG_IDENT, "RoReview was approved for a different Roblox account than the one signed in to Voidstrap");
                return false;
            }

            string? username = sRoot.TryGetProperty("username", out JsonElement unEl) && unEl.ValueKind == JsonValueKind.String ? unEl.GetString() : null;
            string authenticatedUsername = string.IsNullOrWhiteSpace(username) ? account.Username : username;
            lock (_authLockObj)
            {
                if (_sessionGeneration != generation || _identityGeneration != context.IdentityGeneration || ct.IsCancellationRequested)
                    return false;
                _sessionToken = token;
                _sessionUserId = userId;
                _sessionUsername = authenticatedUsername;
                _sessionValidatedAt = DateTimeOffset.UtcNow;
                _sessionGeneration++;
            }

            SaveStoredSession(userId, token, authenticatedUsername);
            App.Logger.WriteLine(LOG_IDENT, "Signed in to RoReview with the signed in account");
            AuthenticationChanged?.Invoke();
            return true;
        }

        App.Logger.WriteWarning(LOG_IDENT, authorized ? "RoReview did not confirm the sign in in time" : "The RoReview approval was not completed in the browser in time");
        return false;
    }

    private static async Task<OAuthChallenge?> StartOAuthChallengeAsync(CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::StartOAuthChallengeAsync";

        using HttpRequestMessage req = new(HttpMethod.Post, ApiBase + "/api/roblox/oauth/challenge");
        req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
        using HttpResponseMessage res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            if ((int)res.StatusCode >= 500)
                Interlocked.Exchange(ref _authUnavailableUntil, Environment.TickCount64 + AuthOutageCooldownMs);
            App.Logger.WriteWarning(LOG_IDENT, "Sign in challenge returned " + (int)res.StatusCode);
            return null;
        }

        string json = await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        string sessionId = root.TryGetProperty("session_id", out JsonElement sid) && sid.ValueKind == JsonValueKind.String ? sid.GetString() ?? string.Empty : string.Empty;
        string authUrl = root.TryGetProperty("auth_url", out JsonElement au) && au.ValueKind == JsonValueKind.String ? au.GetString() ?? string.Empty : string.Empty;
        if (
            sessionId.Length == 0
            || !Uri.TryCreate(authUrl, UriKind.Absolute, out Uri? authUri)
            || authUri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(authUri.Host, "authorize.roblox.com", StringComparison.OrdinalIgnoreCase)
        )
        {
            App.Logger.WriteWarning(LOG_IDENT, "Sign in challenge did not return a Roblox authorization link");
            return null;
        }
        return new OAuthChallenge(sessionId, authUri);
    }

    private static bool IsApiUrl(string? url, out Uri? uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, ApiHost, StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> AuthorizeWithAccountAsync(OAuthChallenge challenge, long userId, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::AuthorizeWithAccountAsync";

        NameValueCollection query = HttpUtility.ParseQueryString(challenge.AuthUrl.Query);
        string? clientId = query["client_id"];
        string? redirectUri = query["redirect_uri"];
        if (string.IsNullOrWhiteSpace(clientId) || !IsApiUrl(redirectUri, out _))
        {
            App.Logger.WriteWarning(LOG_IDENT, "The authorization link is missing its app details");
            return false;
        }
        string[] scopes = (query["scope"] ?? "openid profile").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Dictionary<string, object> body = new()
        {
            ["clientId"] = clientId,
            ["responseTypes"] = new[] { "Code" },
            ["redirectUri"] = redirectUri!,
            ["scopes"] = scopes.Select(static scope => new Dictionary<string, object> { ["scopeType"] = scope, ["operations"] = new[] { "read" } }).ToArray(),
            ["resourceInfos"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["owner"] = new Dictionary<string, string> { ["id"] = userId.ToString(CultureInfo.InvariantCulture), ["type"] = "User" },
                    ["resources"] = new Dictionary<string, object>(),
                },
            },
            ["state"] = challenge.SessionId,
        };

        RobloxAuthedResult result = await RobloxAuthedClient.PostJsonAsync(RobloxAuthorizeUrl, JsonSerializer.Serialize(body), ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Roblox did not authorize RoReview automatically, status " + result.HttpStatus);
            return false;
        }

        string? location = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(result.Body);
            if (doc.RootElement.TryGetProperty("location", out JsonElement loc) && loc.ValueKind == JsonValueKind.String)
                location = loc.GetString();
        }
        catch (JsonException) { }

        if (!IsApiUrl(location, out Uri? callback) || callback == null)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Roblox returned no RoReview callback");
            return false;
        }
        if (string.IsNullOrEmpty(HttpUtility.ParseQueryString(callback.Query)["state"]))
            callback = new Uri(callback.AbsoluteUri + (callback.Query.Length > 0 ? "&" : "?") + "state=" + Uri.EscapeDataString(challenge.SessionId));

        using HttpRequestMessage req = new(HttpMethod.Get, callback);
        req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
        using HttpResponseMessage res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if ((int)res.StatusCode >= 400)
        {
            App.Logger.WriteLine(LOG_IDENT, "The RoReview callback returned " + (int)res.StatusCode);
            return false;
        }
        return true;
    }
}
