using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.ContextMenu;

internal sealed class ServerInformationViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private sealed class Row(string name, Func<ActivityData, CancellationToken, Task<TimeSpan>> load)
    {
        private bool _loading;
        private DateTime _nextUtc = DateTime.MinValue;

        public async Task RefreshAsync(ActivityData data, CancellationToken token)
        {
            if (_loading || DateTime.UtcNow < _nextUtc)
                return;
            _loading = true;
            TimeSpan wait = RetryInterval;
            try
            {
                wait = await load(data, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("ServerInformationViewModel::" + name, "This part could not be refreshed: " + ex.Message);
            }
            finally
            {
                _nextUtc = DateTime.UtcNow + wait;
                _loading = false;
            }
        }
    }

    private const int MaxVisibleFriends = 5;
    private const int IconDecodeWidth = 128;
    private const double FriendPictureSize = 40;

    private static readonly TimeSpan Finished = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FriendsInterval = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan FriendsRetryInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LocationRetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UptimeRetryInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan WarmDelay = TimeSpan.FromSeconds(3);

    private readonly ActivityWatcher _activity;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer;
    private ActivityData _data = null!;
    private CancellationTokenSource _session = new();
    private Row[] _rows = [];
    private bool _active;
    private bool _disposed;
    private bool _friendsKnown;

    private string _instanceId = string.Empty;
    private string _serverType = string.Empty;
    private string _gameName = string.Empty;
    private ImageSource? _gameIcon;
    private string _username = string.Empty;
    private string _playerCount = string.Empty;
    private string _playerCountHint = string.Empty;
    private string _serverLocation = string.Empty;
    private string _uptime = string.Empty;
    private IReadOnlyList<ServerFriend> _friends = [];
    private string _friendsHeader = string.Empty;
    private string _friendsStatus = string.Empty;
    private Visibility _friendsVisibility = Visibility.Collapsed;

    public string InstanceId
    {
        get => _instanceId;
        private set => SetProperty(ref _instanceId, value);
    }

    public string ServerType
    {
        get => _serverType;
        private set => SetProperty(ref _serverType, value);
    }

    public string GameName
    {
        get => _gameName;
        private set => SetProperty(ref _gameName, value);
    }

    public ImageSource? GameIcon
    {
        get => _gameIcon;
        private set => SetProperty(ref _gameIcon, value);
    }

    public string Username
    {
        get => _username;
        private set => SetProperty(ref _username, value);
    }

    public string PlayerCount
    {
        get => _playerCount;
        private set => SetProperty(ref _playerCount, value);
    }

    public string PlayerCountHint
    {
        get => _playerCountHint;
        private set
        {
            if (SetProperty(ref _playerCountHint, value))
                OnPropertyChanged(nameof(PlayerCountHintVisibility));
        }
    }

    public Visibility PlayerCountHintVisibility => VisibleWhen(_playerCountHint.Length > 0);

    public string ServerLocation
    {
        get => _serverLocation;
        private set => SetProperty(ref _serverLocation, value);
    }

    public Visibility ServerLocationVisibility => VisibleWhen(App.Settings.Prop.ShowServerDetails);

    public string Uptime
    {
        get => _uptime;
        private set
        {
            bool shown = _uptime.Length > 0;
            if (SetProperty(ref _uptime, value) && shown != value.Length > 0)
                OnPropertyChanged(nameof(UptimeVisibility));
        }
    }

    public Visibility UptimeVisibility => VisibleWhen(_uptime.Length > 0);

    public IReadOnlyList<ServerFriend> VisibleFriends => _friends.Count > MaxVisibleFriends ? _friends.Take(MaxVisibleFriends).ToArray() : _friends;

    public Visibility FriendsListVisibility => VisibleWhen(_friends.Count > 0);

    public string MoreFriendsText => _friends.Count > MaxVisibleFriends ? "+" + (_friends.Count - MaxVisibleFriends) : string.Empty;

    public string MoreFriendsToolTip => string.Join(", ", _friends.Skip(MaxVisibleFriends).Select(static friend => friend.ToolTipText));

    public Visibility MoreFriendsVisibility => VisibleWhen(_friends.Count > MaxVisibleFriends);

    public string FriendsHeader
    {
        get => _friendsHeader;
        private set => SetProperty(ref _friendsHeader, value);
    }

    public string FriendsStatus
    {
        get => _friendsStatus;
        private set
        {
            if (SetProperty(ref _friendsStatus, value))
                OnPropertyChanged(nameof(FriendsStatusVisibility));
        }
    }

    public Visibility FriendsStatusVisibility => VisibleWhen(_friendsStatus.Length > 0);

    public Visibility FriendsVisibility
    {
        get => _friendsVisibility;
        private set => SetProperty(ref _friendsVisibility, value);
    }

    public IRelayCommand CopyInstanceIdCommand { get; }

    private bool InServer => _activity.InGame && _data.PlaceId > 0 && !string.IsNullOrEmpty(_data.JobId);

    public ServerInformationViewModel(ActivityWatcher activity)
    {
        _activity = activity;
        CopyInstanceIdCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(CopyInstanceId, () => InServer);
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        _activity.OnGameJoin += OnSessionChanged;
        _activity.OnGameLeave += OnSessionChanged;
        BeginSession();
    }

    public static async Task WarmAsync(ActivityWatcher activity, ActivityData data, CancellationToken token)
    {
        const string LOG_IDENT = "ServerInformationViewModel::WarmAsync";
        try
        {
            await Task.Delay(WarmDelay, token).ConfigureAwait(false);
            List<Task> loads = [activity.GetServerPlayerSnapshotAsync()];
            if (App.Settings.Prop.ShowServerDetails)
                loads.Add(data.QueryServerLocationWithRetry(token));
            if (data.UserId > 0)
            {
                loads.Add(UserDetails.Fetch(data.UserId, token));
                loads.Add(WarmFriendsAsync(data, token));
            }
            await Task.WhenAll(loads).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The server information could not be loaded ahead of time: " + ex.Message);
        }
    }

    private static async Task WarmFriendsAsync(ActivityData data, CancellationToken token)
    {
        FriendsInServerResult result = await RobloxPresence.GetFriendsInServerAsync(data.UserId, data.JobId, token).ConfigureAwait(false);
        await DynamicRenderSystem
            .PrefetchAllAsync(
                result.Friends.Take(MaxVisibleFriends).Select(static friend => friend.HeadshotUrl).Where(static url => url.Length > 0),
                FriendPictureSize,
                FriendPictureSize,
                1
            )
            .ConfigureAwait(false);
    }

    public void SetActive(bool active)
    {
        if (_disposed || _active == active)
            return;
        _active = active;
        if (!active)
        {
            _timer.Stop();
            return;
        }
        if (ReferenceEquals(_data, _activity.Data))
            ShowKnown();
        else
            BeginSession();
        Refresh();
        _timer.Start();
    }

    private void OnSessionChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RestartSession);

    private void RestartSession()
    {
        if (_disposed)
            return;
        BeginSession();
        if (_active)
            Refresh();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        ShowUptime();
        Refresh();
    }

    private void BeginSession()
    {
        _session.Cancel();
        _session.Dispose();
        _session = new CancellationTokenSource();
        _data = _activity.Data;
        _rows =
        [
            new(nameof(LoadGameAsync), LoadGameAsync),
            new(nameof(LoadAccountAsync), LoadAccountAsync),
            new(nameof(LoadPlayersAsync), LoadPlayersAsync),
            new(nameof(LoadLocationAsync), LoadLocationAsync),
            new(nameof(LoadUptimeAsync), LoadUptimeAsync),
            new(nameof(LoadFriendsAsync), LoadFriendsAsync),
        ];
        bool inServer = InServer;
        string waiting = inServer ? Strings.Common_Loading : Strings.Common_NotAvailable;
        InstanceId = inServer ? _data.JobId : waiting;
        ServerType = inServer ? _data.ServerType.ToTranslatedString() : waiting;
        GameName = waiting;
        GameIcon = null;
        Username = waiting;
        PlayerCount = waiting;
        PlayerCountHint = string.Empty;
        ServerLocation = waiting;
        _friendsKnown = false;
        SetFriends([]);
        FriendsHeader = Strings.Ui_Session_FriendsInThisServer;
        FriendsStatus = Strings.Ui_Session_LookingForFriends;
        FriendsVisibility = VisibleWhen(inServer);
        CopyInstanceIdCommand.NotifyCanExecuteChanged();
        ShowKnown();
    }

    private void ShowKnown()
    {
        OnPropertyChanged(nameof(ServerLocationVisibility));
        ShowUptime();
        if (!InServer)
            return;
        ShowGame();
        if (UserDetails.LoadFromCache(_data.UserId) is { } account)
            ShowAccount(account);
        if (_activity.GetKnownServerPlayers() is { } players)
            ShowPlayers(players);
        if (_data.GetKnownServerLocation() is { Length: > 0 } location)
            ServerLocation = location;
        if (RobloxPresence.GetKnownFriendsInServer(_data.UserId, _data.JobId) is { } friends)
            ShowFriends(friends);
    }

    private void Refresh()
    {
        if (!InServer)
            return;
        ActivityData data = _data;
        CancellationToken token = _session.Token;
        foreach (Row row in _rows)
            _ = PortableOverlay.RunAsync(Application.Current, () => row.RefreshAsync(data, token));
    }

    private async Task<TimeSpan> LoadGameAsync(ActivityData data, CancellationToken token)
    {
        try
        {
            await UniverseDetails.FetchForEntriesAsync([data], token);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                ShowGame();
                if (data.UniverseDetails?.Data == null)
                    GameName = string.Format(Strings.ContextMenu_ServerBrowser_Place, data.PlaceId);
            }
        }
        token.ThrowIfCancellationRequested();
        if (GameIcon == null && data.UniverseDetails?.Thumbnail?.ImageUrl is { Length: > 0 } url)
        {
            ImageSource? icon = await AppImage.LoadAsync(url, IconDecodeWidth, token);
            token.ThrowIfCancellationRequested();
            GameIcon = icon;
        }
        return GameIcon == null ? RetryInterval : Finished;
    }

    private void ShowGame()
    {
        if (_data.UniverseDetails is not { Data: { } game } details)
            return;
        GameName = game.Name;
        if (GameIcon == null && details.Thumbnail?.ImageUrl is { Length: > 0 } url)
            GameIcon = AppImage.LoadCachedBitmap(url, IconDecodeWidth);
    }

    private async Task<TimeSpan> LoadAccountAsync(ActivityData data, CancellationToken token)
    {
        if (data.UserId <= 0)
        {
            Username = Strings.Common_NotAvailable;
            return PollInterval;
        }
        try
        {
            UserDetails account = await UserDetails.Fetch(data.UserId, token);
            token.ThrowIfCancellationRequested();
            ShowAccount(account);
            return Finished;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            string id = data.UserId.ToString(CultureInfo.InvariantCulture);
            Username =
                _activity.GetPlayerLogSnapshot().LastOrDefault(player => player.UserId.Trim() == id)?.Username ?? Strings.Common_NotAvailable;
            return RetryInterval;
        }
    }

    private void ShowAccount(UserDetails account)
    {
        string name = account.Data.Name;
        string displayName = account.Data.DisplayName;
        Username =
            string.IsNullOrWhiteSpace(displayName) || string.Equals(name, displayName, StringComparison.Ordinal)
                ? name
                : $"{displayName} (@{name})";
    }

    private async Task<TimeSpan> LoadPlayersAsync(ActivityData data, CancellationToken token)
    {
        ServerPlayerSnapshot snapshot = await _activity.GetServerPlayerSnapshotAsync();
        token.ThrowIfCancellationRequested();
        ShowPlayers(snapshot);
        return PollInterval;
    }

    private void ShowPlayers(ServerPlayerSnapshot snapshot)
    {
        if (snapshot.State == ServerPlayerCountState.NotInGame)
            return;
        string count =
            snapshot.Playing > 0 ? (snapshot.MaxPlayers > 0 ? $"{snapshot.Playing}/{snapshot.MaxPlayers}" : snapshot.Playing.ToString(Locale.CurrentCulture))
            : snapshot.MaxPlayers > 0 ? string.Format(Strings.ServerInfo_PlayerCount_MaxOnly, snapshot.MaxPlayers)
            : Strings.ServerInfo_PlayerCount_Unknown;
        PlayerCount =
            snapshot.GameTotal > 0 ? count + "  •  " + string.Format(Strings.ServerInfo_PlayerCount_InGame, snapshot.GameTotal) : count;
        PlayerCountHint = BuildPlayerCountHint(snapshot);
    }

    private static string BuildPlayerCountHint(ServerPlayerSnapshot snapshot)
    {
        DateTime now = DateTime.UtcNow;
        bool stale = snapshot.Playing > 0 && snapshot.UpdatedUtc.HasValue;
        string age = snapshot.UpdatedUtc is { } updated ? FormatDuration(now - updated) : string.Empty;
        string retry = FormatDuration((snapshot.RetryUtc ?? now) - now);
        return snapshot.State switch
        {
            ServerPlayerCountState.Live => snapshot.UpdatedUtc is { } live && now - live >= TimeSpan.FromMinutes(1)
                ? string.Format(Strings.ServerInfo_Hint_Updated, age)
                : string.Empty,
            ServerPlayerCountState.Full => Strings.ServerInfo_Hint_Full,
            ServerPlayerCountState.RateLimited => stale
                ? string.Format(Strings.ServerInfo_Hint_RateLimitedStale, age, retry)
                : string.Format(Strings.ServerInfo_Hint_RateLimited, retry),
            ServerPlayerCountState.NotListed => stale
                ? string.Format(Strings.ServerInfo_Hint_NotListedStale, age)
                : string.Format(Strings.ServerInfo_Hint_NotListed, retry),
            ServerPlayerCountState.PrivateNotListed => Strings.ServerInfo_Hint_PrivateNotListed,
            ServerPlayerCountState.PrivateSignedOut => Strings.ServerInfo_Hint_PrivateSignedOut,
            ServerPlayerCountState.Reserved => Strings.ServerInfo_Hint_Reserved,
            ServerPlayerCountState.Unavailable => stale
                ? string.Format(Strings.ServerInfo_Hint_UnavailableStale, age, retry)
                : string.Format(Strings.ServerInfo_Hint_Unavailable, retry),
            _ => string.Empty,
        };
    }

    private static string FormatDuration(TimeSpan span)
    {
        int seconds = Math.Max(1, (int)Math.Ceiling(span.TotalSeconds));
        if (seconds < 60)
            return seconds + "s";
        int minutes = seconds / 60;
        int rest = seconds % 60;
        return rest == 0 || minutes >= 10 ? minutes + "m" : minutes + "m " + rest + "s";
    }

    private async Task<TimeSpan> LoadLocationAsync(ActivityData data, CancellationToken token)
    {
        if (!App.Settings.Prop.ShowServerDetails)
            return PollInterval;
        string? location = await Task.Run(() => data.QueryServerLocationWithRetry(token), token);
        token.ThrowIfCancellationRequested();
        bool found = !string.IsNullOrWhiteSpace(location);
        ServerLocation = found ? location! : Strings.ContextMenu_ServerBrowser_UnknownLocation;
        return found ? Finished : LocationRetryInterval;
    }

    private async Task<TimeSpan> LoadUptimeAsync(ActivityData data, CancellationToken token)
    {
        if (data.ServerStartedUtc == null)
        {
            ServerStartLookup lookup = await Task.Run(() => VoidstrapMatchmaker.GetServerStartAsync(data.PlaceId, data.JobId, token), token);
            token.ThrowIfCancellationRequested();
            if (lookup.Status == ServerStartStatus.Found)
                data.ServerStartedUtc ??= lookup.StartedUtc;
            ShowUptime();
        }
        return data.ServerStartedUtc.HasValue ? Finished : UptimeRetryInterval;
    }

    private void ShowUptime()
    {
        DateTimeOffset? started = InServer ? _data.ServerStartedUtc ?? VoidstrapMatchmaker.KnownServerStart(_data.JobId) : null;
        Uptime = started.HasValue ? FormatUptime(DateTimeOffset.UtcNow - started.Value) : string.Empty;
    }

    internal static string FormatUptime(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        if (elapsed.TotalDays >= 1.0)
            return $"{(int)elapsed.TotalDays}d {elapsed.Hours}h {elapsed.Minutes:00}m {elapsed.Seconds:00}s";
        if (elapsed.TotalHours >= 1.0)
            return $"{elapsed.Hours}h {elapsed.Minutes:00}m {elapsed.Seconds:00}s";
        return $"{elapsed.Minutes}m {elapsed.Seconds:00}s";
    }

    private async Task<TimeSpan> LoadFriendsAsync(ActivityData data, CancellationToken token)
    {
        if (data.UserId <= 0)
            return PollInterval;
        FriendsInServerResult result = await Task.Run(() => RobloxPresence.GetFriendsInServerAsync(data.UserId, data.JobId, token), token);
        token.ThrowIfCancellationRequested();
        ShowFriends(result);
        return result.Status == FriendsInServerStatus.Unavailable ? FriendsRetryInterval : FriendsInterval;
    }

    private void ShowFriends(FriendsInServerResult result)
    {
        bool answered = result.Status != FriendsInServerStatus.Unavailable;
        if (!answered && _friendsKnown)
            return;
        _friendsKnown = answered;
        SetFriends(result.Friends);
        FriendsHeader = result.HeaderText;
        FriendsStatus = result.StatusText;
    }

    private void SetFriends(IReadOnlyList<ServerFriend> friends)
    {
        if (_friends.SequenceEqual(friends))
            return;
        _friends = friends;
        OnPropertyChanged(nameof(VisibleFriends));
        OnPropertyChanged(nameof(FriendsListVisibility));
        OnPropertyChanged(nameof(MoreFriendsText));
        OnPropertyChanged(nameof(MoreFriendsToolTip));
        OnPropertyChanged(nameof(MoreFriendsVisibility));
    }

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void CopyInstanceId()
    {
        if (!ClipboardService.SetText(InstanceId))
            Frontend.ShowMessageBox(Strings.Ui_Mcp_CopyFailed, MessageBoxImage.Warning);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _activity.OnGameJoin -= OnSessionChanged;
        _activity.OnGameLeave -= OnSessionChanged;
        _session.Cancel();
        _session.Dispose();
        GC.SuppressFinalize(this);
    }
}
