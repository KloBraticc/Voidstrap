using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;
using Voidstrap.Resources;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.UI.ViewModels.Settings;

public class LibraryServersViewModel : NotifyPropertyChangedViewModel
{
    private const string LogIdent = "LibraryServers";

    private const int AvatarAttemptLimit = 3;

    private const int AvatarCardsPerRound = 12;

    private const int MaxAvatarTokens = 6;

    private const int CardsPerPage = 60;

    private const int CardsPerStep = 6;

    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan AvatarRetryDelay = TimeSpan.FromSeconds(2.5);

    private static readonly Size CompactCardSize = new(320, 316);

    private static readonly Size BlockedCardSize = new(320, 338);

    private readonly bool _virtualized;

    private readonly List<ServerCard> _publicAll = new();

    private readonly Dictionary<string, ServerCard> _publicById = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentQueue<(MatchmakerCandidate Candidate, int Generation)> _incoming = new();

    private readonly List<ServerCard> _avatarQueue = new();

    private readonly HashSet<ServerCard> _avatarQueued = new();

    private CancellationTokenSource? _publicCts;

    private CancellationTokenSource? _privateCts;

    private CancellationTokenSource? _placeCts;

    private CancellationTokenSource? _avatarCts;

    private Task<long>? _placeTask;

    private HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);

    private LibraryGameEntry? _game;

    private long _placeId;

    private int _publicGeneration;

    private int _privateGeneration;

    private int _avatarGeneration;

    private int _renderPending;

    private bool _viewActive;

    private bool _publicLoading;

    private bool _replaceOnArrival;

    private bool _hasMoreServers;

    private int _shownLimit = CardsPerPage;

    private int _drawLimit = CardsPerStep;

    private bool _drawPending;

    private bool _privateLoading;

    private bool _avatarsBusy;

    private bool _joining;

    private bool _isServersTabSelected;

    private bool _isPrivateServersTabSelected;

    private bool _publicLoaded;

    private bool _privateLoaded;

    private string _lastCookie = "";

    private string _publicStatus = "";

    private string _privateStatus = "";

    private double _countValue = double.NaN;

    private string _selectedRegion = "";

    private int _sortIndex;

    private bool _hideFull;

    private bool _updatingRegions;

    private long _currentUserId;

    public LibraryServersViewModel(bool virtualized = false)
    {
        _virtualized = virtualized;
        JoinCommand = new AsyncRelayCommand<ServerCard>(JoinAsync);
        RefreshCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => _ = LoadPublicAsync());
        LoadMoreCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(LoadMore);
        RefreshPrivateCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => _ = LoadPrivateAsync(true));
        OpenCreateCommand = new AsyncRelayCommand(CreateAsync);
        ManageCommand = new CommunityToolkit.Mvvm.Input.RelayCommand<ServerCard>(Manage);
        Servers.CollectionChanged += OnServersChanged;
    }

    private void OnServersChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(PublicProgressVisibility));

    public event EventHandler? ShownFromStart;

    public Visibility PublicProgressVisibility => _publicLoading && Servers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public ObservableCollection<ServerCard> Servers { get; } = new();

    public ObservableCollection<ServerCard> PrivateServers { get; } = new();

    public ObservableCollection<string> Regions { get; } = new();

    public Size CardSize => _blocked.Count > 0 ? BlockedCardSize : CompactCardSize;

    public ICommand JoinCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand LoadMoreCommand { get; }

    public bool HasMoreServers
    {
        get => _hasMoreServers;
        private set => SetProperty(ref _hasMoreServers, value);
    }

    public ICommand RefreshPrivateCommand { get; }

    public ICommand OpenCreateCommand { get; }

    public ICommand ManageCommand { get; }

    public Visibility CreateButtonVisibility => _lastCookie.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool PublicLoading
    {
        get => _publicLoading;
        private set
        {
            if (SetProperty(ref _publicLoading, value))
            {
                OnPropertyChanged(nameof(PublicStatusVisibility));
                OnPropertyChanged(nameof(PublicProgressVisibility));
            }
        }
    }

    public string PublicStatus
    {
        get => _publicStatus;
        private set
        {
            if (SetProperty(ref _publicStatus, value))
                OnPropertyChanged(nameof(PublicStatusVisibility));
        }
    }

    public Visibility PublicStatusVisibility => string.IsNullOrEmpty(_publicStatus) ? Visibility.Collapsed : Visibility.Visible;

    public bool PrivateLoading
    {
        get => _privateLoading;
        private set
        {
            if (SetProperty(ref _privateLoading, value))
                OnPropertyChanged(nameof(PrivateStatusVisibility));
        }
    }

    public string PrivateStatus
    {
        get => _privateStatus;
        private set
        {
            if (SetProperty(ref _privateStatus, value))
                OnPropertyChanged(nameof(PrivateStatusVisibility));
        }
    }

    public Visibility PrivateStatusVisibility => string.IsNullOrEmpty(_privateStatus) ? Visibility.Collapsed : Visibility.Visible;

    public double CountValue
    {
        get => _countValue;
        private set => SetProperty(ref _countValue, value);
    }

    public string CountFormat => Strings.ContextMenu_ServerBrowser_Count;

    public string SelectedRegion
    {
        get => _selectedRegion;
        set
        {
            if (_updatingRegions)
                return;
            string region = value ?? "";
            if (SetProperty(ref _selectedRegion, region))
                ShowFromStart();
        }
    }

    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (SetProperty(ref _sortIndex, value))
                ShowFromStart();
        }
    }

    public bool HideFull
    {
        get => _hideFull;
        set
        {
            if (SetProperty(ref _hideFull, value))
                ShowFromStart();
        }
    }

    public bool IsServersTabSelected
    {
        get => _isServersTabSelected;
        set
        {
            if (!SetProperty(ref _isServersTabSelected, value) || !value)
                return;
            EnsureAccountFresh();
            if (!_viewActive || _game == null)
                return;
            if (!_publicLoaded && !_publicLoading)
                _ = LoadPublicAsync();
            else
                QueuePendingAvatars();
        }
    }

    public bool IsPrivateServersTabSelected
    {
        get => _isPrivateServersTabSelected;
        set
        {
            if (!SetProperty(ref _isPrivateServersTabSelected, value) || !value)
                return;
            EnsureAccountFresh();
            if (!_viewActive || _game == null)
                return;
            if (!_privateLoaded && !_privateLoading)
                _ = LoadPrivateAsync(false);
            else
                QueuePendingAvatars();
        }
    }

    public void SetGame(LibraryGameEntry? game)
    {
        EnsureAccountFresh();
        if (_game != null && game != null && IsSameGame(_game, game))
        {
            _game = game;
            if (!_viewActive)
                return;
            StartPublic();
            if (_isPrivateServersTabSelected && !_privateLoaded && !_privateLoading)
                _ = LoadPrivateAsync(false);
            return;
        }

        _game = game;
        Interlocked.Increment(ref _publicGeneration);
        Interlocked.Increment(ref _privateGeneration);
        Interlocked.Exchange(ref _placeId, 0);
        CancelPublic();
        CancelPrivate();
        CancelPlaceLookup();
        DropAvatarQueue();
        ClearPublic();
        _incoming.Clear();
        PrivateServers.Clear();
        ResetRegions();
        PublicStatus = "";
        PrivateStatus = "";
        _publicLoaded = false;
        _privateLoaded = false;
        if (game == null || !_viewActive)
            return;
        StartPublic();
        if (_isPrivateServersTabSelected)
            _ = LoadPrivateAsync(false);
    }

    public void SetViewActive(bool active)
    {
        if (_viewActive == active)
            return;
        _viewActive = active;
        if (active)
        {
            EnsureAccountFresh();
            if (_game == null)
                return;
            StartPublic();
            if (_isPrivateServersTabSelected && !_privateLoaded && !_privateLoading)
                _ = LoadPrivateAsync(false);
            QueuePendingAvatars();
            return;
        }

        bool wasPublicLoading = _publicLoading;
        bool wasPrivateLoading = _privateLoading;
        int generation = Volatile.Read(ref _publicGeneration);
        Interlocked.Increment(ref _publicGeneration);
        Interlocked.Increment(ref _privateGeneration);
        CancelPublic();
        CancelPrivate();
        CancelPlaceLookup();
        DropAvatarQueue();
        if (wasPublicLoading)
        {
            _ = DrainIncoming(generation);
            StopLocating();
            UpdateRegions(keepSelected: false);
            Rebuild();
            _publicLoaded = _publicAll.Count > 0;
            if (!_joining)
                PublicStatus = "";
        }
        if (wasPrivateLoading)
        {
            _privateLoaded = false;
            if (!_joining)
                PrivateStatus = "";
        }
    }

    private void StartPublic()
    {
        if (_publicLoaded || _publicLoading)
            return;
        if (_isServersTabSelected)
            _ = LoadPublicAsync();
        else if (_game != null)
        {
            if (_virtualized)
                PublicStatus = Strings.ContextMenu_ServerBrowser_Loading;
            _ = PrepareServersAsync(_game);
        }
    }

    private async Task PrepareServersAsync(LibraryGameEntry game)
    {
        try
        {
            PrefetchLikelyPlace(game);
            long placeId = await ResolvePlaceAsync(game, CancellationToken.None);
            if (_viewActive && !_publicLoaded && !_publicLoading && _game != null && IsSameGame(_game, game))
                await Task.Run(() => VoidstrapMatchmaker.PrefetchServersAsync(placeId));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LogIdent, "The server list could not be prepared early: " + ex.Message);
        }
    }

    private void PrefetchLikelyPlace(LibraryGameEntry game)
    {
        if (Volatile.Read(ref _placeId) <= 0)
            _ = Task.Run(() => VoidstrapMatchmaker.PrefetchServersAsync(game.PlaceId));
    }

    private void ClearPublic()
    {
        _publicAll.Clear();
        _publicById.Clear();
        Servers.Clear();
        _replaceOnArrival = false;
        _shownLimit = CardsPerPage;
        _drawLimit = CardsPerStep;
        HasMoreServers = false;
        CountValue = double.NaN;
    }

    private void StopLocating()
    {
        foreach (ServerCard card in _publicAll)
            card.StopLocating();
    }

    private void LoadMore()
    {
        _shownLimit += CardsPerPage;
        Rebuild();
    }

    private void ShowFromStart()
    {
        _shownLimit = CardsPerPage;
        _drawLimit = CardsPerStep;
        Rebuild();
        ShownFromStart?.Invoke(this, EventArgs.Empty);
    }

    public async Task LoadPublicAsync()
    {
        if (!_viewActive)
            return;
        LibraryGameEntry? game = _game;
        if (game == null)
            return;
        EnsureAccountFresh();
        CancelPublic();
        int generation = Interlocked.Increment(ref _publicGeneration);
        _publicLoaded = false;
        _incoming.Clear();
        _replaceOnArrival = _publicAll.Count > 0;
        if (Regions.Count == 0)
            ResetRegions();
        PublicLoading = true;
        PublicStatus = _replaceOnArrival ? "" : Strings.ContextMenu_ServerBrowser_Loading;
        using CancellationTokenSource request = new(ScanTimeout);
        _publicCts = request;
        try
        {
            PrefetchLikelyPlace(game);
            long placeId = await ResolvePlaceAsync(game, request.Token);
            if (generation != Volatile.Read(ref _publicGeneration))
                return;
            if (placeId <= 0)
            {
                PublicStatus = Strings.ContextMenu_ServerBrowser_Failed;
                return;
            }
            if (ActivityWatcher.ServerListRateLimited)
            {
                PublicStatus = Strings.ContextMenu_ServerBrowser_RateLimited;
                return;
            }
            _blocked = VoidstrapMatchmaker.GetBlockedDatacenters();
            OnPropertyChanged(nameof(CardSize));
            string preferred = ServerMatchmaker.ResolvePreferredDatacenterKey(placeId);
            CancellationToken token = request.Token;
            MatchmakerServerScan scan = await Task.Run(() => VoidstrapMatchmaker.ScanServersAsync(
                placeId,
                preferred,
                null,
                candidate => QueueResults([candidate], generation),
                token,
                servers => QueueResults(servers, generation),
                locateFullestFirst: true), token);
            if (generation != Volatile.Read(ref _publicGeneration))
                return;
            _ = DrainIncoming(generation);
            if (_replaceOnArrival)
                ClearPublic();
            foreach (MatchmakerCandidate server in scan.Servers)
                _ = AddOrLocate(server);
            StopLocating();
            UpdateRegions(keepSelected: false);
            Rebuild();
            _publicLoaded = _publicAll.Count > 0
                || scan.Status is MatchmakerScanStatus.Ok or MatchmakerScanStatus.NoServers or MatchmakerScanStatus.AllBlocked or MatchmakerScanStatus.AllFar;
            if (!_joining)
                PublicStatus = _publicAll.Count > 0 && scan.Status == MatchmakerScanStatus.Ok ? "" : DescribeScan(scan);
        }
        catch (OperationCanceledException)
        {
            if (generation == Volatile.Read(ref _publicGeneration))
                FinishPartialScan(generation);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LogIdent, "The public server list could not be loaded: " + ex.Message);
            if (generation == Volatile.Read(ref _publicGeneration))
                FinishPartialScan(generation);
        }
        finally
        {
            if (ReferenceEquals(_publicCts, request))
            {
                _publicCts = null;
                PublicLoading = false;
            }
        }
    }

    public async Task LoadPrivateAsync(bool force)
    {
        if (!_viewActive)
            return;
        LibraryGameEntry? game = _game;
        if (game == null)
            return;
        EnsureAccountFresh();
        if (_privateLoaded && !force)
            return;
        CancelPrivate();
        int generation = Interlocked.Increment(ref _privateGeneration);
        _privateLoaded = false;
        PrivateServers.Clear();
        PrivateLoading = true;
        PrivateStatus = Strings.Library_Servers_PrivateLoading;
        using CancellationTokenSource request = new(ScanTimeout);
        _privateCts = request;
        try
        {
            long placeId = await ResolvePlaceAsync(game, request.Token);
            if (generation != Volatile.Read(ref _privateGeneration))
                return;
            if (placeId <= 0)
            {
                PrivateStatus = Strings.Library_Servers_PrivateUnavailable;
                return;
            }
            Task<RobloxAccount?> accountTask = RobloxCookie.GetAccountAsync(request.Token);
            (PrivateServersStatus status, List<RobloxPrivateServer> servers) = await RobloxServers.GetPrivateServersAsync(placeId, request.Token);
            _currentUserId = (await accountTask)?.UserId ?? 0;
            if (generation != Volatile.Read(ref _privateGeneration))
                return;
            foreach (RobloxPrivateServer server in servers)
            {
                ServerCard card = ServerCard.ForPrivate(server, _currentUserId);
                PrivateServers.Add(card);
                QueueAvatars(card);
            }
            _privateLoaded = status is PrivateServersStatus.Ready or PrivateServersStatus.NotSignedIn || PrivateServers.Count > 0;
            if (!_joining)
            {
                PrivateStatus = status switch
                {
                    PrivateServersStatus.NotSignedIn => Strings.Library_Servers_PrivateSignedOut,
                    PrivateServersStatus.Unavailable => Strings.Library_Servers_PrivateUnavailable,
                    _ => PrivateServers.Count == 0 ? Strings.Library_Servers_PrivateEmpty : ""
                };
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == Volatile.Read(ref _privateGeneration) && !_joining)
                PrivateStatus = Strings.Library_Servers_PrivateUnavailable;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LogIdent, "Private servers could not be loaded: " + ex.Message);
            if (generation == Volatile.Read(ref _privateGeneration) && !_joining)
                PrivateStatus = Strings.Library_Servers_PrivateUnavailable;
        }
        finally
        {
            if (ReferenceEquals(_privateCts, request))
            {
                _privateCts = null;
                PrivateLoading = false;
            }
        }
    }

    private Task JoinAsync(ServerCard? card)
    {
        long placeId = Volatile.Read(ref _placeId);
        if (_joining || card == null || !card.CanJoin || placeId <= 0 || (card.JobId.Length == 0 && card.AccessCode.Length == 0))
            return Task.CompletedTask;
        _joining = true;
        bool privateServer = card.AccessCode.Length > 0;
        string joining = string.Format(Strings.ContextMenu_ServerBrowser_Joining, card.Region.Length > 0 ? card.Region : card.Title);
        if (privateServer)
        {
            PrivateStatus = joining;
        }
        else
        {
            int generation = Volatile.Read(ref _publicGeneration);
            Interlocked.Increment(ref _publicGeneration);
            CancelPublic();
            _ = DrainIncoming(generation);
            StopLocating();
            if (_publicAll.Count > 0)
                _publicLoaded = true;
            PublicStatus = joining;
        }
        try
        {
            string uri = LaunchInterceptor.BuildExperienceUri(placeId, privateServer ? null : card.JobId, privateServer ? card.AccessCode : null);
            if (!LibraryViewModel.TryLaunchPlayer(uri))
            {
                SetJoinFailed(privateServer);
                return Task.CompletedTask;
            }
            if (!LaunchHandler.ShouldKeepCurrentSettingsWindow())
                Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LogIdent, "The selected server could not be opened: " + ex.Message);
            SetJoinFailed(privateServer);
        }
        finally
        {
            _joining = false;
        }
        return Task.CompletedTask;
    }

    private async Task CreateAsync()
    {
        LibraryGameEntry? game = _game;
        if (game == null)
            return;
        PrivateServerOffer? offer = null;
        long? robux = null;
        try
        {
            using CancellationTokenSource request = new(ScanTimeout);
            long placeId = await ResolvePlaceAsync(game, request.Token);
            if (placeId > 0)
            {
                Task<PrivateServerOffer?> offerTask = RobloxServers.GetPrivateServerOfferAsync(placeId, request.Token);
                Task<long?> robuxTask = LoadRobuxAsync(request.Token);
                offer = await offerTask;
                robux = await robuxTask;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LogIdent, "The private server price could not be loaded: " + ex.Message);
        }
        if (_game == null || !IsSameGame(_game, game))
            return;
        if (offer == null)
        {
            Frontend.ShowMessageBox(Strings.Library_Servers_PrivateUnavailable, MessageBoxImage.Warning);
            return;
        }
        if (!offer.CanCreate)
        {
            Frontend.ShowMessageBox(Strings.Library_PrivateServers_Create_NotAllowed, MessageBoxImage.Information);
            return;
        }
        if (offer.Price > 0 && robux is long balance && balance < offer.Price)
        {
            Frontend.ShowMessageBox(string.Format(Strings.Library_PrivateServers_Create_NotEnough, offer.Price - balance), MessageBoxImage.Warning);
            return;
        }
        string prompt = Strings.Library_PrivateServers_Create_Name;
        if (offer.Price > 0)
        {
            prompt = string.Format(Strings.Library_PrivateServers_Create_Price, offer.Price)
                + (robux is long have ? "\n" + string.Format(Strings.Library_PrivateServers_Create_Balance, have) : "")
                + "\n\n"
                + prompt;
        }
        TextInputDialog dialog = new(prompt, string.Empty)
        {
            Title = Strings.Library_PrivateServers_Create,
            AcceptText = offer.Price > 0 ? string.Format(Strings.Library_PrivateServers_Create_Buy, offer.Price) : Strings.Library_PrivateServers_Create,
            MaxLength = 50,
        };
        dialog.ShowOwnedDialog();
        string name = dialog.Value.Trim();
        if (!dialog.Confirmed || name.Length == 0)
            return;
        string confirm = string.Format(Strings.Library_PrivateServers_Create_Confirm, name, offer.Price);
        if (robux is long current)
            confirm += "\n\n" + string.Format(Strings.Library_PrivateServers_Create_Remaining, current, Math.Max(0, current - offer.Price));
        if (
            offer.Price > 0
            && Frontend.ShowMessageBox(
                confirm,
                MessageBoxImage.Question,
                MessageBoxButton.YesNo,
                MessageBoxResult.No
            ) != MessageBoxResult.Yes
        )
            return;
        long universeId = offer.UniverseId > 0 ? offer.UniverseId : game.UniverseId;
        RobloxPrivateServer? server = null;
        string error = "";
        try
        {
            using CancellationTokenSource request = new(ScanTimeout);
            (server, error) = await RobloxServers.CreatePrivateServerAsync(universeId, name, offer.Price, request.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LogIdent, "The private server could not be created: " + ex.Message);
        }
        if (server == null)
            Frontend.ShowMessageBox(string.Format(Strings.Library_PrivateServers_Create_Failed, error).Trim(), MessageBoxImage.Error);
        if (_game != null && IsSameGame(_game, game))
            _ = LoadPrivateAsync(true);
    }

    private static async Task<long?> LoadRobuxAsync(CancellationToken token)
    {
        RobloxAccount? account = await RobloxCookie.GetAccountAsync(token);
        return account == null ? null : await RobloxEconomy.GetRobuxAsync(account.UserId, token);
    }

    private void Manage(ServerCard? card)
    {
        if (card is not { CanManage: true, VipServerId: > 0 })
            return;
        PrivateServerSettingsDialog dialog = new(card.VipServerId, card.Title);
        dialog.ShowOwnedDialog();
        if (dialog.Changed)
            _ = LoadPrivateAsync(true);
    }

    private void SetJoinFailed(bool privateServer)
    {
        if (privateServer)
            PrivateStatus = Strings.ContextMenu_ServerBrowser_JoinFailed;
        else
            PublicStatus = Strings.ContextMenu_ServerBrowser_JoinFailed;
    }

    private static bool IsSameGame(LibraryGameEntry first, LibraryGameEntry second)
    {
        if (ReferenceEquals(first, second))
            return true;
        if (first.UniverseId > 0 && second.UniverseId > 0)
            return first.UniverseId == second.UniverseId;
        return first.PlaceId > 0 && first.PlaceId == second.PlaceId;
    }

    private void EnsureAccountFresh()
    {
        string currentCookie = RobloxCookie.Get() ?? "";
        if (string.Equals(_lastCookie, currentCookie, StringComparison.Ordinal))
            return;
        bool hadPrevious = _lastCookie.Length > 0 || _publicLoaded || _privateLoaded;
        _lastCookie = currentCookie;
        OnPropertyChanged(nameof(CreateButtonVisibility));
        if (!hadPrevious)
            return;
        _publicLoaded = false;
        _privateLoaded = false;
    }

    private async Task<long> ResolvePlaceAsync(LibraryGameEntry game, CancellationToken token)
    {
        long known = Volatile.Read(ref _placeId);
        if (known > 0)
            return known;
        Task<long>? inflight = _placeTask;
        if (inflight == null || inflight.IsCompleted)
        {
            CancelPlaceLookup();
            CancellationTokenSource cts = new(ScanTimeout);
            _placeCts = cts;
            inflight = ResolvePlaceCoreAsync(game, cts.Token);
            _placeTask = inflight;
        }
        return await inflight.WaitAsync(token).ConfigureAwait(true);
    }

    private async Task<long> ResolvePlaceCoreAsync(LibraryGameEntry game, CancellationToken token)
    {
        long placeId = await LibraryViewModel.ResolveStartPlaceAsync(game, token).ConfigureAwait(true);
        if (placeId > 0 && _game != null && IsSameGame(_game, game))
            Interlocked.CompareExchange(ref _placeId, placeId, 0);
        return placeId;
    }

    private void CancelPublic()
    {
        CancellationTokenSource? previous = _publicCts;
        _publicCts = null;
        PublicLoading = false;
        if (previous == null)
            return;
        previous.Cancel();
        previous.Dispose();
    }

    private void CancelPrivate()
    {
        CancellationTokenSource? previous = _privateCts;
        _privateCts = null;
        PrivateLoading = false;
        if (previous == null)
            return;
        previous.Cancel();
        previous.Dispose();
    }

    private void CancelPlaceLookup()
    {
        _placeTask = null;
        CancellationTokenSource? previous = _placeCts;
        _placeCts = null;
        if (previous == null)
            return;
        previous.Cancel();
        previous.Dispose();
    }

    private void QueueResults(IReadOnlyList<MatchmakerCandidate> candidates, int generation)
    {
        if (generation != Volatile.Read(ref _publicGeneration))
            return;
        foreach (MatchmakerCandidate candidate in candidates)
            _incoming.Enqueue((candidate, generation));
        if (Interlocked.Exchange(ref _renderPending, 1) != 0)
            return;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            Interlocked.Exchange(ref _renderPending, 0);
            return;
        }
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushIncoming));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _renderPending, 0);
        }
    }

    private void FlushIncoming()
    {
        Interlocked.Exchange(ref _renderPending, 0);
        if (!_publicLoading || _incoming.IsEmpty)
            return;
        int generation = Volatile.Read(ref _publicGeneration);
        (bool added, bool located) = DrainIncoming(generation);
        if (!added && !located)
            return;
        UpdateRegions(keepSelected: true);
        if (added || LocationChangesOrder())
            Rebuild();
        if (_publicAll.Count > 0 && !_joining)
            PublicStatus = "";
    }

    private bool LocationChangesOrder() =>
        _sortIndex == 2
        || _blocked.Count > 0
        || (Regions.Count > 0 && !string.IsNullOrEmpty(_selectedRegion) && !string.Equals(_selectedRegion, Regions[0], StringComparison.Ordinal));

    private (bool Added, bool Located) DrainIncoming(int generation)
    {
        bool added = false;
        bool located = false;
        while (_incoming.TryDequeue(out (MatchmakerCandidate Candidate, int Generation) item))
        {
            if (item.Generation != generation)
                continue;
            if (_replaceOnArrival)
            {
                _replaceOnArrival = false;
                _publicAll.Clear();
                _publicById.Clear();
                _shownLimit = CardsPerPage;
                _drawLimit = CardsPerStep;
            }
            if (AddOrLocate(item.Candidate))
                added = true;
            else
                located = true;
        }
        return (added, located);
    }

    private bool AddOrLocate(MatchmakerCandidate server)
    {
        bool blocked = server.Datacenter != null && _blocked.Contains(VoidstrapMatchmaker.BlockKey(server.Datacenter));
        if (_publicById.TryGetValue(server.JobId, out ServerCard? card))
        {
            if (server.Datacenter != null && !card.IsLocated)
                card.Locate(server, blocked);
            return false;
        }
        card = ServerCard.ForPublic(server, false, blocked, locating: true);
        _publicById[server.JobId] = card;
        _publicAll.Add(card);
        return true;
    }

    private void FinishPartialScan(int generation)
    {
        _ = DrainIncoming(generation);
        StopLocating();
        UpdateRegions(keepSelected: false);
        Rebuild();
        _publicLoaded = _publicAll.Count > 0;
        if (_publicLoaded && !_replaceOnArrival)
        {
            if (!_joining)
                PublicStatus = "";
        }
        else if (!_joining)
        {
            PublicStatus = Strings.ContextMenu_ServerBrowser_Failed;
        }
    }

    private static string DescribeScan(MatchmakerServerScan scan) => scan.Status switch
    {
        MatchmakerScanStatus.SignedOut => Strings.ContextMenu_ServerBrowser_SignedOut,
        MatchmakerScanStatus.NoLocation => Strings.ContextMenu_ServerBrowser_NoLocation,
        MatchmakerScanStatus.NoServers => Strings.ContextMenu_ServerBrowser_NoServers,
        MatchmakerScanStatus.Unresolved => Strings.ContextMenu_ServerBrowser_Unresolved,
        MatchmakerScanStatus.RateLimited => Strings.ContextMenu_ServerBrowser_RateLimited,
        MatchmakerScanStatus.AllBlocked => Strings.ContextMenu_ServerBrowser_AllBlocked,
        MatchmakerScanStatus.AllFar => Strings.ContextMenu_ServerBrowser_AllFar,
        _ => ""
    };

    private void ResetRegions()
    {
        string allRegions = Strings.ContextMenu_ServerBrowser_AllRegions;
        _updatingRegions = true;
        try
        {
            for (int index = Regions.Count - 1; index >= 1; index--)
                Regions.RemoveAt(index);
            if (Regions.Count == 0)
                Regions.Add(allRegions);
            else if (!string.Equals(Regions[0], allRegions, StringComparison.Ordinal))
                Regions[0] = allRegions;
            _selectedRegion = Regions[0];
        }
        finally
        {
            _updatingRegions = false;
        }
        OnPropertyChanged(nameof(SelectedRegion));
    }

    private void UpdateRegions(bool keepSelected)
    {
        string allRegions = Strings.ContextMenu_ServerBrowser_AllRegions;
        List<string> regions = _publicAll.Select(card => card.Region).Where(region => region.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(region => region, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (keepSelected && !string.IsNullOrEmpty(_selectedRegion)
            && !string.Equals(_selectedRegion, allRegions, StringComparison.Ordinal)
            && !regions.Contains(_selectedRegion, StringComparer.OrdinalIgnoreCase))
        {
            regions.Add(_selectedRegion);
            regions.Sort(StringComparer.CurrentCultureIgnoreCase);
        }
        if (Regions.Count == regions.Count + 1 && string.Equals(Regions[0], allRegions, StringComparison.Ordinal)
            && regions.Select((region, index) => string.Equals(Regions[index + 1], region, StringComparison.Ordinal)).All(same => same))
            return;
        _updatingRegions = true;
        try
        {
            for (int index = Regions.Count - 1; index >= 1; index--)
            {
                if (!regions.Contains(Regions[index], StringComparer.OrdinalIgnoreCase))
                    Regions.RemoveAt(index);
            }
            foreach (string region in regions)
            {
                if (Regions.Contains(region, StringComparer.OrdinalIgnoreCase))
                    continue;
                int insertAt = Regions.Count;
                for (int index = 1; index < Regions.Count; index++)
                {
                    if (string.Compare(Regions[index], region, StringComparison.CurrentCultureIgnoreCase) > 0)
                    {
                        insertAt = index;
                        break;
                    }
                }
                Regions.Insert(insertAt, region);
            }
            if (Regions.Count == 0)
                Regions.Add(allRegions);
            else if (!string.Equals(Regions[0], allRegions, StringComparison.Ordinal))
                Regions[0] = allRegions;
            if (!Regions.Contains(_selectedRegion))
                _selectedRegion = Regions[0];
        }
        finally
        {
            _updatingRegions = false;
        }
        OnPropertyChanged(nameof(SelectedRegion));
    }

    private bool MatchesFilters(ServerCard card)
    {
        if (_hideFull && card.IsFull)
            return false;
        string allRegions = Regions.Count > 0 ? Regions[0] : Strings.ContextMenu_ServerBrowser_AllRegions;
        return string.IsNullOrEmpty(_selectedRegion) || string.Equals(_selectedRegion, allRegions, StringComparison.Ordinal)
            || string.Equals(card.Region, _selectedRegion, StringComparison.OrdinalIgnoreCase);
    }

    private void Rebuild()
    {
        IEnumerable<ServerCard> query = _publicAll.Where(MatchesFilters);
        query = _sortIndex switch
        {
            1 => query.OrderBy(card => card.IsBlocked).ThenBy(card => card.Playing),
            2 => query.OrderBy(card => card.IsBlocked).ThenBy(card => card.Ping).ThenByDescending(card => card.Playing),
            _ => query.OrderBy(card => card.IsBlocked).ThenByDescending(card => card.Playing)
        };
        List<ServerCard> cards = query.ToList();
        List<ServerCard> shown = cards.Take(_virtualized ? _shownLimit : Math.Min(_shownLimit, _drawLimit)).ToList();
        ReplaceServers(shown);
        HasMoreServers = cards.Count > _shownLimit;
        if (shown.Count < Math.Min(cards.Count, _shownLimit) && !_drawPending)
        {
            _drawPending = true;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrawMore));
        }
        CountValue = _publicAll.Count > 0 ? cards.Count : double.NaN;
        foreach (ServerCard card in shown)
            QueueAvatars(card);
    }

    private void DrawMore()
    {
        _drawPending = false;
        _drawLimit += CardsPerStep;
        Rebuild();
    }

    private void ReplaceServers(List<ServerCard> cards)
    {
        if (cards.Count == 0)
        {
            if (Servers.Count > 0)
                Servers.Clear();
            return;
        }
        HashSet<ServerCard> targetSet = new(cards);
        for (int index = Servers.Count - 1; index >= 0; index--)
        {
            if (!targetSet.Contains(Servers[index]))
                Servers.RemoveAt(index);
        }
        for (int index = 0; index < cards.Count; index++)
        {
            ServerCard card = cards[index];
            if (index < Servers.Count)
            {
                if (ReferenceEquals(Servers[index], card))
                    continue;
                int existingIndex = Servers.IndexOf(card);
                if (existingIndex > index)
                    Servers.Move(existingIndex, index);
                else
                    Servers.Insert(index, card);
            }
            else
            {
                Servers.Add(card);
            }
        }
    }

    private static bool HasMissingAvatars(ServerCard card)
    {
        int limit = Math.Min(Math.Min(card.Avatars.Count, card.Tokens.Length), MaxAvatarTokens);
        for (int index = 0; index < limit; index++)
        {
            if (!card.Avatars[index].IsMore && string.IsNullOrEmpty(card.Avatars[index].Url))
                return true;
        }
        return false;
    }

    private void QueuePendingAvatars()
    {
        if (!_viewActive)
            return;
        if (_isPrivateServersTabSelected)
        {
            foreach (ServerCard card in PrivateServers)
                QueueAvatars(card);
            foreach (ServerCard card in Servers)
                QueueAvatars(card);
        }
        else
        {
            foreach (ServerCard card in Servers)
                QueueAvatars(card);
            foreach (ServerCard card in PrivateServers)
                QueueAvatars(card);
        }
    }

    private void QueueAvatars(ServerCard card)
    {
        if (!_viewActive || card.AvatarsRequested || card.Tokens.Length == 0 || card.AvatarAttempts >= AvatarAttemptLimit || !HasMissingAvatars(card))
            return;
        card.AvatarsRequested = true;
        if (!_avatarQueued.Add(card))
            return;
        _avatarQueue.Add(card);
        if (!_avatarsBusy)
            _ = LoadQueuedAvatarsAsync();
    }

    private void DropAvatarQueue()
    {
        Interlocked.Increment(ref _avatarGeneration);
        CancellationTokenSource? previous = _avatarCts;
        _avatarCts = null;
        if (previous != null)
        {
            previous.Cancel();
            previous.Dispose();
        }
        foreach (ServerCard card in _avatarQueue)
        {
            if (HasMissingAvatars(card))
                card.AvatarsRequested = false;
        }
        _avatarQueue.Clear();
        _avatarQueued.Clear();
    }

    private CancellationToken EnsureAvatarToken()
    {
        if (_avatarCts == null || _avatarCts.IsCancellationRequested)
        {
            _avatarCts?.Dispose();
            _avatarCts = new CancellationTokenSource();
        }
        return _avatarCts.Token;
    }

    private async Task LoadQueuedAvatarsAsync()
    {
        if (_avatarsBusy || !_viewActive)
            return;
        _avatarsBusy = true;
        int generation = Volatile.Read(ref _avatarGeneration);
        CancellationToken token = EnsureAvatarToken();
        try
        {
            while (_avatarQueue.Count > 0 && _viewActive && generation == Volatile.Read(ref _avatarGeneration))
            {
                HashSet<ServerCard> preferredSet = _isPrivateServersTabSelected
                    ? new HashSet<ServerCard>(PrivateServers)
                    : new HashSet<ServerCard>(Servers);
                List<ServerCard> batch = new(AvatarCardsPerRound);
                for (int index = 0; index < _avatarQueue.Count && batch.Count < AvatarCardsPerRound; index++)
                {
                    if (preferredSet.Contains(_avatarQueue[index]))
                        batch.Add(_avatarQueue[index]);
                }
                for (int index = 0; index < _avatarQueue.Count && batch.Count < AvatarCardsPerRound; index++)
                {
                    if (!preferredSet.Contains(_avatarQueue[index]))
                        batch.Add(_avatarQueue[index]);
                }
                foreach (ServerCard card in batch)
                {
                    _avatarQueue.Remove(card);
                    _avatarQueued.Remove(card);
                }

                List<string> tokens = new();
                foreach (ServerCard card in batch)
                {
                    int limit = Math.Min(Math.Min(card.Avatars.Count, card.Tokens.Length), MaxAvatarTokens);
                    for (int index = 0; index < limit; index++)
                    {
                        if (!card.Avatars[index].IsMore && string.IsNullOrEmpty(card.Avatars[index].Url) && !string.IsNullOrEmpty(card.Tokens[index]))
                            tokens.Add(card.Tokens[index]);
                    }
                }
                tokens = tokens.Distinct(StringComparer.Ordinal).ToList();
                if (tokens.Count == 0)
                    continue;

                Dictionary<string, string> urls;
                try
                {
                    urls = await RobloxServers.GetHeadshotsAsync(tokens, token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    foreach (ServerCard card in batch)
                    {
                        if (HasMissingAvatars(card))
                            card.AvatarsRequested = false;
                    }
                    break;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(LogIdent, "Player pictures could not be loaded: " + ex.Message);
                    foreach (ServerCard card in batch)
                    {
                        if (HasMissingAvatars(card))
                            card.AvatarsRequested = false;
                    }
                    continue;
                }

                if (generation != Volatile.Read(ref _avatarGeneration))
                {
                    foreach (ServerCard card in batch)
                    {
                        if (HasMissingAvatars(card))
                            card.AvatarsRequested = false;
                    }
                    break;
                }

                List<ServerCard> retry = new();
                foreach (ServerCard card in batch)
                {
                    bool missing = false;
                    int limit = Math.Min(Math.Min(card.Avatars.Count, card.Tokens.Length), MaxAvatarTokens);
                    for (int index = 0; index < limit; index++)
                    {
                        if (card.Avatars[index].IsMore || !string.IsNullOrEmpty(card.Avatars[index].Url))
                            continue;
                        if (urls.TryGetValue(card.Tokens[index], out string? url))
                            card.Avatars[index].Url = url;
                        else
                            missing = true;
                    }
                    if (missing && ++card.AvatarAttempts < AvatarAttemptLimit)
                    {
                        card.AvatarsRequested = false;
                        retry.Add(card);
                    }
                }
                if (retry.Count > 0)
                    _ = RetryAvatarsAsync(retry, generation, token);
            }
        }
        finally
        {
            _avatarsBusy = false;
            if (_viewActive && _avatarQueue.Count > 0 && generation == Volatile.Read(ref _avatarGeneration))
                _ = LoadQueuedAvatarsAsync();
        }
    }

    private async Task RetryAvatarsAsync(List<ServerCard> cards, int generation, CancellationToken token)
    {
        try
        {
            await Task.Delay(AvatarRetryDelay, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!_viewActive || generation != Volatile.Read(ref _avatarGeneration))
            return;
        foreach (ServerCard card in cards)
            QueueAvatars(card);
    }
}
