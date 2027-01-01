using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.ViewModels.ContextMenu;

internal sealed class ServerHistoryViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private const int SortLatest = 0;

    private const int SortOldest = 1;

    private const int SortPlayed = 2;

    private const int SortName = 3;

    private const int MaxChecksPerRound = 12;

    private const int ReadAttempts = 5;

    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(150);

    private static readonly TimeSpan DetailsTimeout = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan CheckAgainAfter = TimeSpan.FromMinutes(2);

    private readonly ActivityWatcher _activityWatcher;

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private readonly CancellationTokenSource _lifetime = new();

    private readonly CancellationToken _token;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };

    private readonly Dictionary<string, HistoryVisit> _visits = new(StringComparer.Ordinal);

    private readonly Dictionary<string, HistoryGame> _games = new(StringComparer.Ordinal);

    private bool _isLoading;

    private bool _reloadWanted;

    private bool _isChecking;

    private bool _isSignedOut;

    private bool _hasLoaded;

    private bool _disposed;

    private string _error = "";

    private string _searchText = "";

    private int _sortIndex;

    private int _typeIndex;

    public ObservableCollection<HistoryGame> Games { get; } = [];

    public ICommand RefreshCommand { get; }

    public ICommand CopyLinkCommand { get; }

    public ICommand RejoinCommand { get; }

    public ICommand PlayCommand { get; }

    public ICommand CloseWindowCommand { get; }

    public Func<bool>? IsShown { get; set; }

    public event EventHandler? RequestCloseEvent;

    public ServerHistoryViewModel(ActivityWatcher activityWatcher)
    {
        _activityWatcher = activityWatcher ?? throw new ArgumentNullException(nameof(activityWatcher));
        _token = _lifetime.Token;
        RefreshCommand = new RelayCommand(Refresh);
        CopyLinkCommand = new RelayCommand<HistoryVisit>(CopyLink);
        RejoinCommand = new RelayCommand<HistoryVisit>(Rejoin);
        PlayCommand = new RelayCommand<HistoryGame>(Play);
        CloseWindowCommand = new RelayCommand(RequestClose);
        _activityWatcher.OnGameJoin += OnActivityChanged;
        _activityWatcher.OnGameLeave += OnActivityChanged;
        _timer.Tick += OnTimerTick;
        _timer.Start();
        _ = LoadAsync();
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ShowGames();
        }
    }

    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (SetProperty(ref _sortIndex, value))
                ShowGames();
        }
    }

    public int TypeIndex
    {
        get => _typeIndex;
        set
        {
            if (SetProperty(ref _typeIndex, value))
                ShowGames();
        }
    }

    public string Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                NotifyState();
        }
    }

    public bool HasError => Error.Length > 0;

    public bool IsBusy => !_hasLoaded && !HasError;

    public bool IsEmpty => _hasLoaded && !HasError && Games.Count == 0;

    public void OnShown()
    {
        if (!_disposed)
            _ = CheckServersAsync();
    }

    private void OnActivityChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() => _ = LoadAsync());

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (IsShown?.Invoke() == true)
            _ = CheckServersAsync();
    }

    private void Refresh()
    {
        foreach (HistoryVisit visit in _visits.Values.Where(static visit => visit.CanCheck))
            visit.SetCheck(ServerCheck.Unknown);
        _isSignedOut = false;
        _ = LoadAsync(checkAgain: true);
    }

    private async Task LoadAsync(bool checkAgain = false)
    {
        const string LOG_IDENT = "ServerHistoryViewModel::LoadAsync";
        if (_disposed)
            return;
        if (_isLoading)
        {
            _reloadWanted = true;
            return;
        }
        _isLoading = true;
        try
        {
            do
            {
                _reloadWanted = false;
                List<ActivityData> stored = await ReadStoredAsync();
                _token.ThrowIfCancellationRequested();
                Merge(stored);
                _hasLoaded = true;
                Error = "";
                ShowGames();
                await LoadDetailsAsync();
                _token.ThrowIfCancellationRequested();
                Group();
                ShowGames();
            } while (_reloadWanted);
            _ = LoadRegionsAsync();
            _ = CheckServersAsync(checkAgain);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            if (!_disposed)
                Error = Strings.ContextMenu_GameHistory_LoadFailed;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task<List<ActivityData>> ReadStoredAsync()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await Task.Run(HistoryPersister.ReadStored, _token);
            }
            catch (IOException) when (attempt < ReadAttempts)
            {
                await Task.Delay(ReadRetryDelay, _token);
            }
        }
    }

    private void Merge(List<ActivityData> stored)
    {
        List<ActivityData> recorded;
        lock (_activityWatcher.History)
            recorded = [.. _activityWatcher.History];
        ActivityData live = _activityWatcher.Data;
        string? liveKey = _activityWatcher.InGame && live.PlaceId > 0 && live.TimeJoined != default ? PlayTimeStore.GetSessionKey(live) : null;
        if (liveKey != null)
            recorded.Add(live);
        HashSet<string> kept = new(StringComparer.Ordinal);
        foreach (ActivityData session in HistoryPersister.Merge(stored, recorded))
        {
            string key = PlayTimeStore.GetSessionKey(session);
            kept.Add(key);
            if (!_visits.TryGetValue(key, out HistoryVisit? visit))
                _visits[key] = visit = new HistoryVisit(session);
            visit.Update(session, key == liveKey);
        }
        foreach (string old in _visits.Keys.Where(key => !kept.Contains(key)).ToList())
            _visits.Remove(old);
        Group();
    }

    private void Group()
    {
        List<IGrouping<string, HistoryVisit>> groups = _visits.Values.OrderByDescending(static visit => visit.Joined).GroupBy(GameKeyOf).ToList();
        foreach (string old in _games.Keys.Except(groups.Select(static group => group.Key)).ToList())
            _games.Remove(old);
        foreach (IGrouping<string, HistoryVisit> group in groups)
        {
            if (!_games.TryGetValue(group.Key, out HistoryGame? game))
                _games[group.Key] = game = new HistoryGame(group.Key);
            game.Update(group.ToList());
        }
    }

    private static string GameKeyOf(HistoryVisit visit)
    {
        long universeId = visit.Session.UniverseId;
        if (universeId <= 0)
            UniverseDetails.TryGetUniverseForPlace(visit.Session.PlaceId, out universeId);
        return universeId > 0 ? "universe" + universeId : "place" + visit.Session.PlaceId;
    }

    private async Task LoadDetailsAsync()
    {
        const string LOG_IDENT = "ServerHistoryViewModel::LoadDetailsAsync";
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_token);
            timeout.CancelAfter(DetailsTimeout);
            ActivityData[] sessions = _visits.Values.Select(static visit => visit.Session).ToArray();
            await Task.Run(() => UniverseDetails.FetchForEntriesAsync(sessions, timeout.Token), timeout.Token);
        }
        catch (Exception ex) when (!_token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Some game details could not be loaded: " + ex.Message);
        }
    }

    private async Task LoadRegionsAsync()
    {
        const string LOG_IDENT = "ServerHistoryViewModel::LoadRegionsAsync";
        try
        {
            foreach (IGrouping<string, HistoryVisit> server in _visits.Values.Where(static visit => visit.Session.MachineAddressValid).GroupBy(static visit => visit.Session.MachineAddress).ToList())
            {
                ActivityData session = server.First().Session;
                string? region = await Task.Run(() => session.QueryServerLocation(_token), _token);
                _token.ThrowIfCancellationRequested();
                foreach (HistoryVisit visit in server)
                    visit.SetRegion(region);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private async Task CheckServersAsync(bool checkAgain = false)
    {
        const string LOG_IDENT = "ServerHistoryViewModel::CheckServersAsync";
        if (_isChecking || _isSignedOut || _disposed || (!checkAgain && IsShown?.Invoke() != true))
            return;
        _isChecking = true;
        try
        {
            DateTime now = DateTime.UtcNow;
            List<HistoryVisit> due = Games
                .Select(static game => game.Latest)
                .Concat(Games.Where(static game => game.IsExpanded).SelectMany(static game => game.EarlierVisits))
                .Where(visit => visit.CanCheck && now - visit.CheckedAt > CheckAgainAfter)
                .DistinctBy(static visit => visit.Session.JobId)
                .Take(MaxChecksPerRound)
                .ToList();
            foreach (HistoryVisit visit in due)
                visit.SetChecking();
            foreach (HistoryVisit visit in due)
            {
                ActivityData session = visit.Session;
                ServerCheck check = _isSignedOut
                    ? ServerCheck.Unknown
                    : await Task.Run(() => VoidstrapMatchmaker.CheckServerAsync(session.PlaceId, session.JobId, _token), _token);
                _token.ThrowIfCancellationRequested();
                _isSignedOut |= check == ServerCheck.NotSignedIn;
                foreach (HistoryVisit same in _visits.Values.Where(other => other.CanCheck && other.Session.JobId == session.JobId))
                    same.SetCheck(check);
                visit.SetCheck(check);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            _isChecking = false;
        }
    }

    public void OnExpanded() => _ = CheckServersAsync(checkAgain: true);

    private void ShowGames()
    {
        if (_disposed)
            return;
        string text = _searchText.Trim();
        IEnumerable<HistoryGame> games = _games.Values.Where(game => game.Matches(text));
        if (_typeIndex > 0)
            games = games.Where(game => game.Visits.Any(visit => visit.Session.ServerType == (ServerType)(_typeIndex - 1)));
        List<HistoryGame> wanted = (
            _sortIndex switch
            {
                SortOldest => games.OrderBy(static game => game.Latest.Joined),
                SortPlayed => games.OrderByDescending(static game => game.Played),
                SortName => games.OrderBy(static game => game.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => games.OrderByDescending(static game => game.Latest.Joined),
            }
        ).ToList();
        foreach (HistoryGame gone in Games.Except(wanted).ToList())
            Games.Remove(gone);
        for (int index = 0; index < wanted.Count; index++)
        {
            int current = Games.IndexOf(wanted[index]);
            if (current < 0)
                Games.Insert(index, wanted[index]);
            else if (current != index)
                Games.Move(current, index);
        }
        NotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void Rejoin(HistoryVisit? visit)
    {
        if (visit is { CanRejoin: true })
            Launch(visit.Session.GetNativeJoinUri());
    }

    private void Play(HistoryGame? game)
    {
        if (game != null)
            Launch(LaunchInterceptor.BuildExperienceUri(game.StartPlaceId));
    }

    private void Launch(string uri)
    {
        if (LibraryViewModel.TryLaunchPlayer(uri))
            RequestClose();
        else
            Error = Strings.ContextMenu_GameHistory_LaunchFailed;
    }

    private static void CopyLink(HistoryVisit? visit)
    {
        const string LOG_IDENT = "ServerHistoryViewModel::CopyLink";
        if (visit == null)
            return;
        try
        {
            bool sameServer = visit.CanRejoin || visit.IsCurrent;
            ClipboardService.SetText(sameServer ? visit.Session.GetInviteDeeplink() : App.GameInviteLink(visit.Session.PlaceId));
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private void RequestClose() => RequestCloseEvent?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _activityWatcher.OnGameJoin -= OnActivityChanged;
        _activityWatcher.OnGameLeave -= OnActivityChanged;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        _lifetime.Cancel();
        _lifetime.Dispose();
        RequestCloseEvent = null;
        GC.SuppressFinalize(this);
    }
}
