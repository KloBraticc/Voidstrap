using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DiscordRPC;
using DiscordRPC.Message;
using Voidstrap.Enums;
using Voidstrap.Extensions;
using Voidstrap.Models.Entities;
using Voidstrap.Models.VoidstrapRPC;
using Voidstrap.Utility;

namespace Voidstrap.Integrations;

public partial class DiscordRichPresence : IDisposable
{
    private sealed class OriginalSnapshot
    {
        public string? Details;

        public string? State;

        public string? SmallImageKey;

        public string? SmallImageText;

        public string? LargeImageKey;

        public string? LargeImageText;
    }

    private const string LOG_IDENT = "DiscordRichPresence";

    private static string IdleDetailsText => Voidstrap.Utility.RpcText.Mark("Inside") + " " + Voidstrap.Utility.Branding.Name;

    private static string IdleStateText => Voidstrap.Utility.RpcText.Mark("Browsing Roblox");

    private static readonly string LoadingState = Voidstrap.Utility.RpcText.Mark("Loading game");

    private static readonly TimeSpan LoadingTimeout = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan LoadingGrace = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan StaleDelay = TimeSpan.FromSeconds(6);

    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(25);

    private const int MaxStaleRepeats = 2;

    private DateTime _loadingSinceUtc;

    private bool _loadingExpired;

    private string? _sentText;

    private string? _shownText;

    private int _staleRepeatsLeft;

    private DateTime _settleDueUtc = DateTime.MaxValue;

    private static readonly string? LaunchStatusFile = Environment.GetEnvironmentVariable("VOIDSTRAP_STATUS_FILE");

    private static readonly ConcurrentDictionary<long, (string Name, string Creator, DateTime Expires)> PlaceNames = new();

