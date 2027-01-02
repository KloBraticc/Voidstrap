using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Enums;
using Voidstrap.Extensions;
using Voidstrap.Models.APIs;
using Voidstrap.Models.Entities;
using Voidstrap.Models.Persistable;
using Voidstrap.Models.VoidstrapRPC;
using Voidstrap.Utility;

namespace Voidstrap.Integrations;

public partial class ActivityWatcher : IDisposable
{
    private const string GameMessageEntry = "[FLog::Output] [VoidstrapRPC]";
    private const string CorestrapGameMessageEntry = "[FLog::Output] [CorestrapRPC]";
    private const string SdkGameMessageEntry = "[FLog::Output] [BloxstrapRPC]";
    private const string GameJoiningEntry = "[FLog::Output] ! Joining game";
    private const string GameTeleportEntry = "[FLog::UgcExperienceController] UgcExperienceController: doTeleport: joinScriptUrl";
    private const string GameJoiningUniverseEntry = "[FLog::GameJoinLoadTime] Report game_join_loadtime:";
    private const string GameJoiningUDMUXEntry = "[FLog::Network] UDMUX Address = ";
    private const string GameJoinedEntry = "[FLog::Network] serverId:";
    private const string GameDisconnectedEntry = "[FLog::Network] Time to disconnect replication data:";
    private const string GameLeavingEntry = "[FLog::SingleSurfaceApp] leaveUGCGameInternal";
    private const string GamePlayerJoinLeaveEntry = "[ExpChat/mountClientApp (Trace)] - Player ";
    private const string GameMessageLogEntry = "[ExpChat/mountClientApp (Debug)] - Incoming MessageReceived Status: ";
    private const string GamePlayerDiscoveryEntry = "[DFLog::SocialCounterpartyManager]";
    private const string GameJoinSnapshotEntry = "[FLog::Network] Join snapshot timer:";
    private const string GameServerPrefixEntry = "[FLog::Output] Server Prefix: ";
    private const string GameLoadedEntry = "\"type\":\"game_loaded\"";
    private const string AppStageEntry = "[FLog::SingleSurfaceApp] setStage: ";
    private const string HomeStageEntry = "[FLog::SingleSurfaceApp] setStage: (stage:LuaApp)";
    private const string HomeResumedEntry = "[FLog::SingleSurfaceApp] returnToLuaApp: (in LuaApp stage)";
    private const string GameLaunchEntry = "[FLog::SingleSurfaceApp] launchUGCGame: ";

    internal static readonly string[] LogMarkers =
    [
        GameLeavingEntry,
        GameDisconnectedEntry,
        GameJoiningEntry,
        GameJoinSnapshotEntry,
        GameServerPrefixEntry,
        GameJoiningUniverseEntry,
        GameJoiningUDMUXEntry,
        GameJoinedEntry,
        GameLoadedEntry,
        GameTeleportEntry,
        AppStageEntry,
        HomeResumedEntry,
        GameLaunchEntry,
        SdkGameMessageEntry,
        CorestrapGameMessageEntry,
        GameMessageEntry,
        GamePlayerDiscoveryEntry,
        GamePlayerJoinLeaveEntry,
        GameMessageLogEntry,
    ];

    [GeneratedRegex("! Joining game '([0-9a-fA-F\\-]{36})' place ([0-9]+)(?: at ([^\\s]+))?", RegexOptions.CultureInvariant)]
    private static partial Regex JoiningGamePattern { get; }

