using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Security.Cryptography;
using System.Web;

namespace Voidstrap.Integrations;

public enum RoReviewSignIn
{
    SignedIn,
    NoAccount,
    Failed,
}

public static class RoReviewService
{
    private const string ApiHost = "hermivore.cat";
    private const string ApiBase = "https://" + ApiHost;
    private const string RobloxAuthorizeUrl = "https://apis.roblox.com/oauth/v1/authorizations";
    private const int MaxResponseBytes = 512 * 1024;
    private const int MaxAvatarCacheEntries = 4000;
    private const int AuthOutageCooldownMs = 60000;
    private const int AuthFailureCooldownMs = 10000;

    private static readonly TimeSpan AuthTimeout = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan HeadlessApprovalWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BrowserApprovalWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);

    private static readonly HttpClient Client = VpnHttpClient.Create(
        TimeSpan.FromSeconds(12),
        handler =>
        {
            handler.UseCookies = false;
            handler.AllowAutoRedirect = false;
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
    private static readonly ConcurrentDictionary<long, Task<ReviewData?>> _inFlightFetches = new();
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

    public sealed class MutationContext
    {
        internal readonly long _identityGeneration;
        internal readonly long _userId;

        internal MutationContext(long identityGeneration, long userId)
        {
            _identityGeneration = identityGeneration;
            _userId = userId;
        }
    }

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
        App.Logger.WriteLine(LOG_IDENT, "Rate limited, cooling down for " + (int)wait.TotalSeconds + " seconds");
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
    public static event Action<long, ReviewData>? ReviewsUpdated;

    public sealed class ReviewData
    {
        public int UpCount { get; init; }
        public int DownCount { get; init; }
        public int ReviewCount { get; init; }
        public string? UserVote { get; init; }
        public long SessionUserId { get; init; }
        public string? SessionUsername { get; init; }
        public long SessionGeneration { get; init; }
        public List<ReviewEntry> Reviews { get; init; } = new();
    }

    public sealed class ReviewEntry : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        private string _id = string.Empty;
        private long _authorId;
        private string _authorName = string.Empty;
        private string _avatarUrl = string.Empty;
        private string _content = string.Empty;
        private string _createdAt = string.Empty;
        private int _upCount;
        private int _downCount;
        private string? _userVote;
        private string _ratingText = string.Empty;
        private bool _canDelete;

        public string Id
        {
            get => _id;
            set
            {
                _id = value;
                OnPropertyChanged(nameof(Id));
            }
        }
        public long AuthorId
        {
            get => _authorId;
            set
            {
                _authorId = value;
                OnPropertyChanged(nameof(AuthorId));
            }
        }
        public string AuthorName
        {
            get => _authorName;
            set
            {
                _authorName = value;
                OnPropertyChanged(nameof(AuthorName));
            }
        }
        public string? AvatarUrl
        {
            get => string.IsNullOrEmpty(_avatarUrl) ? null : _avatarUrl;
            set
            {
                _avatarUrl = value ?? string.Empty;
                OnPropertyChanged(nameof(AvatarUrl));
            }
        }
        public string Content
        {
            get => _content;
            set
            {
                _content = value;
                OnPropertyChanged(nameof(Content));
            }
        }
        public string CreatedAt
        {
            get => _createdAt;
            set
            {
                _createdAt = value;
                OnPropertyChanged(nameof(CreatedAt));
            }
        }
        public int UpCount
        {
            get => _upCount;
            set
            {
                _upCount = value;
                OnPropertyChanged(nameof(UpCount));
            }
        }
        public int DownCount
        {
            get => _downCount;
            set
            {
                _downCount = value;
                OnPropertyChanged(nameof(DownCount));
            }
        }
        public string? UserVote
        {
            get => _userVote;
            set
            {
                _userVote = value;
                OnPropertyChanged(nameof(UserVote));
                OnPropertyChanged(nameof(IsUpVoted));
                OnPropertyChanged(nameof(IsDownVoted));
                OnPropertyChanged(nameof(UpAppearance));
                OnPropertyChanged(nameof(DownAppearance));
            }
        }
        public string RatingText
        {
            get => _ratingText;
            set
            {
                _ratingText = value;
                OnPropertyChanged(nameof(RatingText));
            }
        }
        public bool CanDelete
        {
            get => _canDelete;
            set
            {
                _canDelete = value;
                OnPropertyChanged(nameof(CanDelete));
            }
        }
        public long UnixTime { get; set; }

        public bool IsUpVoted => string.Equals(UserVote, "up", StringComparison.OrdinalIgnoreCase);
        public bool IsDownVoted => string.Equals(UserVote, "down", StringComparison.OrdinalIgnoreCase);

        public Wpf.Ui.Common.ControlAppearance UpAppearance =>
            IsUpVoted ? Wpf.Ui.Common.ControlAppearance.Secondary : Wpf.Ui.Common.ControlAppearance.Transparent;

        public Wpf.Ui.Common.ControlAppearance DownAppearance =>
            IsDownVoted ? Wpf.Ui.Common.ControlAppearance.Secondary : Wpf.Ui.Common.ControlAppearance.Transparent;

        public ReviewEntry Clone()
        {
            ReviewEntry copy = new()
            {
                Id = Id,
                AuthorId = AuthorId,
                AuthorName = AuthorName,
                AvatarUrl = AvatarUrl,
                Content = Content,
                CreatedAt = CreatedAt,
                UnixTime = UnixTime,
                UpCount = UpCount,
                DownCount = DownCount,
                UserVote = UserVote,
                CanDelete = CanDelete,
            };
            copy.RefreshRating();
            return copy;
        }

        public void RefreshRating()
        {
            int total = UpCount + DownCount;
            if (total == 0)
            {
                RatingText = Strings.Ui_Session_NoRatings;
            }
            else
            {
                int pct = (int)Math.Round((double)UpCount / total * 100);
                string voteWord = total == 1 ? Strings.Ui_Session_Vote : Strings.Ui_Session_Votes;
                RatingText = string.Format(Locale.CurrentCulture, "{0}% {1} ({2} {3})", pct, Strings.Ui_Session_Positive, total, voteWord);
            }
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(UpCount));
            OnPropertyChanged(nameof(DownCount));
            OnPropertyChanged(nameof(IsUpVoted));
            OnPropertyChanged(nameof(IsDownVoted));
            OnPropertyChanged(nameof(UpAppearance));
            OnPropertyChanged(nameof(DownAppearance));
        }

        private void OnPropertyChanged(string prop) =>
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(prop));
    }

    public static string GetCachedAvatar(long userId)
    {
        return _avatarCache.TryGetValue(userId, out string? u) ? u : string.Empty;
    }

    private static void CacheAvatar(long userId, string url)
    {
        if (_avatarCache.Count >= MaxAvatarCacheEntries)
            _avatarCache.Clear();
        _avatarCache[userId] = url;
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

    public static MutationContext CaptureMutationContext()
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
            if (_identityGeneration != context._identityGeneration)
                return false;
            if (context._userId > 0 && (string.IsNullOrEmpty(_sessionToken) || _sessionUserId != context._userId))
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
        left._identityGeneration == right._identityGeneration
        && (left._userId <= 0 || right._userId <= 0 || left._userId == right._userId);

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
            App.Logger.WriteLine(LOG_IDENT, "Could not restore the saved sign in: " + ex.Message);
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
            App.Logger.WriteLine(LOG_IDENT, "Could not read the saved sign in: " + ex.GetType().Name);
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
            App.Logger.WriteLine(LOG_IDENT, "Could not save the sign in: " + ex.GetType().Name);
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

    private static string FormatTimestamp(long seconds)
    {
        if (seconds <= 0)
            return string.Empty;
        try
        {
            if (seconds > 1_000_000_000_000)
                seconds /= 1000;
            DateTimeOffset dt = DateTimeOffset.FromUnixTimeSeconds(seconds);
            TimeSpan diff = DateTimeOffset.UtcNow - dt;
            if (diff.TotalSeconds < 60 && diff.TotalSeconds >= 0)
                return Strings.Ui_Session_JustNow;
            if (diff.TotalMinutes < 60 && diff.TotalMinutes >= 1)
                return string.Format(Locale.CurrentCulture, Strings.Ui_Session_MinutesAgo, (int)diff.TotalMinutes);
            if (diff.TotalHours < 24 && diff.TotalHours >= 1)
                return string.Format(Locale.CurrentCulture, Strings.Ui_Session_HoursAgo, (int)diff.TotalHours);
            return dt.ToLocalTime().ToString("d", Locale.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }

    private static string FormatTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        if (
            DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset timestamp
            )
        )
            return FormatTimestamp(timestamp.ToUnixTimeSeconds());
        return value;
    }

    private static async Task PopulateAvatarsAsync(List<ReviewEntry> reviews, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::PopulateAvatarsAsync";

        List<long> missing = new();
        foreach (ReviewEntry r in reviews)
        {
            if (r.AuthorId <= 0)
                continue;
            if (_avatarCache.TryGetValue(r.AuthorId, out string? cached) && cached.Length > 0)
                r.AvatarUrl = cached;
            else
                missing.Add(r.AuthorId);
        }
        List<long> idsToFetch = missing.Distinct().Take(100).ToList();
        if (idsToFetch.Count == 0)
            return;
        try
        {
            string url =
                "https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds="
                + string.Join(",", idsToFetch)
                + "&size=150x150&format=Png&isCircular=true";
            using HttpRequestMessage req = new(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage res = await RobloxClient
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return;
            string json = await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out JsonElement dataArr) && dataArr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in dataArr.EnumerateArray())
                {
                    if (
                        item.TryGetProperty("targetId", out JsonElement tid)
                        && item.TryGetProperty("imageUrl", out JsonElement img)
                        && tid.TryGetInt64(out long id)
                        && img.ValueKind == JsonValueKind.String
                        && img.GetString() is { Length: > 0 } u
                    )
                        CacheAvatar(id, u);
                }
                foreach (ReviewEntry r in reviews)
                {
                    if (string.IsNullOrEmpty(r.AvatarUrl) && _avatarCache.TryGetValue(r.AuthorId, out string? imgUrl))
                        r.AvatarUrl = imgUrl;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Avatar lookup failed: " + ex.Message);
        }
    }

    public static async Task<ReviewData?> FetchReviewsAsync(long placeId, CancellationToken ct)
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

    public static async Task<ReviewData?> FetchPublicReviewsAsync(long placeId, CancellationToken ct)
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

    private static Task<ReviewData?> SharedFetch(long placeId)
    {
        TaskCompletionSource<ReviewData?> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ReviewData?> existing = _inFlightFetches.GetOrAdd(placeId, gate.Task);
        if (!ReferenceEquals(existing, gate.Task))
            return existing;
        _ = RunSharedFetchAsync(placeId, gate);
        return gate.Task;
    }

    private static async Task RunSharedFetchAsync(long placeId, TaskCompletionSource<ReviewData?> gate)
    {
        ReviewData? result = null;
        try
        {
            for (int attempt = 0; attempt < 2 && result == null; attempt++)
            {
                long generation = SessionGeneration;
                result = await FetchCoreAsync(placeId, true, CancellationToken.None).ConfigureAwait(false);
                if (result != null || SessionGeneration == generation)
                    break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _inFlightFetches.TryRemove(new KeyValuePair<long, Task<ReviewData?>>(placeId, gate.Task));
            gate.TrySetResult(result);
        }
    }

    private static async Task<ReviewData?> FetchCoreAsync(long placeId, bool signedIn, CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewService::FetchCoreAsync";

        if (signedIn ? InCooldown(ref _cooldownUntilTicks) : InCooldown(ref _backgroundCooldownUntilTicks))
            return null;

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FetchTimeout);
        try
        {
            SessionSnapshot? session = signedIn ? await ValidateSessionAsync(timeout.Token).ConfigureAwait(false) : null;
            long sessionGeneration = session?.Generation ?? SessionGeneration;
            string url = ApiBase + "/api/roblox/reviews/" + placeId.ToString(CultureInfo.InvariantCulture) + "?game=true";

            string? json = await GetReviewJsonAsync(url, session, placeId, signedIn, timeout.Token).ConfigureAwait(false);
            if (json == null && session != null && !IsCurrentSession(session))
            {
                session = null;
                sessionGeneration = SessionGeneration;
                json = await GetReviewJsonAsync(url, null, placeId, signedIn, timeout.Token).ConfigureAwait(false);
            }
            if (json == null)
                return null;

            ReviewData data = await ParseReviewsAsync(json, session, sessionGeneration, timeout.Token).ConfigureAwait(false);
            if (signedIn)
            {
                if (!IsSessionGenerationCurrent(sessionGeneration) || (session != null && !IsCurrentSession(session)))
                    return null;
                ReviewsUpdated?.Invoke(placeId, data);
            }
            return data;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, "Review fetch timed out for place " + placeId.ToString(CultureInfo.InvariantCulture));
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Review fetch failed: " + ex.Message);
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
            return await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, ct).ConfigureAwait(false);

        if (session != null && res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            App.Logger.WriteLine(LOG_IDENT, "RoReview rejected the saved sign in, signing out");
            ClearSessionIfCurrent(session, true, true);
            return null;
        }
        if (signedIn ? NoteRateLimit(res, ref _cooldownUntilTicks) : NoteRateLimit(res, ref _backgroundCooldownUntilTicks))
            return null;
        App.Logger.WriteLine(LOG_IDENT, "Review fetch returned " + (int)res.StatusCode + " for place " + placeId.ToString(CultureInfo.InvariantCulture));
        return null;
    }

    private static async Task<ReviewData> ParseReviewsAsync(string json, SessionSnapshot? session, long sessionGeneration, CancellationToken ct)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        long sessionUserId = session?.UserId ?? 0;
        string? sessionUsername = session?.Username;
        int upCount = 0;
        int downCount = 0;
        List<long> upVoters = new();
        List<long> downVoters = new();
        if (root.TryGetProperty("profile_score", out JsonElement scoreEl) && scoreEl.ValueKind == JsonValueKind.Object)
        {
            if (scoreEl.TryGetProperty("up", out JsonElement upNum) && upNum.TryGetInt32(out int u))
                upCount = u;
            if (scoreEl.TryGetProperty("down", out JsonElement downNum) && downNum.TryGetInt32(out int d))
                downCount = d;
        }
        if (root.TryGetProperty("profile_rating", out JsonElement rating) && rating.ValueKind == JsonValueKind.Object)
        {
            if (rating.TryGetProperty("up", out JsonElement up) && up.ValueKind == JsonValueKind.Array)
            {
                if (upCount == 0)
                    upCount = up.GetArrayLength();
                foreach (JsonElement v in up.EnumerateArray())
                {
                    if (v.TryGetInt64(out long id))
                        upVoters.Add(id);
                }
            }
            if (rating.TryGetProperty("down", out JsonElement down) && down.ValueKind == JsonValueKind.Array)
            {
                if (downCount == 0)
                    downCount = down.GetArrayLength();
                foreach (JsonElement v in down.EnumerateArray())
                {
                    if (v.TryGetInt64(out long id))
                        downVoters.Add(id);
                }
            }
        }
        string? userVote = null;
        if (sessionUserId > 0)
        {
            if (upVoters.Contains(sessionUserId))
                userVote = "up";
            else if (downVoters.Contains(sessionUserId))
                userVote = "down";
        }
        List<ReviewEntry> reviews = new();
        if (root.TryGetProperty("reviews", out JsonElement reviewsArr) && reviewsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement r in reviewsArr.EnumerateArray())
            {
                if (ParseReview(r, sessionUserId) is { } entry)
                    reviews.Add(entry);
            }
        }

        reviews.Sort((a, b) => b.UnixTime.CompareTo(a.UnixTime));
        await PopulateAvatarsAsync(reviews, ct).ConfigureAwait(false);

        return new ReviewData
        {
            UpCount = upCount,
            DownCount = downCount,
            ReviewCount = reviews.Count,
            UserVote = userVote,
            SessionUserId = sessionUserId,
            SessionUsername = sessionUsername,
            SessionGeneration = sessionGeneration,
            Reviews = reviews,
        };
    }

    private static ReviewEntry? ParseReview(JsonElement r, long sessionUserId)
    {
        if (r.ValueKind != JsonValueKind.Object)
            return null;
        string id = string.Empty;
        if (r.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String)
            id = idEl.GetString() ?? string.Empty;
        else if (r.TryGetProperty("_id", out JsonElement legacyIdEl) && legacyIdEl.ValueKind == JsonValueKind.String)
            id = legacyIdEl.GetString() ?? string.Empty;

        long authorId = 0;
        string authorName = string.Empty;
        if (r.TryGetProperty("from", out JsonElement fromEl) && fromEl.ValueKind == JsonValueKind.Object)
        {
            authorId = ReadId(fromEl, "id");
            if (fromEl.TryGetProperty("name", out JsonElement fname) && fname.ValueKind == JsonValueKind.String)
                authorName = fname.GetString() ?? string.Empty;
        }

        if (authorId == 0 && r.TryGetProperty("author", out JsonElement author) && author.ValueKind == JsonValueKind.Object)
        {
            authorId = ReadId(author, "roblox_id");
            if (string.IsNullOrEmpty(authorName) && author.TryGetProperty("roblox_username", out JsonElement un) && un.ValueKind == JsonValueKind.String)
                authorName = un.GetString() ?? string.Empty;
        }

        if (string.IsNullOrEmpty(authorName) && authorId > 0)
            authorName = authorId.ToString(CultureInfo.InvariantCulture);

        string content =
            r.TryGetProperty("content", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() ?? string.Empty : string.Empty;
        if (content.Length > 0)
            content = ProfanityFilter.Clean(WebUtility.HtmlDecode(content).Trim());
        if (content.Length == 0)
            return null;

        if (string.IsNullOrEmpty(id))
            id = "anon_" + authorId.ToString(CultureInfo.InvariantCulture) + "_" + content.GetHashCode(StringComparison.Ordinal).ToString(CultureInfo.InvariantCulture);

        long unixSec = ReadId(r, "time");
        if (unixSec > 1_000_000_000_000)
            unixSec /= 1000;

        string createdAt = FormatTimestamp(unixSec);
        if (string.IsNullOrEmpty(createdAt) && r.TryGetProperty("created_at", out JsonElement caEl) && caEl.ValueKind == JsonValueKind.String)
            createdAt = FormatTimestamp(caEl.GetString());

        int reviewUp = 0;
        int reviewDown = 0;
        if (r.TryGetProperty("score", out JsonElement scoreObj) && scoreObj.ValueKind == JsonValueKind.Object)
        {
            if (scoreObj.TryGetProperty("up", out JsonElement uEl) && uEl.TryGetInt32(out int u))
                reviewUp = u;
            if (scoreObj.TryGetProperty("down", out JsonElement dEl) && dEl.TryGetInt32(out int d))
                reviewDown = d;
        }

        string? reviewUserVote = null;
        if (sessionUserId > 0 && r.TryGetProperty("rating", out JsonElement ratingObj) && ratingObj.ValueKind == JsonValueKind.Object)
        {
            if (ContainsUser(ratingObj, "up", sessionUserId))
                reviewUserVote = "up";
            else if (ContainsUser(ratingObj, "down", sessionUserId))
                reviewUserVote = "down";
        }

        ReviewEntry entry = new()
        {
            Id = id,
            AuthorId = authorId,
            AuthorName = ProfanityFilter.Clean(authorName),
            Content = content,
            CreatedAt = createdAt,
            UnixTime = unixSec,
            UpCount = reviewUp,
            DownCount = reviewDown,
            UserVote = reviewUserVote,
            CanDelete = sessionUserId > 0 && authorId == sessionUserId,
        };
        entry.RefreshRating();
        return entry;
    }

    private static long ReadId(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
            return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
            return parsed;
        return 0;
    }

    private static bool ContainsUser(JsonElement rating, string name, long userId)
    {
        if (!rating.TryGetProperty(name, out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement v in list.EnumerateArray())
        {
            if (v.TryGetInt64(out long uid) && uid == userId)
                return true;
        }
        return false;
    }

    public static Task<bool> VoteAsync(long placeId, string vote, MutationContext context, CancellationToken ct)
    {
        if (placeId <= 0 || !IsValidVote(vote))
            return Task.FromResult(false);
        string url = ApiBase + "/api/roblox/reviews/" + placeId.ToString(CultureInfo.InvariantCulture) + "/rate?game=true";
        string body = JsonSerializer.Serialize(new Dictionary<string, string> { ["vote"] = vote.ToLowerInvariant() });
        return SendMutationAsync(HttpMethod.Post, url, body, "Vote", context, ct);
    }

    public static Task<bool> RateReviewAsync(long placeId, string reviewId, string vote, MutationContext context, CancellationToken ct)
    {
        if (placeId <= 0 || !IsServerReviewId(reviewId) || !IsValidVote(vote))
            return Task.FromResult(false);
        string url =
            ApiBase
            + "/api/roblox/reviews/"
            + placeId.ToString(CultureInfo.InvariantCulture)
            + "/"
            + Uri.EscapeDataString(reviewId)
            + "/rate?game=true";
        string body = JsonSerializer.Serialize(new Dictionary<string, string> { ["vote"] = vote.ToLowerInvariant() });
        return SendMutationAsync(HttpMethod.Post, url, body, "RateReview", context, ct);
    }

    public static Task<bool> DeleteReviewAsync(long placeId, string reviewId, MutationContext context, CancellationToken ct)
    {
        if (placeId <= 0 || !IsServerReviewId(reviewId))
            return Task.FromResult(false);
        string url =
            ApiBase
            + "/api/roblox/reviews/"
            + placeId.ToString(CultureInfo.InvariantCulture)
            + "/"
            + Uri.EscapeDataString(reviewId)
            + "?game=true";
        return SendMutationAsync(HttpMethod.Delete, url, null, "DeleteReview", context, ct);
    }

    public static string NormalizeReviewContent(string? content) => ProfanityFilter.Clean(content?.Trim()).Trim();

    public static bool IsValidReviewContent(string content) => content.Length is > 0 and <= 500;

    public static Task<bool> SubmitReviewAsync(long placeId, string content, MutationContext context, CancellationToken ct)
    {
        string normalizedContent = NormalizeReviewContent(content);
        if (placeId <= 0 || !IsValidReviewContent(normalizedContent))
            return Task.FromResult(false);
        string url = ApiBase + "/api/roblox/reviews/" + placeId.ToString(CultureInfo.InvariantCulture) + "?game=true";
        string body = JsonSerializer.Serialize(new Dictionary<string, string> { ["content"] = normalizedContent });
        return SendMutationAsync(HttpMethod.Post, url, body, "SubmitReview", context, ct);
    }

    public static bool IsServerReviewId(string? reviewId) =>
        !string.IsNullOrWhiteSpace(reviewId)
        && !reviewId.StartsWith("temp_", StringComparison.Ordinal)
        && !reviewId.StartsWith("anon_", StringComparison.Ordinal);

    private static bool IsValidVote(string vote) =>
        string.Equals(vote, "up", StringComparison.OrdinalIgnoreCase) || string.Equals(vote, "down", StringComparison.OrdinalIgnoreCase);

    private static string? ReadServerError(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out JsonElement error) || error.ValueKind != JsonValueKind.True)
                return null;
            return root.TryGetProperty("reason", out JsonElement reason) && reason.ValueKind == JsonValueKind.String
                ? reason.GetString() ?? "unknown"
                : "unknown";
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

    private static async Task<bool> SendMutationAsync(
        HttpMethod method,
        string url,
        string? body,
        string operation,
        MutationContext context,
        CancellationToken ct
    )
    {
        const string LOG_IDENT = "RoReviewService::SendMutationAsync";

        try
        {
            if (!IsMutationContextCurrent(context))
            {
                App.Logger.WriteLine(LOG_IDENT, operation + " skipped because the account changed");
                return false;
            }
            SessionSnapshot? session = await ValidateSessionAsync(ct, true).ConfigureAwait(false);
            if (session == null || !IsMutationContextCurrent(context, session))
            {
                App.Logger.WriteLine(LOG_IDENT, operation + " skipped because RoReview is not signed in");
                return false;
            }

            using HttpRequestMessage req = new(method, url);
            if (body != null)
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + session.Token);
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");

            using HttpResponseMessage res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            string responseBody = await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, ct).ConfigureAwait(false);
            string? reason = ReadServerError(responseBody);
            if (!res.IsSuccessStatusCode || reason != null)
            {
                App.Logger.WriteLine(LOG_IDENT, operation + " returned " + (int)res.StatusCode + ": " + (reason ?? "no reason"));
                if (res.StatusCode == HttpStatusCode.Unauthorized || IsSessionRejection(reason))
                    ClearSessionIfCurrent(session, true, true);
                return false;
            }

            return IsCurrentSession(session);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, operation + " failed: " + ex.Message);
            return false;
        }
    }

    public static async Task<RoReviewSignIn> EnsureSignedInAsync(MutationContext context)
    {
        if (IsAuthenticated)
            return RoReviewSignIn.SignedIn;
        string? cookie = await Task.Run(() => RobloxCookie.Get()).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
            return RoReviewSignIn.NoAccount;
        return await AuthenticateAsync(context).ConfigureAwait(false) ? RoReviewSignIn.SignedIn : RoReviewSignIn.Failed;
    }

    public static async Task<bool> TrySilentSignInAsync()
    {
        if (IsAuthenticated)
            return true;
        MutationContext context = CaptureMutationContext();
        if (Interlocked.Read(ref _silentSignInFailedIdentity) == context._identityGeneration)
            return false;
        string? cookie = await Task.Run(() => RobloxCookie.Get()).ConfigureAwait(false);
        if (string.IsNullOrEmpty(cookie))
            return false;
        bool ok = await AuthenticateAsync(context, false).ConfigureAwait(false);
        if (!ok && IsMutationContextCurrent(context))
            Interlocked.Exchange(ref _silentSignInFailedIdentity, context._identityGeneration);
        return ok;
    }

    public static Task<bool> AuthenticateAsync(MutationContext? context = null, bool allowBrowser = true)
    {
        const string LOG_IDENT = "RoReviewService::AuthenticateAsync";

        MutationContext expectedContext = context ?? CaptureMutationContext();
        if (!IsMutationContextCurrent(expectedContext))
        {
            App.Logger.WriteLine(LOG_IDENT, "Sign in skipped because the account changed");
            return Task.FromResult(false);
        }
        if (Environment.TickCount64 < Interlocked.Read(ref _authUnavailableUntil))
        {
            App.Logger.WriteLine(LOG_IDENT, "Sign in is paused after a recent failure");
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
            App.Logger.WriteLine(LOG_IDENT, ct.IsCancellationRequested ? "Sign in was cancelled or ran out of time" : "Sign in timed out");
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Sign in failed: " + ex.Message);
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
        if (account == null || account.UserId <= 0 || (context._userId > 0 && account.UserId != context._userId))
        {
            App.Logger.WriteLine(LOG_IDENT, "Could not resolve the signed in Roblox account");
            return false;
        }

        OAuthChallenge? challenge = await StartOAuthChallengeAsync(ct).ConfigureAwait(false);
        if (challenge == null || !IsSessionGenerationCurrent(generation) || !IsMutationContextCurrent(context))
            return false;

        bool authorized = await AuthorizeWithAccountAsync(challenge, account.UserId, ct).ConfigureAwait(false);
        if (!authorized && !allowBrowser)
        {
            App.Logger.WriteLine(LOG_IDENT, "Automatic sign in could not approve RoReview for this account");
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
            long userId = ReadId(sRoot, "user_id");
            if (string.IsNullOrWhiteSpace(token) || userId <= 0)
            {
                App.Logger.WriteLine(LOG_IDENT, "RoReview approved the sign in without a session");
                return false;
            }
            if (userId != account.UserId)
            {
                App.Logger.WriteLine(LOG_IDENT, "RoReview was approved for a different Roblox account than the one signed in to Voidstrap");
                return false;
            }

            string? username = sRoot.TryGetProperty("username", out JsonElement unEl) && unEl.ValueKind == JsonValueKind.String ? unEl.GetString() : null;
            string authenticatedUsername = string.IsNullOrWhiteSpace(username) ? account.Username : username;
            lock (_authLockObj)
            {
                if (_sessionGeneration != generation || _identityGeneration != context._identityGeneration || ct.IsCancellationRequested)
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
            _ = CacheOwnAvatarAsync(userId);
            return true;
        }

        App.Logger.WriteLine(LOG_IDENT, authorized ? "RoReview did not confirm the sign in in time" : "The RoReview approval was not completed in the browser in time");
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
            App.Logger.WriteLine(LOG_IDENT, "Sign in challenge returned " + (int)res.StatusCode);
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
            App.Logger.WriteLine(LOG_IDENT, "Sign in challenge did not return a Roblox authorization link");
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
            App.Logger.WriteLine(LOG_IDENT, "The authorization link is missing its app details");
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
            App.Logger.WriteLine(LOG_IDENT, "Roblox did not authorize RoReview automatically, status " + result.HttpStatus);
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
            App.Logger.WriteLine(LOG_IDENT, "Roblox returned no RoReview callback");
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

    private static async Task CacheOwnAvatarAsync(long userId)
    {
        const string LOG_IDENT = "RoReviewService::CacheOwnAvatarAsync";

        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
            string url =
                "https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds="
                + userId.ToString(CultureInfo.InvariantCulture)
                + "&size=150x150&format=Png&isCircular=true";
            using HttpRequestMessage req = new(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage res = await RobloxClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return;
            string json = await Utility.Http.ReadStringBoundedAsync(res.Content, MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (
                doc.RootElement.TryGetProperty("data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Array
                && data.GetArrayLength() > 0
                && data[0].TryGetProperty("imageUrl", out JsonElement img)
                && img.ValueKind == JsonValueKind.String
                && img.GetString() is { Length: > 0 } avatar
            )
                CacheAvatar(userId, avatar);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Could not load the account avatar: " + ex.Message);
        }
    }
}