    public static readonly Dictionary<string, (string Name, string Url)> IdleIconPresets = new Dictionary<string, (string, string)>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["blue"] = (
            "Blue Logo",
            "https://upload.wikimedia.org/wikipedia/commons/thumb/f/f2/Roblox_%282025%29_%28App_Icon%29.svg/250px-Roblox_%282025%29_%28App_Icon%29.svg.png"
        ),
        ["black"] = (
            "Black Logo",
            "https://devforum-uploads.s3.dualstack.us-east-2.amazonaws.com/uploads/original/5X/c/4/c/2/c4c28132e4907f73ea0430d18d769c06276e39cc.png"
        ),
        ["old"] = (
            "2009-2011 Logo",
            "https://static.wikia.nocookie.net/logopedia/images/b/b7/ROBLOX_2006-2009.svg/revision/latest/scale-to-width-down/1000?cb=20250403121056"
        ),
    };

    private readonly object _clientGate = new object();

    private DiscordRpcClient? _rpcClient;

    private DateTime _connectRetryAtUtc;

    private readonly ActivityWatcher _activityWatcher;

    private readonly ConcurrentQueue<Message> _messageQueue = new ConcurrentQueue<Message>();

    private readonly SemaphoreSlim _updateLock = new SemaphoreSlim(1, 1);

    private readonly CancellationTokenSource _lifetimeCancellation = new CancellationTokenSource();

    private readonly CancellationToken _lifetimeToken;

    private readonly DateTime _sessionStart = DateTime.UtcNow;

    private DiscordRPC.RichPresence? _currentPresence;

    private OriginalSnapshot? _originalSnapshot;

    private bool _visible = true;

    private bool _userVisible = true;

    private bool _studioSuppressed;

    private Timer? _studioWatchTimer;

    private bool _disposed;

    private DateTime _lastPresenceUpdate = DateTime.MinValue;

    private DiscordRPC.RichPresence? _pendingPresence;

    private string? _lastPresenceSignature;
    private string? _lastSentPresenceSignature;

    private readonly TimeSpan _updateCooldown = TimeSpan.FromSeconds(5L);

    private Timer? _refreshTimer;

    private Timer? _partyTimer;

    private int _partyPolling;

    private int _partyPlaying;

    private volatile string? _gameActivityName;

    private string _partyJobId = string.Empty;

    private int _partyMax;

    private readonly EventHandler _onGameJoinHandler;

    private readonly EventHandler _onGameLeaveHandler;

    private readonly EventHandler<Message> _onRpcMessageHandler;

    private int _joinPresenceUpdatePending;

    private int _updatePending;

    private int _cachedFlagCount = -1;

    private DateTime _cachedFlagsAtUtc = DateTime.MinValue;

    private long _cachedFlagsFileSize = -1L;

    private int _flushScheduled;

    private readonly object _activityGate = new object();
    private CancellationTokenSource? _gameCancellation;
    private int _activityRevision;

    private const int MaxGameMessages = 64;

    private const ulong MaxUnixSeconds = 32503680000UL;

    private readonly List<Message> _gameMessages = new List<Message>();

    private bool _gamePresenceActive;

    private ActivityData? _enrichedActivity;

    private ActivityData? _nameRetryActivity;

    private string? _enrichedLocation;

    private string _enrichedLargeImage = string.Empty;

    private string? _enrichedSmallKey;

    private string? _enrichedSmallText;

    private volatile bool _linuxStudioRunning;

    private int _linuxStudioProbeActive;

    private void ClearGameMessages()
    {
        lock (_activityGate)
        {
            _gameMessages.Clear();
            _messageQueue.Clear();
        }
    }

    private void OnGameJoining(object? sender, EventArgs e)
    {
        ClearGameMessages();
        ResetGameRequests();
        PublishLoadingPresence();
        _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
    }

    private void OnGameJoined(object? sender, EventArgs e)
    {
        ResetGameRequests();
        Interlocked.Exchange(ref _joinPresenceUpdatePending, 1);
        _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
    }

    private void OnGameLeft(object? sender, EventArgs e)
    {
        ClearGameMessages();
        ResetGameRequests();
        if (_activityWatcher.IsTeleporting)
        {
            PublishLoadingPresence();
            return;
        }
        Interlocked.Exchange(ref _joinPresenceUpdatePending, 0);
        _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
    }

    private void OnGameRpcMessage(object? sender, Message message) => ProcessRPCMessage(message);

    private void ResetGameRequests()
    {
        lock (_activityGate)
        {
            _activityRevision++;
            _loadingExpired = false;
            _gameActivityName = null;
            _gameCancellation?.Cancel();
            _gameCancellation?.Dispose();
            _gameCancellation = _disposed ? null : CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        }
    }

    private bool IsCurrentActivity(ActivityData activity, int revision)
    {
        return !_disposed && revision == _activityRevision && _activityWatcher.InGame && ReferenceEquals(activity, _activityWatcher.Data);
    }

    private bool ExpectsGame => !_loadingExpired && (_activityWatcher.Data.PlaceId > 0 || _activityWatcher.IsTeleporting);

    private TimeSpan LoadingHold =>
        _currentPresence?.State == LoadingState ? _loadingSinceUtc + LoadingGrace - DateTime.UtcNow : TimeSpan.Zero;

    private void PublishLoadingPresence()
    {
        lock (_activityGate)
        {
            if (_disposed || _activityWatcher.InGame)
                return;
            _gamePresenceActive = false;
            if (_currentPresence?.State != LoadingState)
                _loadingSinceUtc = DateTime.UtcNow;
            _currentPresence = new DiscordRPC.RichPresence
            {
                Details = "Roblox",
                State = LoadingState,
                StatusDisplay = StatusDisplayType.Details,
                Assets = new Assets
                {
                    LargeImageKey = GetIdleIconUrl(),
                    LargeImageText = "Roblox",
                    SmallImageKey = App.RpcLoadingImageUrl,
                    SmallImageText = string.Empty,
                },
                Buttons = Array.Empty<Button>(),
            };
            _originalSnapshot = null;
            string signature = BuildPresenceSignature(_currentPresence);
            if (_lastPresenceSignature == signature)
                return;
            _lastPresenceSignature = signature;
            UpdatePresence(force: true);
        }
    }

    public static string GetIdleIconUrl()
    {
        string key = App.Settings.Prop.RpcIdleIcon ?? "blue";
        if (!IdleIconPresets.TryGetValue(key, out (string, string) value))
        {
            return IdleIconPresets["blue"].Url;
        }
        return value.Item2;
    }

    public DiscordRichPresence(ActivityWatcher activityWatcher)
    {
        _lifetimeToken = _lifetimeCancellation.SafeToken();
        Voidstrap.Utility.RpcText.Prewarm();
        _gameCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _activityWatcher = activityWatcher ?? throw new ArgumentNullException(nameof(activityWatcher));
        _onGameJoinHandler = OnGameJoined;
        _onGameLeaveHandler = OnGameLeft;
        _onRpcMessageHandler = OnGameRpcMessage;
        _activityWatcher.OnGameJoining += OnGameJoining;
        _activityWatcher.OnGameJoin += _onGameJoinHandler;
        _activityWatcher.OnGameLeave += _onGameLeaveHandler;
        _activityWatcher.OnRPCMessage += _onRpcMessageHandler;
        EnsureConnected();
        _refreshTimer = new Timer(OnRefreshTimer, null, TimeSpan.FromMinutes(2L), TimeSpan.FromMinutes(2L));
        _partyTimer = new Timer(OnPartyTimer, null, TimeSpan.FromSeconds(30L), TimeSpan.FromSeconds(30L));
        _studioWatchTimer = new Timer(OnStudioWatch, null, TimeSpan.FromSeconds(4L), TimeSpan.FromSeconds(4L));
    }

    private void OnClientReady(object sender, ReadyMessage e)
    {
        if (_disposed || !ReferenceEquals(sender, _rpcClient))
            return;
        App.Logger.WriteLine(LOG_IDENT, "Discord RPC is ready");
        lock (_activityGate)
        {
            _lastPresenceSignature = null;
            _lastSentPresenceSignature = null;
            _shownText = null;
            if (_currentPresence != null)
                UpdatePresence(force: true);
        }
        _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
    }

    private static string BuildPresenceSignature(DiscordRPC.RichPresence presence)
    {
        Assets? assets = presence.Assets;
        string buttons = string.Empty;
        if (presence.Buttons != null)
        {
            foreach (Button button in presence.Buttons)
                buttons += (button?.Label ?? string.Empty) + "\n" + (button?.Url ?? string.Empty) + "\n";
        }
        return string.Join(
            "\n",
            presence.Details ?? string.Empty,
            presence.State ?? string.Empty,
            presence.StatusDisplay.ToString(),
            assets?.LargeImageKey ?? string.Empty,
            assets?.LargeImageText ?? string.Empty,
            assets?.SmallImageKey ?? string.Empty,
            assets?.SmallImageText ?? string.Empty,
            presence.Timestamps?.Start?.Ticks.ToString() ?? string.Empty,
            presence.Timestamps?.End?.Ticks.ToString() ?? string.Empty,
            presence.Party?.ID ?? string.Empty,
            presence.Party?.Size.ToString() ?? string.Empty,
            presence.Party?.Max.ToString() ?? string.Empty,
            presence.Secrets?.JoinSecret ?? string.Empty,
            buttons
        );
    }

    private void OnClientPresenceUpdate(object sender, PresenceMessage e)
    {
        if (_disposed || !ReferenceEquals(sender, _rpcClient))
            return;
        lock (_activityGate)
            _shownText = PresenceText(e.Presence);
        App.Logger.WriteLine(LOG_IDENT, "Discord acknowledged activity: " + DescribeAck(e.Presence));
    }

    private static string PresenceText(DiscordRPC.BaseRichPresence? presence)
    {
        return Voidstrap.Utility.RpcText.Render(presence?.Details).Trim() + "\n" + Voidstrap.Utility.RpcText.Render(presence?.State).Trim();
    }

    private static string DescribeAck(DiscordRPC.BaseRichPresence? presence)
    {
        if (presence == null)
            return "cleared";
        if (!string.IsNullOrWhiteSpace(presence.Details))
            return presence.Details;
        return string.IsNullOrWhiteSpace(presence.State) ? "name only" : presence.State;
    }

    private void OnClientError(object sender, ErrorMessage e)
    {
        App.Logger.WriteLine("DiscordRichPresence", "RPC Error: " + e.Message);
    }

    private void OnClientConnectionEstablished(object sender, ConnectionEstablishedMessage e)
    {
        if (_disposed || !ReferenceEquals(sender, _rpcClient))
            return;
        _lastPresenceSignature = null;
        App.Logger.WriteLine("DiscordRichPresence", "Connected to Discord RPC");
    }

    private void OnClientClose(object sender, CloseMessage e)
    {
        App.Logger.WriteLine("DiscordRichPresence", $"Connection closed: {e.Reason} ({e.Code})");
        RetryLater(sender);
    }

    private void OnClientJoin(object sender, JoinMessage e)
    {
        if (!_disposed && ReferenceEquals(sender, _rpcClient))
            DiscordInvites.HandleJoin(e);
    }

    private void OnClientJoinRequested(object sender, JoinRequestMessage e)
    {
        if (!_disposed && DiscordInvites.Enabled && sender is DiscordRpcClient client && ReferenceEquals(client, _rpcClient))
            DiscordInvites.HandleJoinRequest(client, e);
    }

    private void OnClientConnectionFailed(object sender, ConnectionFailedMessage e)
    {
        RetryLater(sender);
    }

    private void RetryLater(object sender)
    {
        if (!_disposed && sender is DiscordRpcClient client && ReferenceEquals(client, _rpcClient))
        {
            _connectRetryAtUtc = DateTime.UtcNow + DiscordIpc.RetryDelay;
            _ = Task.Run(() => ReleaseClient(client));
        }
    }

    private void EnsureConnected()
    {
        lock (_clientGate)
        {
            if (_disposed || _rpcClient != null || DateTime.UtcNow < _connectRetryAtUtc || !DiscordIpc.TryFindPipe(out int pipe))
            {
                return;
            }
            DiscordRpcClient client = DiscordIpc.CreateClient(App.DiscordApplicationId, pipe, GetActivityName);
            client.SkipIdenticalPresence = false;
            client.OnReady += OnClientReady;
            client.OnPresenceUpdate += OnClientPresenceUpdate;
            client.OnError += OnClientError;
            client.OnConnectionEstablished += OnClientConnectionEstablished;
            client.OnConnectionFailed += OnClientConnectionFailed;
            client.OnClose += OnClientClose;
            client.OnJoinRequested += OnClientJoinRequested;
            client.OnJoin += OnClientJoin;
            DiscordInvites.Register(client);
            _rpcClient = client;
            try
            {
                client.Initialize();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("DiscordRichPresence", "Initial connection failed: " + ex.Message);
                _connectRetryAtUtc = DateTime.UtcNow + DiscordIpc.RetryDelay;
                ReleaseClient(client);
            }
        }
    }

    private void ReleaseClient(DiscordRpcClient client)
    {
        lock (_clientGate)
        {
            if (!ReferenceEquals(_rpcClient, client))
            {
                return;
            }
            _rpcClient = null;
        }
        client.OnReady -= OnClientReady;
        client.OnPresenceUpdate -= OnClientPresenceUpdate;
        client.OnError -= OnClientError;
        client.OnConnectionEstablished -= OnClientConnectionEstablished;
        client.OnConnectionFailed -= OnClientConnectionFailed;
        client.OnClose -= OnClientClose;
        client.OnJoinRequested -= OnClientJoinRequested;
        client.OnJoin -= OnClientJoin;
        DiscordIpc.Close(client);
    }

    private string? GetActivityName() => _activityWatcher.InGame ? _gameActivityName : null;

    private async Task RefreshPartyCountAsync()
    {
        string jobId = _activityWatcher.Data?.JobId ?? string.Empty;
        if (!string.Equals(jobId, _partyJobId, StringComparison.Ordinal))
        {
            _partyJobId = jobId;
            _partyPlaying = 0;
            _partyMax = 0;
        }
        Task<(int Current, int Max)> count = _activityWatcher.GetServerPlayerCountAsync();
        try
        {
            if (await Task.WhenAny(count, Task.Delay(TimeSpan.FromSeconds(3), _lifetimeToken)).ConfigureAwait(false) == count)
            {
                ApplyPartyCount(jobId, await count.ConfigureAwait(false));
                return;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        _ = ApplyPartyCountLaterAsync(jobId, count);
    }

    private async Task ApplyPartyCountLaterAsync(string jobId, Task<(int Current, int Max)> count)
    {
        const string LOG_IDENT = "DiscordRichPresence::ApplyPartyCountLaterAsync";

        try
        {
            if (ApplyPartyCount(jobId, await count.ConfigureAwait(false)) && !_disposed)
                await SetCurrentGameAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, ex.Message);
        }
    }

    private bool ApplyPartyCount(string jobId, (int Current, int Max) count)
    {
        if (!string.Equals(jobId, _partyJobId, StringComparison.Ordinal))
            return false;
        int playing = count.Current > 0 ? count.Current : _partyPlaying;
        int max = count.Max > 0 ? count.Max : _partyMax;
        if (playing == _partyPlaying && max == _partyMax)
            return false;
        _partyPlaying = playing;
        _partyMax = max;
        return true;
    }

    private void OnPartyTimer(object? state)
    {
        if (_disposed || !_activityWatcher.InGame || Interlocked.Exchange(ref _partyPolling, 1) == 1)
            return;
        _ = Task.Run(PollPartyCountAsync, _lifetimeToken);
    }

    private async Task PollPartyCountAsync()
    {
        const string LOG_IDENT = "DiscordRichPresence::PollPartyCountAsync";

        try
        {
            int playing = _partyPlaying;
            int max = _partyMax;
            await RefreshPartyCountAsync().ConfigureAwait(false);
            if (!_disposed && (playing != _partyPlaying || max != _partyMax))
            {
                App.Logger.WriteLine(LOG_IDENT, "Server player count changed to " + _partyPlaying + " of " + _partyMax);
                await SetCurrentGameAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _partyPolling, 0);
        }
    }

    private void OnRefreshTimer(object? state)
    {
        try
        {
            if (!_disposed)
            {
                _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("DiscordRichPresence::OnRefreshTimer", ex);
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

    public void ProcessRPCMessage(Message message, bool implicitUpdate = true)
    {
        lock (_activityGate)
        {
            if (_disposed || (message.Command != "SetRichPresence" && message.Command != "SetLaunchData"))
                return;
            while (_gameMessages.Count >= MaxGameMessages)
                _gameMessages.RemoveAt(0);
            _gameMessages.Add(message);
            if (!_gamePresenceActive || _currentPresence == null || _originalSnapshot == null)
                return;
            if (ApplyRPCMessage(message) && implicitUpdate)
                UpdatePresence();
        }
    }

    private void ReplayGameMessages()
    {
        foreach (Message message in _gameMessages)
            ApplyRPCMessage(message);
    }

    private bool ApplyRPCMessage(Message message)
    {
        if (_currentPresence == null || _originalSnapshot == null)
            return false;
        if (message.Command == "SetLaunchData")
        {
            _currentPresence.Buttons = GetButtons();
            DiscordInvites.Apply(_currentPresence, _activityWatcher.Data, _activityWatcher.Data?.UniverseDetails, _partyPlaying, _partyMax);
            return true;
        }
        if (
            message.Command != "SetRichPresence"
            || !TryDeserializePresence(message.Data, out Voidstrap.Models.VoidstrapRPC.RichPresence? presence)
            || presence == null
        )
            return false;
        _currentPresence.Details = UpdateField(_currentPresence.Details, presence.Details, _originalSnapshot.Details, 128);
        _currentPresence.State = UpdateField(_currentPresence.State, presence.State, _originalSnapshot.State, 128);
        _currentPresence.Assets ??= new Assets();
        UpdateAssets(_currentPresence.Assets, _originalSnapshot, presence.SmallImage, small: true);
        UpdateAssets(_currentPresence.Assets, _originalSnapshot, presence.LargeImage, small: false);
        ApplyTimestamps(_currentPresence, presence);
        return true;
    }

    private static void ApplyTimestamps(DiscordRPC.RichPresence target, Voidstrap.Models.VoidstrapRPC.RichPresence presence)
    {
        if (presence.TimestampStart is null && presence.TimestampEnd is null)
            return;
        target.Timestamps ??= new Timestamps();
        if (presence.TimestampStart is ulong start)
        {
            if (start == 0)
                target.Timestamps.Start = null;
            else if (start <= MaxUnixSeconds)
                target.Timestamps.Start = DateTimeOffset.FromUnixTimeSeconds((long)start).UtcDateTime;
        }
        if (presence.TimestampEnd is ulong end)
        {
            if (end == 0)
                target.Timestamps.End = null;
            else if (end <= MaxUnixSeconds)
                target.Timestamps.End = DateTimeOffset.FromUnixTimeSeconds((long)end).UtcDateTime;
        }
    }

    private static bool TryDeserializePresence(JsonElement data, out Voidstrap.Models.VoidstrapRPC.RichPresence? presence)
    {
        try
        {
            presence = data.Deserialize<Voidstrap.Models.VoidstrapRPC.RichPresence>();
            return presence != null;
        }
        catch
        {
            presence = null;
            return false;
        }
    }

    private static string? UpdateField(string? current, string? newValue, string? original, int maxLength)
    {
        if (string.IsNullOrEmpty(newValue))
        {
            return current;
        }
        if (newValue == "<reset>")
        {
            return original;
        }
        string fitted = Voidstrap.Utility.DiscordPresenceGuard.Text(newValue, maxLength);
        return fitted.Length == 0 ? current : fitted;
    }

    private static void UpdateAssets(Assets current, OriginalSnapshot original, RichPresenceImage? data, bool small)
    {
        if (data == null)
        {
            return;
        }
        if (data.Clear)
        {
            if (small)
            {
                current.SmallImageKey = "";
            }
            else
            {
                current.LargeImageKey = "";
            }
            return;
        }
        if (data.Reset)
        {
            if (small)
            {
                current.SmallImageKey = original.SmallImageKey ?? "";
                current.SmallImageText = original.SmallImageText ?? "";
            }
            else
            {
                current.LargeImageKey = original.LargeImageKey ?? "";
                current.LargeImageText = original.LargeImageText ?? "";
            }
            return;
        }
        string customKey = Voidstrap.Utility.DiscordPresenceGuard.Key(data.CustomKey);
        if (customKey.Length > 0)
        {
            if (small)
            {
                current.SmallImageKey = customKey;
            }
            else
            {
                current.LargeImageKey = customKey;
            }
            return;
        }
        if (data.AssetId.HasValue)
        {
            string text = $"https://assetdelivery.roblox.com/v1/asset/?id={data.AssetId.Value}";
            if (small)
            {
                current.SmallImageKey = text;
            }
            else
            {
                current.LargeImageKey = text;
            }
        }
        string hoverText = Voidstrap.Utility.DiscordPresenceGuard.Text(data.HoverText);
        if (hoverText.Length > 0)
        {
            if (small)
            {
                current.SmallImageText = hoverText;
            }
            else
            {
                current.LargeImageText = hoverText;
            }
        }
    }

    public bool IsUserVisible => _userVisible;

    public void SetVisibility(bool visible)
    {
        _userVisible = visible;
        ApplyVisibility();
    }

    private void ApplyVisibility()
    {
        bool visible = _userVisible && !_studioSuppressed;
        if (_visible == visible)
        {
            return;
        }
        _visible = visible;
        _lastSentPresenceSignature = null;
        if (visible)
        {
            UpdatePresence(force: true);
            return;
        }
        try
        {
            _rpcClient?.ClearPresence();
        }
        catch { }
    }

    private void OnStudioWatch(object? state)
    {
        try
        {
            StudioWatchTick();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("DiscordRichPresence::OnStudioWatch", ex);
        }
    }

    private void StudioWatchTick()
    {
        if (_disposed)
        {
            return;
        }
        LeaveStaleLoading();
        EnsureConnected();
        lock (_activityGate)
        {
            if (_pendingPresence != null && _rpcClient?.IsInitialized == true)
                UpdatePresence();
        }
        ConfirmPresence();
        bool studioRunning;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            QueueLinuxStudioProbe();
            studioRunning = _linuxStudioRunning;
        }
        else
        {
            try
            {
                Process[] processes = Process.GetProcessesByName(Voidstrap.Utility.Platform.RobloxStudioProcessName);
                studioRunning = processes.Length != 0;
                foreach (Process process in processes)
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch { }
                }
            }
            catch
            {
                return;
            }
        }
        if (_studioSuppressed == studioRunning)
        {
            return;
        }
        _studioSuppressed = studioRunning;
        try
        {
            App.Logger.WriteLine(
                "DiscordRichPresence",
                studioRunning ? "Roblox Studio opened, stopping rich presence" : "Roblox Studio closed, resuming rich presence"
            );
            ApplyVisibility();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("DiscordRichPresence::OnStudioWatch", ex);
        }
    }

    private void LeaveStaleLoading()
    {
        if (_currentPresence?.State != LoadingState)
            return;
        TimeSpan loading = DateTime.UtcNow - _loadingSinceUtc;
        if (_activityWatcher.InGame)
        {
            if (loading < StaleDelay)
                return;
        }
        else if (ExpectsGame)
        {
            if (loading < LoadingTimeout)
                return;
            App.Logger.WriteLine(LOG_IDENT, "Roblox never finished joining, leaving the loading presence");
            _loadingExpired = true;
        }
        _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
    }

    private void ConfirmPresence()
    {
        lock (_activityGate)
        {
            DiscordRpcClient? client = _rpcClient;
            if (
                _disposed
                || !_visible
                || _currentPresence == null
                || _pendingPresence != null
                || _lastSentPresenceSignature == null
                || !DiscordIpc.IsReady(client)
            )
                return;
            DateTime now = DateTime.UtcNow;
            bool stale = _staleRepeatsLeft > 0 && _shownText != null && _shownText != _sentText && now - _lastPresenceUpdate >= StaleDelay;
            if (!stale && now < _settleDueUtc)
                return;
            DiscordRPC.RichPresence repeat = _currentPresence.Clone();
            if (repeat.Timestamps?.Start is DateTime start)
                repeat.Timestamps.Start = start.AddSeconds(-1);
            if (!client!.SetPresenceSafe(repeat))
                return;
            _lastPresenceUpdate = now;
            if (stale)
            {
                _staleRepeatsLeft--;
                App.Logger.WriteLine(LOG_IDENT, "Discord still shows an older status, sending the current one again");
            }
            else
                _settleDueUtc = DateTime.MaxValue;
        }
    }

    private void QueueLinuxStudioProbe()
    {
        if (Interlocked.Exchange(ref _linuxStudioProbeActive, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                _linuxStudioRunning = Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed
                    ? await new Voidstrap.Platform.Linux.LinuxVinegarProcessProbe(new Voidstrap.Core.SystemProcessService())
                        .IsRunningAsync(_lifetimeToken)
                        .ConfigureAwait(false)
                    : Voidstrap.Platform.Linux.LinuxVinegarProcessProbe.HasStudioProcess();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Roblox Studio check failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _linuxStudioProbeActive, 0);
            }
        });
    }

    public void Refresh() => _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);

    private async Task SetCurrentGameAsync()
    {
        if (_disposed)
        {
            return;
        }
        Interlocked.Exchange(ref _updatePending, 1);
        bool acquired;
        try
        {
            acquired = await _updateLock.WaitAsync(0, _lifetimeToken).ConfigureAwait(continueOnCapturedContext: false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!acquired)
        {
            return;
        }
        try
        {
            while (!_disposed && Interlocked.Exchange(ref _updatePending, 0) == 1)
            {
                try
                {
                    await SetCurrentGame().ConfigureAwait(continueOnCapturedContext: false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("DiscordRichPresence", "SetCurrentGame failed: " + ex.Message);
                }
            }
        }
        finally
        {
            try
            {
                _updateLock.Release();
            }
            catch { }
        }
        if (!_disposed && Volatile.Read(in _updatePending) == 1)
        {
            _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
        }
    }

    private int LoadFlags()
    {
        try
        {
            string text = Path.Combine(Paths.Mods, "ClientSettings", "ClientAppSettings.json");
            if (!File.Exists(text))
            {
                _cachedFlagCount = 0;
                _cachedFlagsFileSize = 0L;
                _cachedFlagsAtUtc = DateTime.UtcNow;
                return 0;
            }
            FileInfo fileInfo = new FileInfo(text);
            if (
                _cachedFlagCount >= 0
                && fileInfo.Length == _cachedFlagsFileSize
                && DateTime.UtcNow - _cachedFlagsAtUtc < TimeSpan.FromSeconds(30L)
            )
            {
                return _cachedFlagCount;
            }
            string text2 = File.ReadAllText(text);
            _cachedFlagCount = ParseFlagCount(text2);
            _cachedFlagsFileSize = fileInfo.Length;
            _cachedFlagsAtUtc = DateTime.UtcNow;
            return _cachedFlagCount;
        }
        catch
        {
            return 0;
        }
    }

    private async Task<bool> SetCurrentGame()
    {
        if (_disposed)
            return false;
        if (!_activityWatcher.InGame)
        {
            if (ExpectsGame)
            {
                PublishLoadingPresence();
                return true;
            }
            await SetIdlePresenceAsync().ConfigureAwait(false);
            return true;
        }

        ActivityData activity = _activityWatcher.Data;
        int revision;
        CancellationToken gameToken;
        lock (_activityGate)
        {
            revision = _activityRevision;
            gameToken = _gameCancellation?.Token ?? _lifetimeToken;
        }
        DateTime started = activity.RootActivity?.TimeJoined ?? activity.TimeJoined;
        if (started == default)
            started = DateTime.UtcNow;
        int totalFlags = App.Settings.Prop.FFlagRPCDisplayer ? LoadFlags() : 0;
        using var enrichmentTimeout = CancellationTokenSource.CreateLinkedTokenSource(gameToken);
        enrichmentTimeout.CancelAfter(TimeSpan.FromSeconds(8));
        CancellationToken enrichmentToken = enrichmentTimeout.Token;
        bool wantsPlaceIcon = App.Settings.Prop.GameIconChecked && string.IsNullOrWhiteSpace(App.Settings.Prop.UseCustomIcon);
        Task<(string key, string text)> smallImageTask = GetSmallImageAsync(activity, enrichmentToken);
        Task<string> placeIconTask = wantsPlaceIcon
            ? GetPlaceIconAsync(activity.PlaceId, enrichmentToken)
            : Task.FromResult(string.Empty);
        Task<string> placeNameTask = GetPlaceNameAsync(activity.PlaceId, gameToken);
        Task<UniverseDetails?> universeTask = FetchGameUniverseAsync(activity, gameToken);
        (string placeName, UniverseDetails? universe, bool refreshDetails) = await ResolveGameDetailsAsync(
            activity, placeNameTask, universeTask
        ).ConfigureAwait(false);
        string rootName = universe?.Data?.Name ?? string.Empty;
        if (!IsCurrentActivity(activity, revision))
            return false;
        string shownName = string.IsNullOrWhiteSpace(rootName) ? placeName : rootName;
        long rootPlaceId = universe?.Data?.RootPlaceId ?? 0;
        string subplaceName =
            !string.IsNullOrWhiteSpace(rootName)
            && !string.IsNullOrWhiteSpace(placeName)
            && (rootPlaceId <= 0 || rootPlaceId != activity.PlaceId)
            && !string.Equals(placeName.Trim(), rootName.Trim(), StringComparison.OrdinalIgnoreCase)
                ? placeName.Trim()
                : string.Empty;
        bool unlistedExperience = string.IsNullOrWhiteSpace(shownName);
        if (unlistedExperience)
        {
            shownName = "Roblox";
            App.Logger.WriteLine(LOG_IDENT, "Game name unavailable for universe " + activity.UniverseId);
        }
        if (!string.IsNullOrWhiteSpace(App.Settings.Prop.CustomGameName))
        {
            shownName = App.Settings.Prop.CustomGameName;
            subplaceName = string.Empty;
        }
        (string cleanName, string? betaTag) = ExtractBetaTag(shownName, universe?.Data?.Description);
        string reservedName = ExtractReservedServerName(activity.RPCLaunchData);
        if (!IsCurrentActivity(activity, revision))
            return false;
        string creator = universe?.Data?.Creator?.Name ?? string.Empty;
        bool verified = universe?.Data?.Creator?.HasVerifiedBadge ?? false;
        _gameActivityName = Voidstrap.Utility.DiscordPresenceGuard.Text(cleanName.Trim().Length < 2 ? cleanName + "⠀⠀⠀" : cleanName);
        string detailText = BuildDetailText(cleanName, betaTag);
        if (string.Equals(detailText.Trim(), cleanName.Trim(), StringComparison.Ordinal))
            detailText = string.Empty;
        bool sameActivity;
        string? knownLocation;
        string knownLargeImage;
        string? knownSmallKey;
        string? knownSmallText;
        lock (_activityGate)
        {
            sameActivity = ReferenceEquals(_enrichedActivity, activity);
            knownLocation = sameActivity && App.Settings.Prop.ServerLocationGame ? _enrichedLocation : null;
            knownLargeImage = sameActivity ? _enrichedLargeImage : string.Empty;
            knownSmallKey = sameActivity ? _enrichedSmallKey : null;
            knownSmallText = sameActivity ? _enrichedSmallText : null;
        }
        string stateText = BuildStateText(creator, verified, totalFlags);
        string largeImage =
            !string.IsNullOrWhiteSpace(App.Settings.Prop.UseCustomIcon) ? App.Settings.Prop.UseCustomIcon
            : App.Settings.Prop.GameIconChecked ? universe?.Thumbnail?.ImageUrl ?? string.Empty
            : string.Empty;
        largeImage = Voidstrap.Utility.DiscordPresenceGuard.Key(largeImage);
        if (largeImage.Length == 0 && wantsPlaceIcon)
            largeImage =
                placeIconTask.IsCompletedSuccessfully && !string.IsNullOrWhiteSpace(placeIconTask.Result)
                    ? Voidstrap.Utility.DiscordPresenceGuard.Key(placeIconTask.Result)
                    : knownLargeImage;
        string largeText = BuildServerText(activity.ServerType, reservedName, knownLocation);
        bool showAccount = App.Settings.Prop.ShowAccountOnRichPresence && activity.UserId > 0;
        string smallImage = App.RpcVoidstrapImageUrl;
        string smallText = "Voidstrap";
        if (showAccount && smallImageTask.IsCompletedSuccessfully)
            (smallImage, smallText) = smallImageTask.Result;
        else if (showAccount && !string.IsNullOrEmpty(knownSmallKey))
            (smallImage, smallText) = (knownSmallKey, knownSmallText ?? "Voidstrap");
        else if (showAccount)
            (smallImage, smallText) = (App.RpcLoadingImageUrl, string.Empty);
        await RefreshPartyCountAsync().ConfigureAwait(false);
        DiscordRPC.RichPresence gamePresence;
        OriginalSnapshot original;
        lock (_activityGate)
        {
            if (!IsCurrentActivity(activity, revision))
                return false;
            _currentPresence = new DiscordRPC.RichPresence
            {
                Details = detailText,
                State = stateText,
                StatusDisplay = string.IsNullOrWhiteSpace(detailText)
                    ? DiscordRPC.StatusDisplayType.Name
                    : DiscordRPC.StatusDisplayType.Details,
                Timestamps = new Timestamps { Start = started.ToUniversalTime() },
                Buttons = GetButtons(),
                Assets = new Assets
                {
                    LargeImageKey = largeImage ?? string.Empty,
                    LargeImageText = largeText ?? string.Empty,
                    SmallImageKey = smallImage ?? string.Empty,
                    SmallImageText = smallText ?? string.Empty,
                },
            };
            DiscordInvites.Apply(_currentPresence, activity, universe, _partyPlaying, _partyMax);
            _originalSnapshot = new OriginalSnapshot
            {
                Details = detailText,
                State = stateText,
                LargeImageKey = largeImage ?? string.Empty,
                LargeImageText = largeText ?? string.Empty,
                SmallImageKey = smallImage ?? string.Empty,
                SmallImageText = smallText ?? string.Empty,
            };
            _gamePresenceActive = true;
            ReplayGameMessages();
            gamePresence = _currentPresence;
            original = _originalSnapshot;
            bool joined = Interlocked.Exchange(ref _joinPresenceUpdatePending, 0) == 1;
            string signature = BuildPresenceSignature(_currentPresence);
            if (joined || signature != _lastPresenceSignature)
            {
                _lastPresenceSignature = signature;
                UpdatePresence(force: joined);
                string status = "Prepared presence for " + Voidstrap.Utility.RpcText.Render(cleanName);
                App.Logger.WriteLine(LOG_IDENT, status);
                if (joined)
                    PublishLaunchStatus(status);
            }
        }
        if (refreshDetails)
            _ = RefreshGameDetailsAsync(activity, revision, placeName, universe, placeNameTask, universeTask, gameToken);
        if (unlistedExperience && string.IsNullOrWhiteSpace(App.Settings.Prop.CustomGameName))
            ScheduleGameNameRetry(activity, revision, gameToken);
        Task<string?> locationTask = App.Settings.Prop.ServerLocationGame
            ? (knownLocation != null ? Task.FromResult<string?>(knownLocation) : activity.QueryServerLocation(enrichmentToken))
            : Task.FromResult<string?>(null);
        Task<string> iconTask =
            string.IsNullOrWhiteSpace(largeImage) && wantsPlaceIcon ? placeIconTask : Task.FromResult(largeImage ?? string.Empty);
        try
        {
            await Task.WhenAll(smallImageTask, iconTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (gameToken.IsCancellationRequested)
                return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Game images unavailable: " + ex.Message);
        }
        lock (_activityGate)
        {
            if (!IsCurrentActivity(activity, revision) || !ReferenceEquals(_currentPresence, gamePresence))
                return false;
            if (iconTask.IsCompletedSuccessfully && gamePresence.Assets.LargeImageKey == original.LargeImageKey)
                gamePresence.Assets.LargeImageKey = original.LargeImageKey = Voidstrap.Utility.DiscordPresenceGuard.Key(iconTask.Result);
            if (smallImageTask.IsCompletedSuccessfully && gamePresence.Assets.SmallImageKey == original.SmallImageKey)
            {
                gamePresence.Assets.SmallImageKey = original.SmallImageKey = smallImageTask.Result.key;
                if (gamePresence.Assets.SmallImageText == original.SmallImageText)
                    gamePresence.Assets.SmallImageText = original.SmallImageText = smallImageTask.Result.text;
            }
            else if (gamePresence.Assets.SmallImageKey == App.RpcLoadingImageUrl && gamePresence.Assets.SmallImageKey == original.SmallImageKey)
            {
                gamePresence.Assets.SmallImageKey = original.SmallImageKey = App.RpcVoidstrapImageUrl;
                gamePresence.Assets.SmallImageText = original.SmallImageText = "Voidstrap";
            }
            string imageSignature = BuildPresenceSignature(gamePresence);
            if (imageSignature != _lastPresenceSignature)
            {
                _lastPresenceSignature = imageSignature;
                UpdatePresence();
            }
        }
        try
        {
            await locationTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (gameToken.IsCancellationRequested)
                return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Optional game details unavailable: " + ex.Message);
        }
        lock (_activityGate)
        {
            if (!IsCurrentActivity(activity, revision) || !ReferenceEquals(_currentPresence, gamePresence))
                return false;
            if (locationTask.IsCompletedSuccessfully && gamePresence.Assets.LargeImageText == original.LargeImageText)
                gamePresence.Assets.LargeImageText = original.LargeImageText = BuildServerText(
                    activity.ServerType,
                    reservedName,
                    locationTask.Result
                );
            if (iconTask.IsCompletedSuccessfully && gamePresence.Assets.LargeImageKey == original.LargeImageKey)
                gamePresence.Assets.LargeImageKey = original.LargeImageKey = Voidstrap.Utility.DiscordPresenceGuard.Key(iconTask.Result);
            if (smallImageTask.IsCompletedSuccessfully && gamePresence.Assets.SmallImageKey == original.SmallImageKey)
            {
                gamePresence.Assets.SmallImageKey = original.SmallImageKey = smallImageTask.Result.key;
                if (gamePresence.Assets.SmallImageText == original.SmallImageText)
                    gamePresence.Assets.SmallImageText = original.SmallImageText = smallImageTask.Result.text;
            }
            if (!sameActivity)
            {
                _enrichedLocation = null;
                _enrichedLargeImage = string.Empty;
                _enrichedSmallKey = null;
                _enrichedSmallText = null;
            }
            _enrichedActivity = activity;
            if (locationTask.IsCompletedSuccessfully && !string.IsNullOrWhiteSpace(locationTask.Result))
                _enrichedLocation = locationTask.Result;
            if (iconTask.IsCompletedSuccessfully && !string.IsNullOrWhiteSpace(iconTask.Result))
                _enrichedLargeImage = Voidstrap.Utility.DiscordPresenceGuard.Key(iconTask.Result);
            if (smallImageTask.IsCompletedSuccessfully && smallImageTask.Result.key != App.RpcVoidstrapImageUrl)
            {
                _enrichedSmallKey = smallImageTask.Result.key;
                _enrichedSmallText = smallImageTask.Result.text;
            }
            string finalSignature = BuildPresenceSignature(gamePresence);
            if (finalSignature != _lastPresenceSignature)
            {
                _lastPresenceSignature = finalSignature;
                UpdatePresence();
            }
            return true;
        }
    }

    private static async Task<(string PlaceName, UniverseDetails? Universe, bool Refresh)> ResolveGameDetailsAsync(
        ActivityData activity,
        Task<string> placeNameTask,
        Task<UniverseDetails?> universeTask
    )
    {
        await Task.WhenAny(placeNameTask, universeTask).ConfigureAwait(false);
        bool haveUniverse = universeTask.IsCompletedSuccessfully;
        bool havePlaceName = placeNameTask.IsCompletedSuccessfully;
        UniverseDetails? universe = haveUniverse ? universeTask.Result : activity.UniverseDetails;
        string placeName = havePlaceName ? placeNameTask.Result : string.Empty;
        if (string.IsNullOrWhiteSpace(placeName) && string.IsNullOrWhiteSpace(universe?.Data?.Name))
        {
            await Task.WhenAll(placeNameTask, universeTask).ConfigureAwait(false);
            return (placeNameTask.Result, universeTask.Result, false);
        }
        return (placeName, universe, !havePlaceName || !haveUniverse);
    }

    private static async Task<UniverseDetails?> FetchGameUniverseAsync(ActivityData activity, CancellationToken token)
    {
        if (activity.UniverseDetails != null || activity.UniverseId <= 0)
            return activity.UniverseDetails;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await UniverseDetails.FetchSingle(activity.UniverseId, timeout.Token).ConfigureAwait(false);
            return activity.UniverseDetails = UniverseDetails.LoadFromCache(activity.UniverseId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Universe details request failed: " + ex.Message);
            return UniverseDetails.LoadFromCache(activity.UniverseId);
        }
    }

    private async Task RefreshGameDetailsAsync(
        ActivityData activity,
        int revision,
        string placeName,
        UniverseDetails? universe,
        Task<string> placeNameTask,
        Task<UniverseDetails?> universeTask,
        CancellationToken token
    )
    {
        try
        {
            await Task.WhenAll(placeNameTask, universeTask).ConfigureAwait(false);
            if (
                !token.IsCancellationRequested
                && IsCurrentActivity(activity, revision)
                && ((!string.IsNullOrWhiteSpace(placeNameTask.Result) && placeNameTask.Result != placeName)
                    || (universeTask.Result != null && !ReferenceEquals(universeTask.Result, universe)))
            )
                _ = Task.Run(SetCurrentGameAsync, _lifetimeToken);
        }
        catch (OperationCanceledException) { }
    }

    private void ScheduleGameNameRetry(ActivityData activity, int revision, CancellationToken token)
    {
        lock (_activityGate)
        {
            if (!IsCurrentActivity(activity, revision) || ReferenceEquals(_nameRetryActivity, activity))
                return;
            _nameRetryActivity = activity;
        }
        _ = RetryGameNameAsync(activity, revision, token);
    }

    private async Task RetryGameNameAsync(ActivityData activity, int revision, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            lock (_activityGate)
            {
                if (ReferenceEquals(_nameRetryActivity, activity))
                    _nameRetryActivity = null;
            }
        }
        if (IsCurrentActivity(activity, revision))
            Refresh();
    }

    internal static async Task<string> GetPlaceNameAsync(long placeId, CancellationToken token)
    {
        return (await GetPlaceDetailsAsync(placeId, token).ConfigureAwait(false)).Name;
    }

    internal static async Task<(string Name, string Creator)> GetPlaceDetailsAsync(long placeId, CancellationToken token)
    {
        if (placeId <= 0)
            return (string.Empty, string.Empty);
        if (PlaceNames.TryGetValue(placeId, out var cached) && cached.Expires > DateTime.UtcNow)
            return (cached.Name, cached.Creator);
        try
        {
            string url = "https://games.roblox.com/v1/games/multiget-place-details?placeIds=" + placeId;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            string? cookie = RobloxCookie.Get();
            if (!string.IsNullOrEmpty(cookie))
                request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            request.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage response = await App.HttpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (string.Empty, string.Empty);
            using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using JsonDocument json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            string name = ReadPlaceName(json.RootElement);
            string creator = ReadPlaceCreator(json.RootElement);
            if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(creator))
                StorePlaceName(placeId, name, creator, DateTime.UtcNow.AddHours(6));
            return (name, creator);
        }
        catch (OperationCanceledException)
        {
            return (string.Empty, string.Empty);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    internal static string ReadPlaceName(JsonElement root)
    {
        JsonElement data = root;
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("data", out data))
            return string.Empty;
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            return string.Empty;
        JsonElement place = data[0];
        return
            place.ValueKind == JsonValueKind.Object
            && place.TryGetProperty("name", out JsonElement name)
            && name.ValueKind == JsonValueKind.String
            ? name.GetString() ?? string.Empty
            : string.Empty;
    }

    internal static string ReadPlaceCreator(JsonElement root)
    {
        JsonElement data = root;
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("data", out data))
            return string.Empty;
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            return string.Empty;
        JsonElement place = data[0];
        return
            place.ValueKind == JsonValueKind.Object
            && place.TryGetProperty("builder", out JsonElement builder)
            && builder.ValueKind == JsonValueKind.String
            ? builder.GetString() ?? string.Empty
            : string.Empty;
    }

    private static void StorePlaceName(long placeId, string name, string creator, DateTime expires)
    {
        PlaceNames[placeId] = (name, creator, expires);
        if (PlaceNames.Count <= 256)
            return;
        foreach (KeyValuePair<long, (string Name, string Creator, DateTime Expires)> entry in PlaceNames)
        {
            if (entry.Value.Expires <= DateTime.UtcNow || PlaceNames.Count > 256)
                PlaceNames.TryRemove(entry.Key, out _);
            if (PlaceNames.Count <= 256)
                break;
        }
    }

    private static string ExtractReservedServerName(string launchData)
    {
        if (string.IsNullOrWhiteSpace(launchData))
            return string.Empty;
        try
        {
            using JsonDocument json = JsonDocument.Parse(launchData);
            return FindServerName(json.RootElement);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FindServerName(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (
                    (
                        property.Name.Equals("serverName", StringComparison.OrdinalIgnoreCase)
                        || property.Name.Equals("reservedServerName", StringComparison.OrdinalIgnoreCase)
                        || property.Name.Equals("privateServerName", StringComparison.OrdinalIgnoreCase)
                    )
                    && property.Value.ValueKind == JsonValueKind.String
                )
                    return property.Value.GetString() ?? string.Empty;
                string nested = FindServerName(property.Value);
                if (nested.Length > 0)
                    return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                string nested = FindServerName(item);
                if (nested.Length > 0)
                    return nested;
            }
        }
        return string.Empty;
    }

    internal static string BuildDetailText(string name, string? betaTag)
    {
        string detail = App.Settings.Prop.GameNameChecked ? name : string.Empty;
        if (!string.IsNullOrWhiteSpace(betaTag))
            detail = detail.Length == 0 ? betaTag : detail + " " + betaTag;
        return Voidstrap.Utility.DiscordPresenceGuard.Text(detail);
    }

    internal static string BuildStateText(string creator, bool verified, int totalFlags)
    {
        List<string> parts = new List<string>();
        if (App.Settings.Prop.GameCreatorChecked && !string.IsNullOrWhiteSpace(creator))
            parts.Add(Voidstrap.Utility.RpcText.Mark("by") + " " + creator + (verified ? " \u2611\ufe0f" : string.Empty));
        if (App.Settings.Prop.FFlagRPCDisplayer)
            parts.Add(totalFlags + " " + Voidstrap.Utility.RpcText.Mark(totalFlags == 1 ? "FFlag" : "FFlags"));
        return Voidstrap.Utility.DiscordPresenceGuard.Text(string.Join(" \u00b7 ", parts));
    }

    internal static string BuildServerText(ServerType serverType, string reservedName, string? location)
    {
        List<string> parts = new List<string>();
        if (App.Settings.Prop.GameStatusChecked)
        {
            string server = serverType switch
            {
                ServerType.Private => Voidstrap.Utility.RpcText.Mark("Private server"),
                ServerType.Reserved when reservedName.Length > 0 => Voidstrap.Utility.RpcText.Mark("Reserved server") + ": " + reservedName,
                ServerType.Reserved => Voidstrap.Utility.RpcText.Mark("Reserved server"),
                _ => Voidstrap.Utility.RpcText.Mark("Public server"),
            };
            parts.Add(string.IsNullOrWhiteSpace(location) ? server : server + " " + Voidstrap.Utility.RpcText.Mark("in") + " " + location);
        }
        else if (!string.IsNullOrWhiteSpace(location))
        {
            parts.Add(Voidstrap.Utility.RpcText.Mark("Playing in") + " " + location);
        }
        return Voidstrap.Utility.DiscordPresenceGuard.Text(string.Join(" \u00b7 ", parts));
    }

    private async Task SetIdlePresenceAsync()
    {
        try
        {
            CancellationToken idleToken;
            lock (_activityGate)
                idleToken = _gameCancellation?.Token ?? _lifetimeToken;
            ClearGameMessages();
            string smallImage = App.RpcVoidstrapImageUrl;
            string smallText = "Voidstrap";
            try
            {
                ActivityData data = _activityWatcher.Data;
                long userId = data?.UserId ?? 0;
                if (userId <= 0 && App.Settings.Prop.ShowAccountOnRichPresence)
                    userId = await Voidstrap
                        .Utility.RobloxBadges.GetSignedInUserIdAsync(idleToken)
                        .ConfigureAwait(continueOnCapturedContext: false);
                if (userId > 0)
                {
                    if (_currentPresence == null && App.Settings.Prop.ShowAccountOnRichPresence && !UserDetails.IsCached(userId))
                    {
                        PublishIdlePresence(App.RpcLoadingImageUrl, string.Empty);
                    }
                    (smallImage, smallText) = await GetSmallImageAsync(userId, idleToken).ConfigureAwait(continueOnCapturedContext: false);
                }
            }
            catch { }
            PublishIdlePresence(smallImage, smallText);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("DiscordRichPresence", "SetIdlePresenceAsync failed: " + ex.Message);
        }
    }

    private void PublishIdlePresence(string smallImage, string smallText)
    {
        lock (_activityGate)
        {
            if (_disposed || _activityWatcher.InGame || ExpectsGame)
                return;
            _gamePresenceActive = false;
            _enrichedActivity = null;
            string idleIconUrl = GetIdleIconUrl();
            if (_currentPresence == null)
            {
                _currentPresence = new DiscordRPC.RichPresence
                {
                    Details = IdleDetailsText,
                    State = IdleStateText,
                    Timestamps = new Timestamps { Start = _sessionStart },
                    Buttons = Array.Empty<Button>(),
                    Assets = new Assets
                    {
                        LargeImageKey = idleIconUrl ?? string.Empty,
                        LargeImageText = "Roblox",
                        SmallImageKey = smallImage ?? string.Empty,
                        SmallImageText = smallText ?? string.Empty,
                    },
                };
            }
            else
            {
                _currentPresence.Details = IdleDetailsText;
                _currentPresence.State = IdleStateText;
                _currentPresence.Assets.LargeImageKey = idleIconUrl;
                _currentPresence.Assets.LargeImageText = "Roblox";
                _currentPresence.Assets.SmallImageKey = smallImage;
                _currentPresence.Assets.SmallImageText = smallText ?? string.Empty;
                _currentPresence.Buttons = Array.Empty<Button>();
                _currentPresence.Timestamps = new Timestamps { Start = _sessionStart };
            }
            _currentPresence.Party = null;
            _currentPresence.Secrets = null;
            _partyJobId = string.Empty;
            _partyPlaying = 0;
            _partyMax = 0;
            _currentPresence.StatusDisplay = StatusDisplayType.Name;
            _originalSnapshot = new OriginalSnapshot
            {
                Details = IdleDetailsText,
                State = IdleStateText,
                LargeImageKey = idleIconUrl ?? string.Empty,
                LargeImageText = "Roblox",
                SmallImageKey = smallImage ?? string.Empty,
                SmallImageText = smallText ?? string.Empty,
            };
            string signature = BuildPresenceSignature(_currentPresence);
            if (signature == _lastPresenceSignature)
                return;
            _lastPresenceSignature = signature;
            UpdatePresence(force: true);
            App.Logger.WriteLine("DiscordRichPresence", "Set idle presence (Inside Voidstrap).");
        }
    }

    private static readonly Dictionary<long, string> _placeIconCache = new Dictionary<long, string>();

    internal static async Task<string> GetPlaceIconAsync(long placeId, CancellationToken token = default)
    {
        if (placeId <= 0)
        {
            return string.Empty;
        }
        lock (_placeIconCache)
        {
            if (_placeIconCache.TryGetValue(placeId, out string? cached))
            {
                return cached;
            }
        }
        string resolved = string.Empty;
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10L));
            ApiArrayResponse<ThumbnailResponse> response = await Http.GetJson<ApiArrayResponse<ThumbnailResponse>>(
                    "https://thumbnails.roblox.com/v1/places/gameicons?placeIds="
                        + placeId
                        + "&returnPolicy=PlaceHolder&size=512x512&format=Png&isCircular=false",
                    timeout.Token
                )
                .ConfigureAwait(continueOnCapturedContext: false);
            ThumbnailResponse? first = response?.Data?.FirstOrDefault();
            if (first != null && !string.IsNullOrWhiteSpace(first.ImageUrl))
            {
                resolved = first.ImageUrl;
            }
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("DiscordRichPresence", "Place icon fetch failed: " + ex.Message);
        }
        if (resolved.Length == 0)
            return string.Empty;
        lock (_placeIconCache)
        {
            while (_placeIconCache.Count >= 256)
                _placeIconCache.Remove(_placeIconCache.Keys.First());
            _placeIconCache[placeId] = resolved;
        }
        return resolved;
    }

    private static readonly (string Pattern, string Tag)[] WipMarkers = BuildWipMarkers();

    [GeneratedRegex("\\s{2,}")]
    private static partial Regex WipWhitespace { get; }

    private static (string Pattern, string Tag)[] BuildWipMarkers()
    {
        (string Words, string Tag)[] source = new (string, string)[]
        {
            ("PRE[\\s-]?ALPHA", "[PRE-ALPHA]"),
            ("EARLY\\s+ACCESS", "[EARLY ACCESS]"),
            ("OPEN\\s+BETA", "[OPEN BETA]"),
            ("CLOSED\\s+BETA", "[CLOSED BETA]"),
            ("IN\\s+WORKS", "[IN WORKS]"),
            ("IN[\\s-]?DEV(?:ELOPMENT)?", "[IN DEV]"),
            ("UNDER\\s+CONSTRUCTION", "[WIP]"),
            ("WORK\\s+IN\\s+PROGRESS", "[WIP]"),
            ("BETA", "[BETA]"),
            ("ALPHA", "[ALPHA]"),
            ("TESTING", "[TESTING]"),
            ("PREVIEW", "[PREVIEW]"),
            ("PROTOTYPE", "[PROTOTYPE]"),
            ("EXPERIMENTAL", "[EXPERIMENTAL]"),
            ("UNRELEASED", "[UNRELEASED]"),
            ("SNAPSHOT", "[SNAPSHOT]"),
            ("DEMO", "[DEMO]"),
            ("WIP", "[WIP]"),
        };
        List<(string, string)> built = new List<(string, string)>(source.Length);
        foreach ((string words, string tag) in source)
        {
            built.Add(("(?:[\\[\\(\\{]\\s*" + words + "\\s*[\\]\\)\\}])|(?:\\b" + words + "\\b\\s*$)", tag));
        }
        return built.ToArray();
    }

    internal static (string CleanName, string? Tag) ExtractBetaTag(string gameName, string? description)
    {
        if (string.IsNullOrWhiteSpace(gameName))
        {
            return (CleanName: gameName ?? "", Tag: null);
        }
        if (!App.Settings.Prop.GameWIP)
        {
            return (CleanName: gameName, Tag: null);
        }
        string working = gameName;
        string? tag = null;
        foreach ((string pattern, string markerTag) in WipMarkers)
        {
            if (!Regex.IsMatch(working, pattern, RegexOptions.IgnoreCase))
            {
                continue;
            }
            if (tag == null)
            {
                tag = markerTag;
            }
            working = Regex.Replace(working, pattern, " ", RegexOptions.IgnoreCase);
        }
        if (tag == null)
        {
            return (CleanName: gameName, Tag: null);
        }
        working = WipEmptyBrackets.Replace(working, " ");
        working = WipWhitespace.Replace(working, " ").Trim();
        working = WipLeftoverSeparators.Replace(working, "").Trim();
        return (CleanName: string.IsNullOrWhiteSpace(working) ? gameName : working, Tag: tag);
    }

    private Task<(string key, string text)> GetSmallImageAsync(ActivityData activity, CancellationToken token = default) =>
        GetSmallImageAsync(activity.UserId, token);

    private async Task<(string key, string text)> GetSmallImageAsync(long userId, CancellationToken token = default)
    {
        if (!App.Settings.Prop.ShowAccountOnRichPresence || userId <= 0 || token.IsCancellationRequested)
        {
            return (key: App.RpcVoidstrapImageUrl, text: "Voidstrap");
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken, token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            UserDetails userDetails = await UserDetails.Fetch(userId, timeout.Token).ConfigureAwait(continueOnCapturedContext: false);
            if (userDetails?.Data == null)
            {
                return (key: App.RpcVoidstrapImageUrl, text: "Voidstrap");
            }
            string avatar = Voidstrap.Utility.DiscordPresenceGuard.Key(userDetails.Thumbnail?.ImageUrl);
            return (
                key: avatar.Length > 0 ? avatar : App.RpcVoidstrapImageUrl,
                text: Voidstrap.Utility.DiscordPresenceGuard.Text(userDetails.Data.DisplayName + " (@" + userDetails.Data.Name + ")")
            );
        }
        catch
        {
            return (key: App.RpcVoidstrapImageUrl, text: "Voidstrap");
        }
    }

    internal static int ParseFlagCount(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return 0;
        }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions.CaseInsensitive)?.Count ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    public Button[] GetButtons()
    {
        return BuildButtons(_activityWatcher.Data);
    }

    internal static Button[] BuildButtons(ActivityData? data)
    {
        List<Button> list = new List<Button>();
        if (data == null)
        {
            return list.ToArray();
        }
        if (!App.Settings.Prop.HideRPCButtons)
        {
            string? text = null;
            if (
                data.ServerType == ServerType.Public
                || (data.ServerType == ServerType.Reserved && !string.IsNullOrEmpty(data.RPCLaunchData))
            )
            {
                try
                {
                    text = data.GetInviteDeeplink();
                }
                catch
                {
                    text = null;
                }
            }
            if (!string.IsNullOrEmpty(text) && text.Length <= 512 && Uri.TryCreate(text, UriKind.Absolute, out _))
            {
                list.Add(new Button { Label = Voidstrap.Utility.RpcText.Mark("Join server"), Url = text });
            }
        }
        list.Add(new Button { Label = Voidstrap.Utility.RpcText.Mark("View game"), Url = $"https://www.roblox.com/games/{data.PlaceId}" });
        return list.ToArray();
    }

    public Voidstrap.Models.PresenceSnapshot GetPresenceSnapshot()
    {
        DiscordRPC.RichPresence? presence = _currentPresence;
        if (_disposed || presence == null)
        {
            return new Voidstrap.Models.PresenceSnapshot { Connected = !_disposed && DiscordIpc.IsReady(_rpcClient), Active = false };
        }
        Voidstrap.Models.PresenceSnapshot snapshot = new Voidstrap.Models.PresenceSnapshot
        {
            Connected = DiscordIpc.IsReady(_rpcClient),
            Active = true,
            Details = Voidstrap.Utility.RpcText.Render(presence.Details),
            State = Voidstrap.Utility.RpcText.Render(presence.State),
            LargeImageKey = presence.Assets?.LargeImageKey ?? string.Empty,
            LargeImageText = Voidstrap.Utility.RpcText.Render(presence.Assets?.LargeImageText),
            SmallImageKey = presence.Assets?.SmallImageKey ?? string.Empty,
            SmallImageText = Voidstrap.Utility.RpcText.Render(presence.Assets?.SmallImageText),
            Start = presence.Timestamps?.Start,
            End = presence.Timestamps?.End,
            PartySize = presence.Party?.Size ?? 0,
            PartyMax = presence.Party?.Max ?? 0,
            PartyId = presence.Party?.ID ?? string.Empty,
        };
        Button[] buttons = presence.Buttons ?? Array.Empty<Button>();
        foreach (Button button in buttons)
        {
            if (button == null)
            {
                continue;
            }
            snapshot.Buttons.Add(
                new Voidstrap.Models.PresenceButton
                {
                    Label = Voidstrap.Utility.RpcText.Render(button.Label),
                    Url = button.Url ?? string.Empty,
                }
            );
        }
        return snapshot;
    }

    public void UpdatePresence(bool force = false)
    {
        lock (_activityGate)
        {
            if (_disposed)
                return;
            if (_currentPresence == null)
            {
                try
                {
                    _rpcClient?.ClearPresence();
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Clear presence failed: " + ex.Message);
                }
                _pendingPresence = null;
                _lastSentPresenceSignature = null;
                return;
            }
            if (!_visible)
                return;
            string signature = BuildPresenceSignature(_currentPresence);
            if (signature == _lastSentPresenceSignature)
            {
                _pendingPresence = null;
                return;
            }
            _pendingPresence = _currentPresence.Clone();
            DiscordRpcClient? client = _rpcClient;
            if (client == null || !DiscordIpc.IsReady(client))
                return;
            DateTime now = DateTime.UtcNow;
            TimeSpan sinceLast = now - _lastPresenceUpdate;
            if (LoadingHold > TimeSpan.Zero || (!force && sinceLast < _updateCooldown))
            {
                ScheduleFlush();
                return;
            }
            _lastPresenceUpdate = now;
            if (client.SetPresenceSafe(_pendingPresence))
            {
                _lastSentPresenceSignature = signature;
                _sentText = PresenceText(_pendingPresence);
                _staleRepeatsLeft = MaxStaleRepeats;
                _settleDueUtc = sinceLast < SettleDelay ? now + SettleDelay : DateTime.MaxValue;
                _pendingPresence = null;
            }
            else
                ScheduleFlush();
        }
    }

    private void ScheduleFlush()
    {
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 1)
        {
            return;
        }
        Task.Run(
            async delegate
            {
                try
                {
                    TimeSpan timeSpan = _updateCooldown - (DateTime.UtcNow - _lastPresenceUpdate);
                    TimeSpan hold = LoadingHold;
                    if (hold > timeSpan)
                        timeSpan = hold;
                    if (timeSpan > TimeSpan.Zero)
                    {
                        await Task.Delay(timeSpan, _lifetimeToken).ConfigureAwait(continueOnCapturedContext: false);
                    }
                    UpdatePresence(force: true);
                }
                catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
                finally
                {
                    Interlocked.Exchange(ref _flushScheduled, 0);
                    lock (_activityGate)
                    {
                        if (!_disposed && _visible && _pendingPresence != null && DiscordIpc.IsReady(_rpcClient))
                            ScheduleFlush();
                    }
                }
            }
        );
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _lifetimeCancellation.Cancel();
            try
            {
                _activityWatcher.OnGameJoin -= _onGameJoinHandler;
                _activityWatcher.OnGameJoining -= OnGameJoining;
                _activityWatcher.OnGameLeave -= _onGameLeaveHandler;
                _activityWatcher.OnRPCMessage -= _onRpcMessageHandler;
            }
            catch { }
            try
            {
                _refreshTimer?.Dispose();
                _refreshTimer = null;
                _partyTimer?.Dispose();
                _partyTimer = null;
                _studioWatchTimer?.Dispose();
                _studioWatchTimer = null;
            }
            catch { }
            DiscordRpcClient? client = _rpcClient;
            if (client != null)
            {
                ReleaseClient(client);
            }
            _messageQueue.Clear();
            lock (_activityGate)
                _gameMessages.Clear();
            _currentPresence = null;
            _pendingPresence = null;
            _originalSnapshot = null;
            lock (_activityGate)
            {
                _gameCancellation?.Cancel();
                _gameCancellation?.Dispose();
                _gameCancellation = null;
            }
            _lifetimeCancellation.Dispose();
            GC.SuppressFinalize(this);
        }
    }

    [GeneratedRegex("\\s*[-|:~/,]+\\s*$")]
    private static partial Regex WipLeftoverSeparators { get; }

    [GeneratedRegex("[\\[\\(\\{]\\s*[\\]\\)\\}]")]
    private static partial Regex WipEmptyBrackets { get; }
}