    [GeneratedRegex("referral_page:([^,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ReferralPagePattern { get; }

    [GeneratedRegex("universeid:([0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex JoiningUniverseIdPattern { get; }

    [GeneratedRegex("userid:([0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex JoiningUserIdPattern { get; }

    [GeneratedRegex(
        "UDMUX Address = ([0-9\\.]+), Port = [0-9]+ \\| RCC Server Address = ([0-9\\.]+), Port = [0-9]+",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex UdmuxAddressPattern { get; }

    [GeneratedRegex("JoinTypeId(?:\"|%22)?(?::|%3a)(\\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex TeleportJoinTypePattern { get; }

    [GeneratedRegex("Server Prefix: \\S*?_(\\d{8}T\\d{6})Z_RCC_", RegexOptions.CultureInvariant)]
    private static partial Regex ServerPrefixPattern { get; }

    [GeneratedRegex("\\[(?:Bloxstrap|Corestrap|Voidstrap)RPC\\] (.*)", RegexOptions.CultureInvariant)]
    private static partial Regex RpcPayloadPattern { get; }

    [GeneratedRegex("(added|removed): (.*) ([0-9]+)\\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlayerJoinLeavePattern { get; }

    [GeneratedRegex("Success Text: (.*)", RegexOptions.CultureInvariant)]
    private static partial Regex ChatMessagePattern { get; }

    internal static bool TryParseServerStart(string entry, out DateTimeOffset started)
    {
        started = default;
        Match match = ServerPrefixPattern.Match(entry);
        if (
            !match.Success
            || !DateTime.TryParseExact(
                match.Groups[1].Value,
                "yyyyMMdd'T'HHmmss",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out DateTime parsed
            )
        )
            return false;
        DateTimeOffset value = new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (value.Year < 2006 || value > now.AddDays(1))
            return false;
        started = value > now ? now : value;
        return true;
    }

    private const int MaxRpcMessagesPerSecond = 60;
    private static readonly TimeSpan IdleReadDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan GameMessageReadDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FastReadDelay = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan HomeScreenReadDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan NativeReadInterval = TimeSpan.FromMilliseconds(OperatingSystem.IsWindows() ? 30 : 15);
    private const int MaxFailedReads = 30;
    private const long ExpectedJoinMilliseconds = 15000;

    private static readonly string? LaunchStatusFile = Environment.GetEnvironmentVariable("VOIDSTRAP_STATUS_FILE");

    private bool _teleportMarker;

    public bool ExpectPrivateJoin { get; set; }

    public bool ExpectGameJoin { get; set; }

    private long _homeScreenSince;

    private bool _logCaughtUp;

    private bool _followsLaunchOnly;

    private bool _reservedTeleportMarker;

    private bool _teleportDisconnectPending;

    private DateTime _rpcWindowStarted;
    private long _fastReadsUntil;

    private int _rpcMessagesInWindow;

    public string LogLocation = null!;

    public bool InGame;

    public bool IsTeleporting => _teleportMarker;

    public List<ActivityData> History = new List<ActivityData>();

    public bool IsDisposed;

    private const int MaxHistoryEntries = 64;

    internal const int MaxPlayerLogEntries = 2048;

    internal const int MaxMessageLogEntries = 1000;

    private int _nextPlayerLogId;

    private int _nextMessageLogId;
    private int _playerSessionGeneration;
    private readonly object _playerStateLock = new object();
    private readonly HashSet<long> _activePlayerIds = new HashSet<long>();
    private readonly Dictionary<long, string> _playerNameCache = new Dictionary<long, string>();
    private readonly SemaphoreSlim _playerNameSemaphore = new SemaphoreSlim(4, 4);
    private readonly CancellationTokenSource _playerLifetimeCts = new CancellationTokenSource();
    private int _pendingPlayerLookups;
    private readonly SemaphoreSlim _logSignal = new SemaphoreSlim(0, 1);
    private readonly object _logSignalGate = new object();
    private FileSystemWatcher? _logWatcher;

    public static bool PlayerLoggingEnabled =>
        App.FastFlags.GetValue("DFLogSocialCounterpartyManager") == "7"
        || App.FastFlags.GetValue("FStringDebugLuaLogLevel") == "trace"
            && App.FastFlags.GetValue("FStringDebugLuaLogPattern") == "ExpChat/mountClientApp";

    public ActivityData Data { get; private set; } = new ActivityData();

    public Dictionary<int, ActivityData.UserLog> PlayerLogs => Data.PlayerLogs;

    public Dictionary<int, ActivityData.UserMessage> MessageLogs => Data.MessageLogs;

    public IReadOnlyList<ActivityData.UserLog> GetPlayerLogSnapshot()
    {
        Dictionary<int, ActivityData.UserLog> logs = Data.PlayerLogs;
        lock (logs)
            return logs.OrderBy(item => item.Key).Select(item => item.Value).ToArray();
    }

    public event EventHandler? OnGameJoining;

    public event EventHandler? OnGameJoin;

    public event EventHandler? OnGameLeave;

    public event EventHandler? OnLogOpen;

    public event EventHandler? OnAppClose;

    public event EventHandler<ActivityData.UserLog>? OnNewPlayerRequest;
    public event EventHandler<ActivityData.UserLog>? OnPlayerLogUpdated;

    public event EventHandler<ActivityData.UserMessage>? OnNewMessageRequest;

    public event EventHandler<Message>? OnRPCMessage;

    internal bool ExpectsGameMessages { get; set; }

    private bool ReadsFast => Environment.TickCount64 < Volatile.Read(ref _fastReadsUntil);

    private bool FollowsHomeScreen => _homeScreenSince != 0 && Overlays.OverlaySettings.HomepageBackgroundEnabled;

    private TimeSpan ReadDelay =>
        ReadsFast ? FastReadDelay
        : FollowsHomeScreen ? HomeScreenReadDelay
        : ExpectsGameMessages && InGame || Overlays.OverlaySettings.HomepageBackgroundEnabled ? GameMessageReadDelay
        : IdleReadDelay;

    internal void ReadFasterFor(TimeSpan duration)
    {
        long until = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        if (until > Volatile.Read(ref _fastReadsUntil))
            Volatile.Write(ref _fastReadsUntil, until);
    }

    private readonly DateTime _createdUtc = DateTime.UtcNow;

    private readonly DateTime? _macProcessStartedUtc;

    private long _nextLogScan;

    public ActivityWatcher(string? logFile = null, int processId = 0)
    {
        if (OperatingSystem.IsMacOS() && processId > 0)
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                _macProcessStartedUtc = process.StartTime.ToUniversalTime();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                App.Logger.WriteWarning("ActivityWatcher", "The Roblox process start time could not be read: " + ex.Message);
            }
        }
        if (!string.IsNullOrEmpty(logFile))
        {
            LogLocation = logFile;
        }
    }

    private void RaiseEvent(EventHandler? handlers, string name)
    {
        if (handlers == null)
            return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ActivityWatcher::" + name, ex);
            }
        }
    }

    private void RaiseEvent<T>(EventHandler<T>? handlers, T args, string name)
    {
        if (handlers == null)
            return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ActivityWatcher::" + name, ex);
            }
        }
    }

    private static void PublishLaunchStatus(string message)
    {
        if (string.IsNullOrEmpty(LaunchStatusFile))
        {
            return;
        }
        try
        {
            File.WriteAllText(LaunchStatusFile, message);
        }
        catch { }
    }

    private static async Task<int> GetMaxPlayersAsync(ActivityData data)
    {
        const string LOG_IDENT = "ActivityWatcher::GetMaxPlayersAsync";
        UniverseDetails? details = data.UniverseDetails;
        if ((details?.Data?.MaxPlayers).GetValueOrDefault() <= 0 && data.UniverseId > 0)
        {
            try
            {
                await UniverseDetails.FetchSingle(data.UniverseId).ConfigureAwait(continueOnCapturedContext: false);
                details = UniverseDetails.LoadFromCache(data.UniverseId);
                if (details != null)
                {
                    data.UniverseDetails = details;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The player limit could not be loaded: " + ex.Message);
            }
        }
        return details?.Data is { } game && game.RootPlaceId == data.PlaceId ? game.MaxPlayers : 0;
    }

    public async Task<(int Current, int Max)> GetServerPlayerCountAsync()
    {
        ServerPlayerSnapshot snapshot = await GetServerPlayerSnapshotAsync().ConfigureAwait(continueOnCapturedContext: false);
        return (Current: snapshot.Playing, Max: snapshot.MaxPlayers);
    }

    public async Task<(int Current, int Max, int GameTotal, bool ServerFound)> GetServerPlayerStatsAsync()
    {
        ServerPlayerSnapshot snapshot = await GetServerPlayerSnapshotAsync().ConfigureAwait(continueOnCapturedContext: false);
        return (
            Current: snapshot.Playing,
            Max: snapshot.MaxPlayers,
            GameTotal: snapshot.GameTotal,
            ServerFound: snapshot.State == ServerPlayerCountState.Live
        );
    }

    public async Task<int> GetGameTotalPlayingAsync()
    {
        long universeId = Data.UniverseId;
        if (universeId <= 0)
        {
            return 0;
        }
        lock (_serverLookupLock)
        {
            if (_gameTotalUniverseId == universeId && DateTime.UtcNow - _gameTotalUtc < GameTotalLifetime)
                return _gameTotal;
        }
        int total = 0;
        try
        {
            using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(6L));
            GameDetailResponse? game = await RobloxGamesApi.GetAsync(universeId, cts.Token).ConfigureAwait(false);
            total = (int)Math.Clamp(game?.Playing ?? 0, 0L, int.MaxValue);
        }
        catch { }
        lock (_serverLookupLock)
        {
            if (total > 0 || _gameTotalUniverseId != universeId)
            {
                _gameTotalUniverseId = universeId;
                _gameTotal = total;
            }
            _gameTotalUtc = DateTime.UtcNow;
            return _gameTotal;
        }
    }

    private static readonly TimeSpan ServerFoundLifetime = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ServerMissingLifetime = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan ServerFullLifetime = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan ServerErrorLifetime = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan GameTotalLifetime = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan ServerPageSpacing = TimeSpan.FromMilliseconds(2000);

    private static readonly TimeSpan ServerListMinimumBackoff = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan ServerListMaximumBackoff = TimeSpan.FromMinutes(5);

    private const int MaxPublicServerPages = 8;

    private const int MaxPrivateServerPages = 3;

    private static readonly object ServerListLock = new object();

    private static DateTime _serverListBackoffUntilUtc = DateTime.MinValue;

    private static int _serverListStrikes;

    private readonly object _serverLookupLock = new object();

    private string? _serverLookupJobId;

    private Task<ServerPlayerSnapshot>? _serverLookupTask;

    private ServerPlayerSnapshot? _serverSnapshot;

    private DateTime _serverNextLookupUtc = DateTime.MinValue;

    private (string Order, string? Cursor)? _serverPageHint;

    private long _gameTotalUniverseId;

    private int _gameTotal;

    private DateTime _gameTotalUtc = DateTime.MinValue;

    private enum ServerLookupOutcome
    {
        Found,
        Full,
        NotListed,
        SignedOut,
        Reserved,
        RateLimited,
        Failed,
    }

    public static bool ServerListRateLimited
    {
        get
        {
            lock (ServerListLock)
                return DateTime.UtcNow < _serverListBackoffUntilUtc;
        }
    }

    public static DateTime ServerListRetryUtc
    {
        get
        {
            lock (ServerListLock)
                return _serverListBackoffUntilUtc;
        }
    }

    public static void NoteServerListRateLimited(TimeSpan? retryAfter = null)
    {
        TimeSpan wait;
        lock (ServerListLock)
        {
            int strikes = Math.Min(_serverListStrikes, 4);
            wait = retryAfter is { } value && value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(30 * (1 << strikes));
            if (wait < ServerListMinimumBackoff)
                wait = ServerListMinimumBackoff;
            if (wait > ServerListMaximumBackoff)
                wait = ServerListMaximumBackoff;
            DateTime until = DateTime.UtcNow + wait;
            if (until <= _serverListBackoffUntilUtc)
                return;
            _serverListBackoffUntilUtc = until;
            _serverListStrikes++;
        }
        App.Logger.WriteWarning(
            "ActivityWatcher::ServerList",
            $"Roblox is rate limiting the server list, pausing lookups for {(int)Math.Ceiling(wait.TotalSeconds)} seconds"
        );
    }

    internal static void NoteServerListAnswered()
    {
        lock (ServerListLock)
            _serverListStrikes = 0;
    }

    public Task<ServerPlayerSnapshot> GetServerPlayerSnapshotAsync()
    {
        ActivityData data = Data;
        string jobId = data.JobId;
        if (!InGame || data.PlaceId == 0L || string.IsNullOrEmpty(jobId))
            return Task.FromResult(ServerPlayerSnapshot.NotInGame);
        lock (_serverLookupLock)
        {
            if (!string.Equals(_serverLookupJobId, jobId, StringComparison.Ordinal))
            {
                _serverLookupJobId = jobId;
                _serverLookupTask = null;
                _serverSnapshot = null;
                _serverPageHint = null;
                _serverNextLookupUtc = DateTime.MinValue;
            }
            if (_serverLookupTask is { IsCompleted: false } pending)
                return pending;
            if (_serverSnapshot is { } cached && DateTime.UtcNow < _serverNextLookupUtc)
                return Task.FromResult(WithLogCount(cached));
            Task<ServerPlayerSnapshot> lookup = Task.Run(() => RefreshServerSnapshotAsync(data, jobId));
            _serverLookupTask = lookup;
            return lookup;
        }
    }

    public ServerPlayerSnapshot? GetKnownServerPlayers()
    {
        lock (_serverLookupLock)
            return InGame && _serverSnapshot is { } known && string.Equals(_serverLookupJobId, Data.JobId, StringComparison.Ordinal)
                ? WithLogCount(known)
                : null;
    }

    private ServerPlayerSnapshot WithLogCount(ServerPlayerSnapshot snapshot)
    {
        if (snapshot.State is ServerPlayerCountState.Live or ServerPlayerCountState.NotInGame || !PlayerLoggingEnabled)
            return snapshot;
        int logged = CountPlayersFromLogs();
        if (logged < 1)
            return snapshot;
        if (snapshot.MaxPlayers > 0)
            logged = Math.Min(logged, snapshot.MaxPlayers);
        return snapshot with { State = ServerPlayerCountState.Live, Playing = logged, UpdatedUtc = DateTime.UtcNow, RetryUtc = null };
    }

    private async Task<ServerPlayerSnapshot> RefreshServerSnapshotAsync(ActivityData data, string jobId)
    {
        ServerPlayerSnapshot? previous;
        lock (_serverLookupLock)
            previous = _serverSnapshot;
        int max = 0;
        int gameTotal = 0;
        ServerLookupOutcome outcome;
        ServerInfo? server = null;
        try
        {
            Task<int> totalTask = GetGameTotalPlayingAsync();
            max = await GetMaxPlayersAsync(data).ConfigureAwait(false);
            (outcome, server) = data.ServerType switch
            {
                _ when max == 1 => (ServerLookupOutcome.Full, null),
                ServerType.Public => await FindPublicServerAsync(
                        data.PlaceId,
                        jobId,
                        data.MachineAddress,
                        data.MachineAddressValid,
                        previous
                    )
                    .ConfigureAwait(false),
                ServerType.Private => await FindPrivateServerAsync(data.PlaceId, jobId).ConfigureAwait(false),
                _ => (ServerLookupOutcome.Reserved, null),
            };
            gameTotal = await totalTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_playerLifetimeCts.IsCancellationRequested)
        {
            return ServerPlayerSnapshot.NotInGame;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("ActivityWatcher::RefreshServerSnapshotAsync", "The player count could not be read: " + ex.Message);
            outcome = ServerLookupOutcome.Failed;
        }
        if (server is { MaxPlayers: > 0 })
            max = server.MaxPlayers;
        if (max <= 0)
            max = previous?.MaxPlayers ?? 0;
        if (gameTotal <= 0)
            gameTotal = previous?.GameTotal ?? 0;
        DateTime now = DateTime.UtcNow;
        int stalePlaying = previous?.Playing ?? 0;
        DateTime? staleUpdated = previous?.UpdatedUtc;
        ServerPlayerSnapshot snapshot;
        DateTime next;
        switch (outcome)
        {
            case ServerLookupOutcome.Found when server != null:
                int playing = Math.Max(1, server.Playing);
                if (max > 0)
                    playing = Math.Min(playing, max);
                snapshot = new ServerPlayerSnapshot(ServerPlayerCountState.Live, playing, max, gameTotal, now, null);
                next = now + ServerFoundLifetime;
                break;
            case ServerLookupOutcome.Full:
                next = now + ServerFullLifetime;
                snapshot = new ServerPlayerSnapshot(ServerPlayerCountState.Full, max, max, gameTotal, now, next);
                break;
            case ServerLookupOutcome.NotListed:
                next = now + ServerMissingLifetime;
                snapshot = new ServerPlayerSnapshot(
                    data.ServerType == ServerType.Private ? ServerPlayerCountState.PrivateNotListed : ServerPlayerCountState.NotListed,
                    stalePlaying,
                    max,
                    gameTotal,
                    staleUpdated,
                    next
                );
                break;
            case ServerLookupOutcome.SignedOut:
                next = now + ServerMissingLifetime;
                snapshot = new ServerPlayerSnapshot(ServerPlayerCountState.PrivateSignedOut, 0, max, gameTotal, null, null);
                break;
            case ServerLookupOutcome.Reserved:
                next = now + TimeSpan.FromMinutes(10);
                snapshot = new ServerPlayerSnapshot(ServerPlayerCountState.Reserved, 0, max, gameTotal, null, null);
                break;
            case ServerLookupOutcome.RateLimited:
                next = ServerListRetryUtc;
                if (next <= now)
                    next = now + ServerListMinimumBackoff;
                snapshot = new ServerPlayerSnapshot(ServerPlayerCountState.RateLimited, stalePlaying, max, gameTotal, staleUpdated, next);
                break;
            default:
                next = now + ServerErrorLifetime;
                snapshot = new ServerPlayerSnapshot(ServerPlayerCountState.Unavailable, stalePlaying, max, gameTotal, staleUpdated, next);
                break;
        }
        lock (_serverLookupLock)
        {
            if (string.Equals(_serverLookupJobId, jobId, StringComparison.Ordinal))
            {
                _serverSnapshot = snapshot;
                _serverNextLookupUtc = next;
            }
        }
        return WithLogCount(snapshot);
    }

    private async Task<(ServerLookupOutcome Outcome, ServerInfo? Server)> FindPublicServerAsync(
        long placeId,
        string jobId,
        string machineAddress,
        bool machineValid,
        ServerPlayerSnapshot? previous
    )
    {
        if (ServerListRateLimited)
            return (ServerLookupOutcome.RateLimited, null);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_playerLifetimeCts.SafeToken());
        cts.CancelAfter(TimeSpan.FromSeconds(40L));
        string baseUrl = $"https://games.roblox.com/v1/games/{placeId}/servers/Public?limit=100&excludeFullGames=false&sortOrder=";
        int requests = 0;
        bool anyAnswered = false;
        async Task<(bool Limited, ServerListResponse? Page)> FetchAsync(string order, string? cursor)
        {
            if (requests > 0)
                await Task.Delay(ServerPageSpacing, cts.Token).ConfigureAwait(false);
            requests++;
            string url = baseUrl + order + (string.IsNullOrEmpty(cursor) ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            RobloxApiResponse response = await RobloxCookie.SendGetAsync(url, cts.Token).ConfigureAwait(false);
            if (response.StatusCode == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cts.Token).ConfigureAwait(false);
                response = await RobloxCookie.SendGetAsync(url, cts.Token).ConfigureAwait(false);
            }
            if (response.RateLimited)
            {
                NoteServerListRateLimited(response.RetryAfter);
                return (true, null);
            }
            if (!response.Succeeded || string.IsNullOrEmpty(response.Body))
                return (false, null);
            anyAnswered = true;
            NoteServerListAnswered();
            try
            {
                return (false, JsonSerializer.Deserialize<ServerListResponse>(response.Body, JsonOptions.CaseInsensitive));
            }
            catch (JsonException)
            {
                return (false, null);
            }
        }
        ServerInfo? Match(ServerListResponse? page)
        {
            ServerInfo? found = page?.Data?.FirstOrDefault(s => string.Equals(s.Id, jobId, StringComparison.OrdinalIgnoreCase));
            return found;
        }
        void Remember(string order, string? cursor)
        {
            lock (_serverLookupLock)
            {
                if (string.Equals(_serverLookupJobId, jobId, StringComparison.Ordinal))
                    _serverPageHint = (order, cursor);
            }
        }
        (string Order, string? Cursor)? hint;
        lock (_serverLookupLock)
            hint = _serverPageHint;
        if (hint is { } known && !string.IsNullOrEmpty(known.Cursor))
        {
            (bool limited, ServerListResponse? page) = await FetchAsync(known.Order, known.Cursor).ConfigureAwait(false);
            if (limited)
                return (ServerLookupOutcome.RateLimited, null);
            if (Match(page) is { } server)
                return (ServerLookupOutcome.Found, server);
        }
        string[] orders =
            previous is { Playing: > 0, MaxPlayers: > 0 } last && last.Playing * 2 < last.MaxPlayers ? ["Asc", "Desc"] : ["Desc", "Asc"];
        int budget = MaxPublicServerPages;
        foreach (string order in orders)
        {
            string? cursor = null;
            bool complete = false;
            while (budget > 0)
            {
                budget--;
                (bool limited, ServerListResponse? result) = await FetchAsync(order, cursor).ConfigureAwait(false);
                if (limited)
                    return (ServerLookupOutcome.RateLimited, null);
                if (result?.Data == null)
                    break;
                if (Match(result) is { } server)
                {
                    Remember(order, cursor);
                    return (ServerLookupOutcome.Found, server);
                }
                if (string.IsNullOrEmpty(result.NextPageCursor) || result.Data.Count == 0)
                {
                    complete = true;
                    break;
                }
                cursor = result.NextPageCursor;
            }
            if (complete)
            {
                lock (_serverLookupLock)
                    _serverPageHint = null;
                return (ServerLookupOutcome.Full, null);
            }
        }
        lock (_serverLookupLock)
            _serverPageHint = null;
        return (anyAnswered ? ServerLookupOutcome.NotListed : ServerLookupOutcome.Failed, null);
    }

    private async Task<(ServerLookupOutcome Outcome, ServerInfo? Server)> FindPrivateServerAsync(long placeId, string jobId)
    {
        if (string.IsNullOrEmpty(RobloxCookie.Get()))
            return (ServerLookupOutcome.SignedOut, null);
        if (ServerListRateLimited)
            return (ServerLookupOutcome.RateLimited, null);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_playerLifetimeCts.SafeToken());
        cts.CancelAfter(TimeSpan.FromSeconds(20L));
        string? cursor = null;
        bool anyAnswered = false;
        for (int page = 0; page < MaxPrivateServerPages; page++)
        {
            if (page > 0)
                await Task.Delay(ServerPageSpacing, cts.Token).ConfigureAwait(false);
            string url =
                $"https://games.roblox.com/v1/games/{placeId}/private-servers?limit=100&excludeFriendServers=false"
                + (string.IsNullOrEmpty(cursor) ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            RobloxApiResponse response = await RobloxCookie.SendGetAsync(url, cts.Token).ConfigureAwait(false);
            if (response.StatusCode == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cts.Token).ConfigureAwait(false);
                response = await RobloxCookie.SendGetAsync(url, cts.Token).ConfigureAwait(false);
            }
            if (response.RateLimited)
            {
                NoteServerListRateLimited(response.RetryAfter);
                return (ServerLookupOutcome.RateLimited, null);
            }
            if (response.StatusCode is 401 or 403)
                return (anyAnswered ? ServerLookupOutcome.NotListed : ServerLookupOutcome.SignedOut, null);
            if (!response.Succeeded || string.IsNullOrEmpty(response.Body))
                break;
            anyAnswered = true;
            NoteServerListAnswered();
            ServerListResponse? result;
            try
            {
                result = JsonSerializer.Deserialize<ServerListResponse>(response.Body, JsonOptions.CaseInsensitive);
            }
            catch (JsonException)
            {
                break;
            }
            ServerInfo? found = result?.Data?.FirstOrDefault(s => string.Equals(s.Id, jobId, StringComparison.OrdinalIgnoreCase));
            if (found != null)
                return (ServerLookupOutcome.Found, found);
            cursor = result?.NextPageCursor;
            if (string.IsNullOrEmpty(cursor))
                break;
        }
        return (anyAnswered ? ServerLookupOutcome.NotListed : ServerLookupOutcome.Failed, null);
    }

    private int CountPlayersFromLogs()
    {
        lock (_playerStateLock)
            return _activePlayerIds.Count;
    }

    public void Start()
    {
        if (!PlayerLoggingEnabled)
            App.Logger.WriteLine(
                "ActivityWatcher",
                "Player join/leave tracking is off. Roblox will not write those lines to its log. Enable it under Integrations to turn on the required FastFlag preset."
            );

        _ = StartAsync();
    }

    // Sober and Mocktail count as started seconds after their home screen is up, this follows it until the session takes over
    internal static async Task<string?> FollowLaunchAsync(bool expectGameJoin, CancellationToken token)
    {
        using ActivityWatcher watcher = new() { _followsLaunchOnly = true, ExpectGameJoin = expectGameJoin };
        await using CancellationTokenRegistration stop = token.Register(watcher._playerLifetimeCts.Cancel);
        await watcher.StartAsync().ConfigureAwait(false);
        return watcher.LogLocation;
    }

    private async Task StartAsync()
    {
        try
        {
            await RunAsync();
        }
        catch (OperationCanceledException) when (_playerLifetimeCts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("ActivityWatcher::Start", ex);
        }
        finally
        {
            StopLogWatcher();
            if (!_followsLaunchOnly)
                Overlays.OverlayHub.ReportHomeScreen(false);
        }
    }

    private static string[] GetClientLogDirectories()
    {
        List<string> candidates = [];
        if (Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesMocktail)
        {
            candidates.AddRange(Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.MocktailLogDirectories());
        }
        else if (Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesRosemary)
        {
            candidates.AddRange(Voidstrap.Platform.Linux.LinuxRosemary.LogDirectories());
        }
        else if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string soberData = Path.Combine(home, ".var", "app", "org.vinegarhq.Sober", "data", "sober");
            candidates.Add(Path.Combine(soberData, "appData", "logs"));
            candidates.Add(Path.Combine(soberData, "sober_logs"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add(Paths.RobloxLogs);
        }
        else
        {
            candidates.Add(Path.Combine(Paths.LocalAppData, "Roblox", "logs"));
        }

        return [.. candidates.Where(Directory.Exists)];
    }

    private static bool IsClientLogFile(FileInfo file)
    {
        return Voidstrap.Utility.Platform.UsesLinuxHost && !Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesRosemary
            ? file.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase)
                || file.Name.Contains("Player", StringComparison.OrdinalIgnoreCase)
            : file.Name.Contains("Player", StringComparison.OrdinalIgnoreCase)
                && !file.Name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase);
    }

    private async Task RunAsync()
    {
        CancellationToken token = _playerLifetimeCts.SafeToken();
        FileInfo? logFileInfo = null;
        if (!string.IsNullOrEmpty(LogLocation) && !File.Exists(LogLocation))
        {
            App.Logger.WriteWarning("ActivityWatcher::RunAsync", "The given log file is gone, searching for the current one");
            LogLocation = null!;
        }
        if (string.IsNullOrEmpty(LogLocation) && Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            logFileInfo = await WaitForLinuxLogAsync(token);
            if (logFileInfo == null)
            {
                return;
            }
            LogLocation = logFileInfo.FullName;
        }
        else if (string.IsNullOrEmpty(LogLocation))
        {
            App.Logger.WriteLine("ActivityWatcher::RunAsync", "Opening Roblox log file...");
            while (!IsDisposed && !token.IsCancellationRequested)
            {
                string[] logDirectories = GetClientLogDirectories();
                if (logDirectories.Length == 0)
                {
                    if (!await WaitAsync(1500, token))
                        return;
                    continue;
                }
                FileInfo? fileInfo = (
                    from x in logDirectories.SelectMany(static directory => new DirectoryInfo(directory).GetFiles())
                    where IsClientLogFile(x) && x.CreationTime <= DateTime.Now
                    orderby x.CreationTime descending
                    select x
                ).FirstOrDefault();
                if (fileInfo == null)
                {
                    if (!await WaitAsync(1500, token))
                        return;
                    continue;
                }
                logFileInfo = fileInfo;
                bool fromThisLaunch =
                    !OperatingSystem.IsMacOS()
                    || logFileInfo.CreationTimeUtc >= (_macProcessStartedUtc?.AddSeconds(-1.0) ?? _createdUtc.AddSeconds(-8.0));
                if (fromThisLaunch && (_macProcessStartedUtc.HasValue || logFileInfo.CreationTime.AddSeconds(15.0) > DateTime.Now))
                {
                    LogLocation = logFileInfo.FullName;
                    break;
                }
                App.Logger.WriteLine(
                    "ActivityWatcher::RunAsync",
                    "Could not find recent enough log file, waiting... (newest is " + logFileInfo.Name + ")"
                );
                if (!await WaitAsync(1500, token))
                    return;
            }
            if (IsDisposed || logFileInfo == null)
            {
                return;
            }
        }
        else
        {
            logFileInfo = new FileInfo(LogLocation);
        }
        if (NativeLogTail.Open(logFileInfo.FullName, LogMarkers) is NativeLogTail nativeTail)
        {
            await Task.Factory.StartNew(
                () => RunNative(nativeTail, token),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );
            return;
        }
        FileStream fileStream;
        try
        {
            fileStream = logFileInfo.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("ActivityWatcher::RunAsync", "Failed to open log: " + ex.Message);
            return;
        }
        App.Logger.WriteLine("ActivityWatcher::RunAsync", "Opened " + LogLocation);
        StartLogWatcher(logFileInfo);
        RaiseEvent(OnLogOpen, "OnLogOpen");
        StreamReader streamReader = new StreamReader(fileStream);
        LogLineReader lines = new(streamReader);
        try
        {
            while (!IsDisposed && !token.IsCancellationRequested)
            {
                string? text;
                try
                {
                    text = await lines.NextAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex2)
                {
                    App.Logger.WriteWarning("ActivityWatcher::RunAsync", "Read failed: " + ex2.Message);
                    break;
                }
                if (text == null)
                {
                    if (fileStream.Length < fileStream.Position)
                    {
                        LeaveHomeScreen();
                        fileStream.Seek(0, SeekOrigin.Begin);
                        streamReader.DiscardBufferedData();
                        lines = new LogLineReader(streamReader);
                        App.Logger.WriteLine("ActivityWatcher::RunAsync", "The Roblox log started over, reading it again from the top");
                        continue;
                    }
                    if (NewerLinuxLog(File.GetLastWriteTimeUtc(fileStream.SafeFileHandle)) is FileInfo replacement)
                    {
                        try
                        {
                            FileStream reopened = replacement.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            streamReader.Dispose();
                            fileStream = reopened;
                            streamReader = new StreamReader(fileStream);
                            lines = new LogLineReader(streamReader);
                            LogLocation = replacement.FullName;
                            StopLogWatcher();
                            StartLogWatcher(replacement);
                            App.Logger.WriteLine("ActivityWatcher::RunAsync", "The selected player runtime started a new log, now reading " + LogLocation);
                            CloseSessionForNewLinuxLog();
                            continue;
                        }
                        catch (Exception ex)
                        {
                            App.Logger.WriteWarning("ActivityWatcher::RunAsync", "Could not open the new player runtime log: " + ex.Message);
                        }
                    }
                    ReportHomeScreen();
                    try
                    {
                        await _logSignal.WaitAsync(ReadDelay, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                }
                else
                {
                    try
                    {
                        ReadLogEntry(text);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteException("ActivityWatcher::RunAsync", ex);
                    }
                }
            }
        }
        finally
        {
            streamReader.Dispose();
        }
    }

    private void RunNative(NativeLogTail tail, CancellationToken token)
    {
        const string LOG_IDENT = "ActivityWatcher::RunNative";
        int failedReads = 0;
        bool caughtUp = false;
        try
        {
            using CancellationTokenRegistration stop = token.Register(() => Volatile.Read(ref tail).Stop());
            App.Logger.WriteLine(LOG_IDENT, "Opened " + LogLocation + " with the native reader");
            RaiseEvent(OnLogOpen, "OnLogOpen");
            while (!IsDisposed && !token.IsCancellationRequested)
            {
                NativeLogTail.Result result = tail.Wait(
                    ReadsFast ? FastReadDelay : NativeReadInterval,
                    !caughtUp ? TimeSpan.Zero
                        : FollowsHomeScreen ? HomeScreenReadDelay
                        : IdleReadDelay,
                    out string? text
                );
                if (IsDisposed || token.IsCancellationRequested)
                    return;
                if (result == NativeLogTail.Result.Failed)
                {
                    failedReads++;
                    if (failedReads == 1)
                        App.Logger.WriteWarning(LOG_IDENT, "The Roblox log could not be read, trying again");
                    if (failedReads == MaxFailedReads)
                    {
                        App.Logger.WriteWarning(LOG_IDENT, "The Roblox log still cannot be read, giving up on it");
                        return;
                    }
                    token.WaitHandle.WaitOne(IdleReadDelay);
                    continue;
                }
                failedReads = 0;
                caughtUp = result == NativeLogTail.Result.Idle;
                if (result == NativeLogTail.Result.Line && text != null)
                {
                    try
                    {
                        ReadLogEntry(text);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteException(LOG_IDENT, ex);
                    }
                    continue;
                }
                if (result == NativeLogTail.Result.Restarted)
                {
                    LeaveHomeScreen();
                    App.Logger.WriteLine(LOG_IDENT, "The Roblox log started over, reading it again from the top");
                    continue;
                }
                if (
                    IsLinuxLogScanDue
                    && NewerLinuxLog(tail.LastWriteTimeUtc) is FileInfo replacement
                    && NativeLogTail.Open(replacement.FullName, LogMarkers) is NativeLogTail reopened
                )
                {
                    Interlocked.Exchange(ref tail, reopened).Dispose();
                    LogLocation = replacement.FullName;
                    App.Logger.WriteLine(LOG_IDENT, "The selected player runtime started a new log, now reading " + LogLocation);
                    CloseSessionForNewLinuxLog();
                    caughtUp = false;
                    continue;
                }
                ReportHomeScreen();
            }
        }
        catch (ObjectDisposedException) when (IsDisposed) { }
        finally
        {
            tail.Dispose();
        }
    }

    private async Task<FileInfo?> WaitForLinuxLogAsync(CancellationToken token)
    {
        DateTime threshold = _createdUtc.AddSeconds(-5);
        bool reported = false;
        App.Logger.WriteLine("ActivityWatcher::WaitForLinuxLogAsync", "Opening Roblox log file...");
        while (!IsDisposed && !token.IsCancellationRequested)
        {
            FileInfo? newest = FindNewestLinuxLog(threshold, out _);
            if (newest != null)
            {
                return newest;
            }
            if (!reported)
            {
                reported = true;
                App.Logger.WriteLine(
                    "ActivityWatcher::WaitForLinuxLogAsync",
                    Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesMocktail
                        ? "Waiting for Mocktail to write the Roblox session log"
                        : Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesRosemary
                            ? "Waiting for Roblox to write its log in the Rosemary prefix"
                            : "Waiting for Sober to write its log"
                );
            }
            if (!await WaitAsync(_followsLaunchOnly ? 250 : 1500, token))
            {
                return null;
            }
        }
        return null;
    }

    private static FileInfo ResolveLogTarget(FileInfo file)
    {
        try
        {
            if (file.LinkTarget != null && file.ResolveLinkTarget(true) is FileInfo target)
            {
                return target;
            }
        }
        catch (IOException) { }
        return file;
    }

    private static FileInfo? FindNewestLinuxLog(DateTime threshold, out bool fromSelectedRuntime)
    {
        FileInfo? newest = null;
        fromSelectedRuntime = false;
        foreach (string directory in GetClientLogDirectories())
        {
            bool selectedRuntimeDirectory = IsSelectedRuntimeLogDirectory(directory);
            foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles())
            {
                if (!IsClientLogFile(file))
                {
                    continue;
                }
                FileInfo target = ResolveLogTarget(file);
                if (!target.Exists || target.LastWriteTimeUtc < threshold)
                {
                    continue;
                }
                bool better =
                    newest == null
                    || selectedRuntimeDirectory && !fromSelectedRuntime
                    || selectedRuntimeDirectory == fromSelectedRuntime && target.LastWriteTimeUtc > newest.LastWriteTimeUtc;
                if (better)
                {
                    newest = target;
                    fromSelectedRuntime = selectedRuntimeDirectory;
                }
            }
        }
        return newest;
    }

    private static bool IsSelectedRuntimeLogDirectory(string? directory)
    {
        if (Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesMocktail)
            return Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.MocktailLogDirectories().Contains(directory, StringComparer.Ordinal);
        if (Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesRosemary)
            return Voidstrap.Platform.Linux.LinuxRosemary.LogDirectories().Contains(directory, StringComparer.Ordinal);
        return string.Equals(Path.GetFileName(directory), "sober_logs", StringComparison.Ordinal);
    }

    private bool IsLinuxLogScanDue => Voidstrap.Utility.Platform.UsesLinuxHost && Environment.TickCount64 >= _nextLogScan;

    private FileInfo? NewerLinuxLog(DateTime currentWriteUtc)
    {
        if (!IsLinuxLogScanDue)
        {
            return null;
        }
        _nextLogScan = Environment.TickCount64 + 2000;
        try
        {
            FileInfo? best = FindNewestLinuxLog(_createdUtc.AddSeconds(-5), out bool fromSelectedRuntime);
            if (best == null)
            {
                return null;
            }
            bool differs = !string.Equals(best.FullName, LogLocation, StringComparison.Ordinal);
            if (differs && fromSelectedRuntime && !IsSelectedRuntimeLogDirectory(Path.GetDirectoryName(LogLocation)))
            {
                return best;
            }
            return best.LastWriteTimeUtc - currentWriteUtc > TimeSpan.FromSeconds(2) ? best : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void CloseSessionForNewLinuxLog()
    {
        LeaveHomeScreen();
        _teleportMarker = false;
        _reservedTeleportMarker = false;
        _teleportDisconnectPending = false;
        if (Data.PlaceId == 0L)
        {
            return;
        }
        if (!InGame)
        {
            App.Logger.WriteLine(
                "ActivityWatcher::CloseSessionForNewLinuxLog",
                "Sober restarted before the join finished (" + Data.JobId + "), waiting for the next join"
            );
            ResetData();
            FrameGeneration.FrameGenManager.OnGameLeave();
            return;
        }
        App.Logger.WriteLine(
            "ActivityWatcher::CloseSessionForNewLinuxLog",
            "Sober restarted during the game, closing the previous session (" + Data.JobId + ")"
        );
        InGameResolution.Restore();
        SaveCompletedSession();
        InGame = false;
        ResetData();
        FrameGeneration.FrameGenManager.OnGameLeave();
        RaiseEvent(OnGameLeave, "OnGameLeave");
    }

    private void CompleteGameLeave()
    {
        bool wasInGame = InGame;
        bool wasJoining = Data.PlaceId > 0;
        if (!_teleportMarker)
            InGameResolution.Restore();
        if (wasInGame)
        {
            App.Logger.WriteLine("ActivityWatcher::CompleteGameLeave", "Disconnected from Game (" + Data.JobId + ")");
            SaveCompletedSession();
        }
        InGame = false;
        ResetData();
        if (!_teleportMarker)
            FrameGeneration.FrameGenManager.OnGameLeave();
        if (wasInGame || wasJoining)
            RaiseEvent(OnGameLeave, "OnGameLeave");
    }

    internal void FinishSession()
    {
        if (InGame && Data.PlaceId > 0 && !Data.TimeLeft.HasValue)
            SaveCompletedSession();
    }

    private void SaveCompletedSession()
    {
        ActivityData session = Data;
        session.TimeLeft = DateTime.Now;
        PlaySessionLog.Record(session);
        lock (History)
        {
            History.Insert(0, session);
            while (History.Count > MaxHistoryEntries)
                History.RemoveAt(History.Count - 1);
        }
    }

    private void StopLogWatcher()
    {
        FileSystemWatcher? watcher = Interlocked.Exchange(ref _logWatcher, null);
        if (watcher == null)
            return;

        watcher.Changed -= OnLogChanged;
        watcher.Error -= OnLogWatcherError;
        watcher.Dispose();
    }

    private void StartLogWatcher(FileInfo logFileInfo)
    {
        const string LOG_IDENT = "ActivityWatcher::StartLogWatcher";

        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(logFileInfo.DirectoryName!, logFileInfo.Name)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += OnLogChanged;
            watcher.Error += OnLogWatcherError;
            watcher.EnableRaisingEvents = true;
            _logWatcher = watcher;
        }
        catch (Exception ex)
        {
            if (watcher != null)
            {
                watcher.Changed -= OnLogChanged;
                watcher.Error -= OnLogWatcherError;
                watcher.Dispose();
            }
            App.Logger.WriteWarning(LOG_IDENT, "Log change notifications unavailable: " + ex.Message);
        }
    }

    private void OnLogWatcherError(object sender, ErrorEventArgs e)
    {
        const string LOG_IDENT = "ActivityWatcher::OnLogWatcherError";
        App.Logger.WriteWarning(LOG_IDENT, "The Roblox log watch hit an error: " + e.GetException().Message);
        SignalLogChange();
    }

    private void OnLogChanged(object sender, FileSystemEventArgs e) => SignalLogChange();

    private void SignalLogChange()
    {
        lock (_logSignalGate)
        {
            if (IsDisposed || _logSignal.CurrentCount != 0)
                return;
            _logSignal.Release();
        }
    }

    private static async Task<bool> WaitAsync(int milliseconds, CancellationToken token)
    {
        try
        {
            await Task.Delay(milliseconds, token);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
    }

    private void RecordServerPrefix(string entry)
    {
        if (!TryParseServerStart(entry, out DateTimeOffset serverStarted))
        {
            App.Logger.WriteWarning("ActivityWatcher::RecordServerPrefix", "Server log prefix did not contain a start time: " + entry.Trim());
            return;
        }
        Data.ServerStartedUtc = serverStarted;
        App.Logger.WriteLine(
            "ActivityWatcher::RecordServerPrefix",
            $"Server {Data.JobId} process started at {serverStarted.UtcDateTime:yyyy'/'MM'/'dd HH:mm:ss} UTC, from the server log prefix"
        );
    }

    private void LeaveHomeScreen()
    {
        _homeScreenSince = 0;
        if (_logCaughtUp)
            Overlays.OverlayHub.ReportHomeScreen(false);
    }

    // Older lines say nothing about what Roblox shows now, so this waits until every line is read
    private void ReportHomeScreen()
    {
        _logCaughtUp = true;
        bool joinExpected = ExpectGameJoin && Environment.TickCount64 - _homeScreenSince < ExpectedJoinMilliseconds;
        Overlays.OverlayHub.ReportHomeScreen(_homeScreenSince != 0 && !joinExpected);
    }

    private void ReadLogEntry(string entry)
    {
        if (entry.Contains(HomeStageEntry, StringComparison.Ordinal) || entry.Contains(HomeResumedEntry, StringComparison.Ordinal))
        {
            _homeScreenSince = Environment.TickCount64;
            return;
        }
        if (entry.Contains(GameLaunchEntry, StringComparison.Ordinal) || entry.Contains(AppStageEntry, StringComparison.Ordinal))
        {
            if (entry.Contains(GameLaunchEntry, StringComparison.Ordinal))
                ExpectGameJoin = false;
            LeaveHomeScreen();
            return;
        }
        if (_followsLaunchOnly)
            return;
        if (entry.Contains(GameLeavingEntry))
        {
            App.Logger.WriteLine("ActivityWatcher::ReadLogEntry", "User is back into the desktop app");
            _teleportMarker = false;
            _reservedTeleportMarker = false;
            _teleportDisconnectPending = false;
            CompleteGameLeave();
            RaiseEvent(OnAppClose, "OnAppClose");
            return;
        }
        if (entry.Contains(GameDisconnectedEntry))
        {
            if (_teleportDisconnectPending)
            {
                _teleportDisconnectPending = false;
                return;
            }
            if (InGame || Data.PlaceId > 0)
                CompleteGameLeave();
            return;
        }
        if (entry.Contains(GameJoiningEntry, StringComparison.Ordinal))
        {
            Match joining = JoiningGamePattern.Match(entry);
            if (!joining.Success || !long.TryParse(joining.Groups[2].Value, out long nextPlace) || nextPlace <= 0)
                return;
            ExpectGameJoin = false;
            LeaveHomeScreen();
            if (Data.PlaceId == nextPlace && string.Equals(Data.JobId, joining.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                return;
            if (InGame)
            {
                _teleportMarker = true;
                _teleportDisconnectPending = true;
                CompleteGameLeave();
            }
            else if (Data.PlaceId > 0)
                ResetData();
        }
        if (entry.Contains(GameJoinSnapshotEntry, StringComparison.Ordinal))
            _teleportDisconnectPending = false;
        if (Data.PlaceId != 0L && entry.Contains(GameServerPrefixEntry))
        {
            RecordServerPrefix(entry);
            return;
        }
        if (!InGame && Data.PlaceId == 0L)
        {
            if (!entry.Contains(GameJoiningEntry))
            {
                return;
            }
            Match match = JoiningGamePattern.Match(entry);
            if (match.Success && long.TryParse(match.Groups[2].Value, out long placeId) && placeId > 0)
            {
                InGame = false;
                Data.PlaceId = placeId;
                Data.JobId = match.Groups[1].Value;
                Data.LocalPlaySessionKey = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(LogLocation) + "\n" + entry)));
                string joinAddress = match.Groups[3].Value;
                Data.MachineAddress = VoidstrapMatchmaker.IsPrivateIp(joinAddress) ? string.Empty : joinAddress;
                if (_teleportMarker)
                {
                    Data.IsTeleport = true;
                    _teleportMarker = false;
                }
                if (_reservedTeleportMarker)
                {
                    Data.ServerType = ServerType.Reserved;
                    _reservedTeleportMarker = false;
                }
                else if (ExpectPrivateJoin && !Data.IsTeleport)
                {
                    Data.ServerType = ServerType.Private;
                }
                ExpectPrivateJoin = false;
                string message = "Joining Game (" + Data.JobId + ")";
                App.Logger.WriteLine("ActivityWatcher::ReadLogEntry", message);
                PublishLaunchStatus(message);
                FrameGeneration.FrameGenManager.OnGameJoinStarting();
                RaiseEvent(OnGameJoining, "OnGameJoining");
            }
        }
        else if (!InGame && Data.PlaceId != 0L)
        {
            if (entry.Contains(GameJoiningUniverseEntry))
            {
                Match referralMatch = ReferralPagePattern.Match(entry);
                if (referralMatch.Groups.Count == 2)
                {
                    string value = referralMatch.Groups[1].Value;
                    if (
                        Data.ServerType != ServerType.Reserved
                        && (
                            value.Contains("RequestPrivateGame", StringComparison.OrdinalIgnoreCase)
                            || value.Contains("GameDetailPageJSHybridEvent", StringComparison.OrdinalIgnoreCase)
                        )
                    )
                    {
                        Data.ServerType = ServerType.Private;
                    }
                }
                Match universeMatch = JoiningUniverseIdPattern.Match(entry);
                Match userMatch = JoiningUserIdPattern.Match(entry);
                if (!universeMatch.Success || !long.TryParse(universeMatch.Groups[1].Value, out long universeId) || universeId <= 0)
                {
                    return;
                }
                Data.UniverseId = universeId;
                if (userMatch.Success && long.TryParse(userMatch.Groups[1].Value, out long userId))
                    Data.UserId = userId;
                lock (History)
                {
                    if (History.Count > 0)
                    {
                        ActivityData activityData = History[0];
                        if (Data.UniverseId == activityData.UniverseId && Data.IsTeleport)
                        {
                            Data.RootActivity = activityData.RootActivity ?? activityData;
                        }
                    }
                }
            }
            else if (entry.Contains(GameJoiningUDMUXEntry))
            {
                Match addressMatch = UdmuxAddressPattern.Match(entry);
                if (addressMatch.Success)
                {
                    string udmuxAddress = addressMatch.Groups[1].Value;
                    string rccAddress = addressMatch.Groups[2].Value;
                    string routable = !VoidstrapMatchmaker.IsPrivateIp(udmuxAddress)
                        ? udmuxAddress
                        : (!VoidstrapMatchmaker.IsPrivateIp(rccAddress) ? rccAddress : string.Empty);
                    if (routable.Length != 0)
                        Data.MachineAddress = routable;
                    else if (!Data.MachineAddressValid)
                        Data.MachineAddress = string.Empty;
                    App.Logger.WriteLine(
                        "ActivityWatcher::ReadLogEntry",
                        $"Server uses UDMUX, public address {udmuxAddress}, RCC address {rccAddress}"
                    );
                    PublishLaunchStatus("Joining Server (" + (Data.MachineAddressValid ? Data.MachineAddress : udmuxAddress) + ")");
                }
            }
            else if (
                entry.Contains(GameJoinedEntry)
                || entry.Contains(GameJoinSnapshotEntry)
                || (entry.Contains(GameLoadedEntry) && !entry.Contains("\"place_id\":\"0\""))
            )
            {
                string message2 = "Confirmed game join (JobId = " + Data.JobId + ")";
                App.Logger.WriteLine("ActivityWatcher::ReadLogEntry", message2);
                PublishLaunchStatus(message2);
                InGame = true;
                Data.TimeJoined = DateTime.Now;
                if (Data.RootActivity is { UserId: > 0 } root && root.UserId == Data.UserId)
                    Data.LocalPlaySessionKey = root.LocalPlaySessionKey ?? PlayTimeStore.GetSessionKey(root);
                InGameResolution.OnGameJoined(Data.PlaceId, Data.UniverseId);
                FrameGeneration.FrameGenManager.OnGameJoinConfirmed();
                RecordPlayerEvent("added", Data.UserId, null);
                RaiseEvent(OnGameJoin, "OnGameJoin");
            }
        }
        else
        {
            if (!InGame || Data.PlaceId == 0L)
            {
                return;
            }
            if (entry.Contains(GameTeleportEntry))
            {
                _teleportMarker = true;
                App.Logger.WriteLine("ActivityWatcher::ReadLogEntry", "Initiating teleport (" + Data.JobId + ")");
                FrameGeneration.FrameGenManager.OnGameJoinStarting();
                Match joinTypeMatch = TeleportJoinTypePattern.Match(entry);
                if (joinTypeMatch.Success && int.TryParse(joinTypeMatch.Groups[1].Value, out var result))
                {
                    ServerSessionJoinType serverSessionJoinType = (ServerSessionJoinType)result;
                    App.Logger.WriteLine("ActivityWatcher::ReadLogEntry", $"Teleport JoinTypeId = {result} ({serverSessionJoinType})");
                    if (serverSessionJoinType is ServerSessionJoinType.NewGamePrivateGame or ServerSessionJoinType.SpecificPrivateGame)
                    {
                        _reservedTeleportMarker = true;
                    }
                }
            }
            else if (
                entry.Contains(SdkGameMessageEntry, StringComparison.Ordinal) || entry.Contains(GameMessageEntry, StringComparison.Ordinal)
            )
            {
                Match rpcMatch = RpcPayloadPattern.Match(entry);
                if (!rpcMatch.Success || rpcMatch.Groups.Count != 2)
                {
                    return;
                }
                string payload = rpcMatch.Groups[1].Value.Trim();
                bool windowMessage = payload.Contains("Window", StringComparison.Ordinal);
                if (!windowMessage && !TakeRpcSlot())
                {
                    return;
                }
                Message? rpcMessage;
                try
                {
                    rpcMessage = JsonSerializer.Deserialize<Message>(payload);
                }
                catch
                {
                    return;
                }
                if (rpcMessage == null || (windowMessage && !WindowController.Handles(rpcMessage.Command) && !TakeRpcSlot()))
                {
                    return;
                }
                if (rpcMessage.Command == "SetLaunchData")
                {
                    if (rpcMessage.Data.ValueKind != JsonValueKind.String)
                    {
                        return;
                    }
                    string? text = rpcMessage.Data.GetString();
                    if (text == null || text.Length > 200)
                    {
                        return;
                    }
                    Data.RPCLaunchData = text;
                }
                else if (rpcMessage.Command == "SetRichPresence" && rpcMessage.Data.ValueKind != JsonValueKind.Object)
                {
                    return;
                }
                RaiseEvent(OnRPCMessage, rpcMessage, "OnRPCMessage");
            }
            else if (entry.Contains(GamePlayerDiscoveryEntry, StringComparison.Ordinal))
            {
                Match added = PlayerAddedRegex.Match(entry);
                if (added.Success && long.TryParse(added.Groups["id"].Value, out long addedId))
                {
                    RecordPlayerEvent("added", addedId, null);
                    return;
                }
                Match removed = PlayerRemovedRegex.Match(entry);
                if (removed.Success && long.TryParse(removed.Groups["id"].Value, out long removedId))
                    RecordPlayerEvent("removed", removedId, null);
            }
            else if (entry.Contains(GamePlayerJoinLeaveEntry))
            {
                Match playerMatch = PlayerJoinLeavePattern.Match(entry);
                if (playerMatch.Groups.Count == 4)
                {
                    if (long.TryParse(playerMatch.Groups[3].Value, out long userId))
                        RecordPlayerEvent(playerMatch.Groups[1].Value, userId, playerMatch.Groups[2].Value);
                }
            }
            else if (entry.Contains(GameMessageLogEntry))
            {
                Match chatMatch = ChatMessagePattern.Match(entry);
                if (chatMatch.Groups.Count == 2)
                {
                    ActivityData.UserMessage userMessage = new ActivityData.UserMessage
                    {
                        Message = chatMatch.Groups[1].Value,
                        Time = DateTime.Now,
                    };
                    AddBounded(Data.MessageLogs, _nextMessageLogId++, userMessage, MaxMessageLogEntries);
                    RaiseEvent(OnNewMessageRequest, userMessage, "OnNewMessageRequest");
                }
            }
        }
    }

    private bool TakeRpcSlot()
    {
        DateTime now = DateTime.Now;
        if ((now - _rpcWindowStarted).TotalSeconds >= 1.0)
        {
            _rpcWindowStarted = now;
            _rpcMessagesInWindow = 0;
        }
        return ++_rpcMessagesInWindow <= MaxRpcMessagesPerSecond;
    }

    private void RecordPlayerEvent(string type, long userId, string? username)
    {
        if (userId <= 0 || !InGame)
            return;
        bool added = string.Equals(type, "added", StringComparison.OrdinalIgnoreCase);
        lock (_playerStateLock)
        {
            if (added)
            {
                if (!_activePlayerIds.Add(userId))
                    return;
            }
            else if (!_activePlayerIds.Remove(userId))
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(username) && _playerNameCache.TryGetValue(userId, out string? cached))
                username = cached;
            else if (!string.IsNullOrWhiteSpace(username))
                CachePlayerName(userId, username);
        }
        ActivityData.UserLog userLog = new ActivityData.UserLog
        {
            Type = added ? "Joined" : "Left",
            Username = string.IsNullOrWhiteSpace(username) ? "User " + userId : username,
            UserId = userId.ToString(),
            Time = DateTime.Now,
        };
        AddBounded(Data.PlayerLogs, _nextPlayerLogId++, userLog, MaxPlayerLogEntries);
        RaiseEvent(OnNewPlayerRequest, userLog, "OnNewPlayerRequest");
        if (string.IsNullOrWhiteSpace(username) && Interlocked.Increment(ref _pendingPlayerLookups) <= 128)
            _ = ResolvePlayerNameAsync(userId, userLog, _playerSessionGeneration);
        else if (string.IsNullOrWhiteSpace(username))
            Interlocked.Decrement(ref _pendingPlayerLookups);
    }

    private void CachePlayerName(long userId, string username)
    {
        _playerNameCache[userId] = username;
        while (_playerNameCache.Count > 512)
        {
            long oldest = _playerNameCache.Keys.First();
            _playerNameCache.Remove(oldest);
        }
    }

    private async Task ResolvePlayerNameAsync(long userId, ActivityData.UserLog userLog, int generation)
    {
        try
        {
            await _playerNameSemaphore.WaitAsync(_playerLifetimeCts.SafeToken()).ConfigureAwait(false);
            try
            {
                string? cached;
                lock (_playerStateLock)
                    _playerNameCache.TryGetValue(userId, out cached);
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    UpdatePlayerLogName(userLog, cached, generation);
                    return;
                }
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_playerLifetimeCts.SafeToken());
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                using HttpResponseMessage response = await App
                    .HttpClient.GetAsync("https://users.roblox.com/v1/users/" + userId, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return;
                using JsonDocument document = JsonDocument.Parse(
                    await Voidstrap.Utility.Http.ReadStringBoundedAsync(response.Content, 1048576, timeout.Token).ConfigureAwait(false)
                );
                if (!document.RootElement.TryGetProperty("name", out JsonElement nameElement))
                    return;
                string? name = nameElement.GetString();
                if (string.IsNullOrWhiteSpace(name))
                    return;
                lock (_playerStateLock)
                    CachePlayerName(userId, name);
                UpdatePlayerLogName(userLog, name, generation);
            }
            finally
            {
                _playerNameSemaphore.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("ActivityWatcher::ResolvePlayerName", ex);
        }
        finally
        {
            Interlocked.Decrement(ref _pendingPlayerLookups);
        }
    }

    private void UpdatePlayerLogName(ActivityData.UserLog userLog, string name, int generation)
    {
        if (generation != Volatile.Read(ref _playerSessionGeneration) || IsDisposed)
            return;

        userLog.Username = name;
        RaiseEvent(OnPlayerLogUpdated, userLog, "OnPlayerLogUpdated");
    }

    private void ResetData()
    {
        Interlocked.Increment(ref _playerSessionGeneration);
        lock (_playerStateLock)
            _activePlayerIds.Clear();
        Data = new ActivityData();
        _nextPlayerLogId = 0;
        _nextMessageLogId = 0;
    }

    private static void AddBounded<T>(Dictionary<int, T> entries, int key, T value, int limit)
    {
        lock (entries)
        {
            entries[key] = value;
            if (entries.Count > limit)
                entries.Remove(key - limit);
        }
    }

    public void Dispose()
    {
        lock (_logSignalGate)
        {
            if (IsDisposed)
                return;
            IsDisposed = true;
        }
        _playerLifetimeCts.Cancel();
        StopLogWatcher();
        InGameResolution.Restore();
        OnGameJoin = null;
        OnGameJoining = null;
        OnGameLeave = null;
        OnLogOpen = null;
        OnAppClose = null;
        OnNewPlayerRequest = null;
        OnPlayerLogUpdated = null;
        OnNewMessageRequest = null;
        OnRPCMessage = null;
        lock (History)
        {
            History.Clear();
        }
        ResetData();
        _playerLifetimeCts.Dispose();
        _logSignal.Dispose();
        GC.SuppressFinalize(this);
    }

    [GeneratedRegex("playerAdded:\\s*userId=(?<id>[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PlayerAddedRegex { get; }

    [GeneratedRegex(
        "(?:playerRemoving:\\s*userId=|Purging (?:social counterparties|age group|compatibility tokens) for player\\s+)(?<id>[0-9]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex PlayerRemovedRegex { get; }
}
