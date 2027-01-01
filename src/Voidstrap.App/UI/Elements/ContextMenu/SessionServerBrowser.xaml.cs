using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Voidstrap.Extensions;
using Voidstrap.Integrations;
using Voidstrap.Models.Entities;
using Voidstrap.Resources;
using Voidstrap.UI.ViewModels.ContextMenu;
using Voidstrap.Utility;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionServerBrowser : Window, IDockPanelView
{
    private enum BrowserTab
    {
        Public,
        Private,
        Recent,
    }

    private const string AllRegions = "All regions";
    private const double CardMinWidth = 260;
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ScanLifetime = TimeSpan.FromSeconds(20);
    private readonly ActivityWatcher _activity;
    private readonly ServerMatchmaker? _matchmaker;
    private readonly ActivityData _gameData;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly List<ServerCard> _all = new();
    private readonly ConcurrentQueue<(int Generation, MatchmakerCandidate Candidate)> _incoming = new();
    private readonly Dictionary<string, ServerCard> _byId = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _listed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<ServerRow> _rows = new();
    private readonly HashSet<ServerCard> _avatarQueue = new();
    private readonly DispatcherTimer _avatarTimer;
    private List<ServerCard> _private = new();
    private List<ServerCard> _recent = new();
    private BrowserTab _tab = BrowserTab.Public;
    private CancellationTokenSource? _scanCts;
    private string? _bestJobId;
    private long _placeId;
    private int _columns = 3;
    private bool _rescanPending;
    private int _scanGeneration;
    private int _renderPending;
    private bool _started;
    private bool _busy;
    private bool _joining;
    private bool _closed;
    private int _placeGeneration;
    private bool _privateLoading;
    private bool _privateLoaded;
    private bool _joinBestWhenReady;
    private bool _avatarsLoading;
    private bool _panelVisible;
    private DateTime _scannedUtc;

    public SessionServerBrowser(ActivityWatcher activity, ServerMatchmaker? matchmaker = null)
        : this(activity, matchmaker, activity.Data.PlaceId, activity.Data.GameName) { }

    public SessionServerBrowser(ActivityWatcher activity, ServerMatchmaker? matchmaker, long placeId, string? gameName = null)
    {
        _lifetimeToken = _lifetime.Token;
        _activity = activity;
        _matchmaker = matchmaker;
        _placeId = placeId > 0 ? placeId : activity.Data.PlaceId;
        _gameData =
            _placeId == activity.Data.PlaceId
                ? activity.Data
                : new ActivityData
                {
                    PlaceId = _placeId,
                    UniverseDetails = new UniverseDetails { Data = new GameDetailResponse { Name = gameName ?? string.Empty } },
                };
        InitializeComponent();
        if (_placeId != activity.Data.PlaceId && !string.IsNullOrEmpty(gameName))
            Title = $"{gameName} - {Strings.Ui_Session_Servers}";
        _avatarTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
        _avatarTimer.Tick += OnAvatarTimerTick;
        ServerList.ItemsSource = _rows;
        RegionBox.Items.Add(AllRegions);
        RegionBox.SelectedIndex = 0;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnAvatarTimerTick(object? sender, EventArgs e)
    {
        _avatarTimer.Stop();
        _ = PortableOverlay.RunAsync(this, LoadQueuedAvatarsAsync);
    }

    public bool StaysLoaded => ReferenceEquals(_gameData, _activity.Data);

    public void Preload()
    {
        if (!_closed && !_busy)
            ShowKnownServers();
    }

    public void SetPanelVisible(bool visible)
    {
        _panelVisible = visible;
        if (_closed)
            return;
        if (!visible)
        {
            _joinBestWhenReady = false;
            _rescanPending = false;
            _scanCts?.Cancel();
            return;
        }
        if (_tab == BrowserTab.Recent)
        {
            LoadRecentServers();
            Render();
        }
        if (!_started)
            Start();
        else if (!_joining && (_busy || DateTime.UtcNow - _scannedUtc >= ScanLifetime))
            _ = PortableOverlay.RunAsync(this, ScanServersAsync);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (IsVisible)
            Start();
    }

    private void Start()
    {
        if (_started)
            return;
        _started = true;
        if (_placeId != _activity.Data.PlaceId)
            CurrentServerCard.Visibility = Visibility.Collapsed;
        else
            _ = PortableOverlay.RunAsync(this, LoadCurrentServerAsync);
        _ = PortableOverlay.RunAsync(this, () => LoadPlacesAsync(_gameData));
        _ = PortableOverlay.RunAsync(this, ScanServersAsync);
    }

    // ---- The server you are in ----

    private async Task LoadCurrentServerAsync()
    {
        ActivityData data = _gameData;
        TypeText.Text = data.ServerType.ToTranslatedString();
        InstanceText.Text = data.JobId;
        InstanceText.ToolTip = data.JobId;
        LocationText.Text = "Looking up";
        UptimeText.Text = data.ServerStartedUtc is DateTimeOffset started
            ? ServerInformationViewModel.FormatUptime(DateTimeOffset.UtcNow - started)
            : "Looking up";
        try
        {
            Task<string?> location = data.QueryServerLocation(_lifetimeToken);
            Task<ServerStartLookup>? start = data.ServerStartedUtc.HasValue
                ? null
                : VoidstrapMatchmaker.GetServerStartAsync(data.PlaceId, data.JobId, _lifetimeToken);
            string? place = await location;
            if (_closed)
                return;
            LocationText.Text = string.IsNullOrWhiteSpace(place) ? "Unavailable" : place;
            LocationText.ToolTip = LocationText.Text;
            if (start != null)
            {
                ServerStartLookup lookup = await start;
                if (_closed)
                    return;
                if (lookup.Status == ServerStartStatus.Found)
                    data.ServerStartedUtc ??= lookup.StartedUtc;
            }
            UptimeText.Text = data.ServerStartedUtc is DateTimeOffset known
                ? ServerInformationViewModel.FormatUptime(DateTimeOffset.UtcNow - known)
                : "Unavailable";
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionServerBrowser", "The current server could not be described: " + ex.Message);
            if (!_closed && LocationText.Text == "Looking up")
                LocationText.Text = "Unavailable";
            if (!_closed && UptimeText.Text == "Looking up")
                UptimeText.Text = "Unavailable";
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e) =>
        _ = PortableOverlay.RunAsync(this, () => CopyButton_ClickAsync(sender, e));

    private async Task CopyButton_ClickAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Voidstrap.Utility.ClipboardService.SetText(_gameData.JobId))
                return;
            CopyGlyph.Text = "";
            await Task.Delay(1200);
            if (!_closed)
                CopyGlyph.Text = "";
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionServerBrowser", "The instance ID could not be copied: " + ex.Message);
        }
    }

    private ServerCard? FindClosestJoinableServer(bool locatedOnly) =>
        _all.FirstOrDefault(card =>
            card.CanJoin && !card.IsFull && !card.IsBlocked && card.Server != null && _listed.Contains(card.JobId) && string.Equals(card.JobId, _bestJobId, StringComparison.OrdinalIgnoreCase)
        )
        ?? _all.Where(card => card.CanJoin && !card.IsFull && card.Server != null && !card.IsBlocked && _listed.Contains(card.JobId) && (card.IsLocated || !locatedOnly))
            .OrderBy(card => card.Ping)
            .FirstOrDefault();

    private void ClosestButton_Click(object sender, RoutedEventArgs e)
    {
        if (FindClosestJoinableServer(_busy) is { } best)
        {
            _ = PortableOverlay.RunAsync(this, () => JoinAsync(best));
            return;
        }
        // Still scanning, the best server is joined as soon as the scan settles
        _joinBestWhenReady = true;
        ShowStatus("Finding the closest server");
        if (!_busy)
            _ = PortableOverlay.RunAsync(this, ScanServersAsync);
    }

    private void HopButton_Click(object sender, RoutedEventArgs e)
    {
        List<ServerCard> choices = _all.Where(card => card.CanJoin && card.Server != null && !card.IsBlocked && !card.IsFull && _listed.Contains(card.JobId)).ToList();
        if (choices.Any(card => card.IsLocated))
            choices.RemoveAll(card => !card.IsLocated);
        if (choices.Count == 0)
        {
            ShowStatus(_busy ? "Still looking for servers, try again in a moment" : "There is no other server to hop to");
            return;
        }
        _ = PortableOverlay.RunAsync(this, () => JoinAsync(choices[Random.Shared.Next(choices.Count)]));
    }

    // ---- Tabs ----

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_started || _closed)
            return;
        _tab =
            ReferenceEquals(sender, PrivateTab) ? BrowserTab.Private
            : ReferenceEquals(sender, RecentTab) ? BrowserTab.Recent
            : BrowserTab.Public;
        FilterBar.Visibility = _tab == BrowserTab.Public ? Visibility.Visible : Visibility.Collapsed;
        ShowStatus(string.Empty);
        if (_tab == BrowserTab.Private && !_privateLoaded && !_privateLoading)
            _ = PortableOverlay.RunAsync(this, LoadPrivateServersAsync);
        else if (_tab == BrowserTab.Recent)
            LoadRecentServers();
        Render();
        UpdateLoadingBar();
        ScrollToTop();
    }

    private void UpdateLoadingBar()
    {
        bool loading = _joining || (_tab == BrowserTab.Public && _busy) || (_tab == BrowserTab.Private && _privateLoading);
        LoadingBar.Visibility = loading && _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStatus(string text)
    {
        bool covered = _rows.Count > 0;
        StatusText.Text = covered ? string.Empty : text;
        ScanSummaryText.Text = covered ? text : string.Empty;
    }

    private void ScrollToTop()
    {
        if (_rows.Count > 0)
            ServerList.ScrollIntoView(_rows[0]);
    }

    private async Task LoadPrivateServersAsync()
    {
        int generation = _placeGeneration;
        _privateLoading = true;
        UpdateLoadingBar();
        try
        {
            (PrivateServersStatus status, List<RobloxPrivateServer> servers) = await RobloxServers.GetPrivateServersAsync(
                _placeId,
                _lifetimeToken
            );
            if (_closed || generation != _placeGeneration)
                return;
            _privateLoaded = status == PrivateServersStatus.Ready;
            _private = servers.Select(server => ServerCard.ForPrivate(server)).ToList();
            if (_tab == BrowserTab.Private)
            {
                Render();
                StatusText.Text = status switch
                {
                    PrivateServersStatus.NotSignedIn => "Sign in to Roblox to see your private servers.",
                    PrivateServersStatus.Unavailable => Strings.Library_Servers_PrivateUnavailable,
                    _ => _private.Count == 0 ? "You have no private servers for this game." : string.Empty,
                };
            }
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed && generation == _placeGeneration && _tab == BrowserTab.Private)
                StatusText.Text = Strings.Library_Servers_PrivateUnavailable;
            App.Logger.WriteWarning("SessionServerBrowser", "Private servers could not be loaded: " + ex.Message);
        }
        finally
        {
            if (!_closed && generation == _placeGeneration)
            {
                _privateLoading = false;
                UpdateLoadingBar();
            }
        }
    }

    private void LoadRecentServers()
    {
        List<ActivityData> history;
        lock (_activity.History)
            history = _activity.History.ToList();
        _recent = history
            .Where(entry =>
                !string.IsNullOrEmpty(entry.JobId)
                && (entry.PlaceId == _placeId || (_gameData.UniverseId > 0 && entry.UniverseId == _gameData.UniverseId))
                && !string.Equals(entry.JobId, _gameData.JobId, StringComparison.OrdinalIgnoreCase)
            )
            .GroupBy(entry => entry.JobId, StringComparer.OrdinalIgnoreCase)
            .Select(group => ServerCard.ForRecent(group.First()))
            .ToList();
        StatusText.Text = _recent.Count == 0 ? "Servers you leave or teleport out of in this game show up here." : string.Empty;
    }

    // ---- Public servers ----

    private async Task ScanServersAsync()
    {
        if (_closed)
            return;
        if (_busy)
        {
            // A different place was picked mid scan, scan again once this one stops
            _rescanPending = true;
            _scanCts?.Cancel();
            return;
        }
        if (!_activity.InGame || _placeId <= 0)
        {
            _joinBestWhenReady = false;
            StatusText.Text = Strings.ContextMenu_ServerBrowser_NotInGame;
            return;
        }
        if (ActivityWatcher.ServerListRateLimited)
        {
            _joinBestWhenReady = false;
            ShowKnownServers();
            StopLocating();
            ShowStatus(Strings.ContextMenu_ServerBrowser_RateLimited);
            return;
        }

        _busy = true;
        int generation = ++_scanGeneration;
        _incoming.Clear();
        _listed.Clear();
        _bestJobId = null;
        ShowKnownServers();
        UpdateLoadingBar();
        if (!_joinBestWhenReady)
            ShowStatus(Strings.ContextMenu_ServerBrowser_Loading);
        RefreshButton.IsEnabled = false;
        using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        request.CancelAfter(ScanTimeout);
        _scanCts = request;
        try
        {
            long placeId = _placeId;
            MatchmakerServerScan scan = await VoidstrapMatchmaker.ScanServersAsync(
                placeId,
                ServerMatchmaker.ResolvePreferredDatacenterKey(placeId),
                placeId == _gameData.PlaceId ? _gameData.JobId : null,
                candidate => QueueResults([candidate], generation),
                request.Token,
                servers => QueueResults(servers, generation)
            );
            if (_closed || _rescanPending)
                return;
            DrainIncoming();
            _bestJobId = scan.Best?.JobId;
            foreach (MatchmakerCandidate server in scan.Servers)
                _ = AddOrLocate(server);
            StopLocating();
            if (scan.Listed > 0)
            {
                _scannedUtc = DateTime.UtcNow;
                ForgetUnlisted();
                RememberServers(placeId);
            }
            UpdateRegions();
            Render();
            if (_tab == BrowserTab.Public)
            {
                string status = DescribeScan(scan);
                ShowStatus(
                    status.Length == 0 && scan.Listed > 0
                        ? $"Found {_all.Count(card => card.IsLocated)} of {scan.Listed} listed servers"
                        : status
                );
            }
            if (_joinBestWhenReady)
            {
                _joinBestWhenReady = false;
                if (FindClosestJoinableServer(false) is { } best)
                    _ = PortableOverlay.RunAsync(this, () => JoinAsync(best));
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!_closed && !_rescanPending)
                FinishPartialScan();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionServerBrowser", "The matchmaker server scan could not be loaded: " + ex.Message);
            if (!_closed)
                FinishPartialScan();
        }
        finally
        {
            if (ReferenceEquals(_scanCts, request))
                _scanCts = null;
            _busy = false;
            if (!_closed)
            {
                UpdateLoadingBar();
                RefreshButton.IsEnabled = true;
                if (_rescanPending && (_panelVisible || IsVisible))
                {
                    _rescanPending = false;
                    _ = PortableOverlay.RunAsync(this, ScanServersAsync);
                }
            }
        }
    }

    // Lists the start place and its subplaces; the picker only shows when there is more than one
    private async Task LoadPlacesAsync(ActivityData data)
    {
        try
        {
            await UniverseDetails.FetchForEntriesAsync(new[] { data }, _lifetimeToken);
            if (_closed)
                return;
            long universeId = data.UniverseId > 0 ? data.UniverseId : data.UniverseDetails?.Data?.Id ?? 0;
            long rootPlaceId = data.UniverseDetails?.Data?.RootPlaceId ?? 0;
            List<RobloxPlace> places =
                universeId > 0
                    ? await RobloxPlaces.GetUniversePlacesAsync(universeId, rootPlaceId, _lifetimeToken)
                    : new List<RobloxPlace>();
            if (_closed)
                return;
            if (!places.Any(place => place.Id == data.PlaceId))
                places.Insert(
                    0,
                    new RobloxPlace
                    {
                        Id = data.PlaceId,
                        Name = data.GameName,
                        IsRoot = data.PlaceId == rootPlaceId,
                    }
                );
            if (places.Count > 1)
            {
                List<PlaceOption> options = places
                    .Select(place => new PlaceOption(place.Id, place.IsRoot ? place.Name + "  (start place)" : place.Name))
                    .ToList();
                PlaceBox.SelectionChanged -= PlaceBox_SelectionChanged;
                PlaceBox.ItemsSource = options;
                PlaceBox.SelectedItem = options.FirstOrDefault(option => option.Id == _placeId);
                PlaceBox.SelectionChanged += PlaceBox_SelectionChanged;
                PlaceBox.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionServerBrowser", "The places of this game could not be loaded: " + ex.Message);
        }
    }

    private void PlaceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_closed || PlaceBox.SelectedItem is not PlaceOption option || option.Id == _placeId)
            return;
        _placeId = option.Id;
        _placeGeneration++;
        _privateLoading = false;
        _privateLoaded = false;
        _private.Clear();
        _scanGeneration++;
        _all.Clear();
        _byId.Clear();
        _bestJobId = null;
        _joinBestWhenReady = false;
        ShowKnownServers();
        ScrollToTop();
        _ = PortableOverlay.RunAsync(this, ScanServersAsync);
    }

    private void FinishPartialScan()
    {
        _joinBestWhenReady = false;
        DrainIncoming();
        StopLocating();
        UpdateRegions();
        Render();
        if (_tab == BrowserTab.Public)
            ShowStatus(_listed.Count == 0 ? Strings.ContextMenu_ServerBrowser_Failed : string.Empty);
    }

    private void ShowKnownServers()
    {
        _blocked = VoidstrapMatchmaker.GetBlockedDatacenters();
        if (_all.Count == 0)
        {
            foreach (MatchmakerCandidate server in ServerListMemory.Find(_placeId))
                Add(server);
            UpdateRegions();
        }
        Render();
    }

    private void RememberServers(long placeId) =>
        ServerListMemory.Remember(placeId, _all.Select(static card => card.Server).OfType<MatchmakerCandidate>().ToList());

    private void ForgetUnlisted()
    {
        _all.RemoveAll(card => !_listed.Contains(card.JobId));
        foreach (string gone in _byId.Keys.Where(jobId => !_listed.Contains(jobId)).ToList())
            _byId.Remove(gone);
    }

    private static string DescribeScan(MatchmakerServerScan scan) =>
        scan.Status switch
        {
            MatchmakerScanStatus.SignedOut => Strings.ContextMenu_ServerBrowser_SignedOut,
            MatchmakerScanStatus.NoLocation => Strings.ContextMenu_ServerBrowser_NoLocation,
            MatchmakerScanStatus.NoServers => Strings.ContextMenu_ServerBrowser_NoServers,
            MatchmakerScanStatus.Unresolved => Strings.ContextMenu_ServerBrowser_Unresolved,
            MatchmakerScanStatus.RateLimited => Strings.ContextMenu_ServerBrowser_RateLimited,
            MatchmakerScanStatus.AllBlocked => Strings.ContextMenu_ServerBrowser_AllBlocked,
            MatchmakerScanStatus.AllFar => Strings.ContextMenu_ServerBrowser_AllFar,
            _ => string.Empty,
        };

    private void QueueResults(IReadOnlyList<MatchmakerCandidate> candidates, int generation)
    {
        // Results from a scan that was replaced, for example by picking another place, are dropped
        if (_closed || generation != Volatile.Read(ref _scanGeneration))
            return;
        foreach (MatchmakerCandidate candidate in candidates)
            _incoming.Enqueue((generation, candidate));
        if (Interlocked.Exchange(ref _renderPending, 1) != 0)
            return;
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushIncoming));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _renderPending, 0);
        }
    }

    private void FlushIncoming()
    {
        Interlocked.Exchange(ref _renderPending, 0);
        if (_closed || !_busy)
            return;
        (bool added, bool located) = DrainIncoming();
        if (!added && !located)
            return;
        UpdateRegions();
        if (_tab == BrowserTab.Public && (added || LocationChangesOrder()))
            Render();
        UpdateLoadingBar();
        if (_tab == BrowserTab.Public && !_joinBestWhenReady)
            ShowStatus(string.Empty);
    }

    private bool LocationChangesOrder() => SortBox.SelectedIndex == 2 || _blocked.Count > 0 || RegionBox.SelectedIndex > 0;

    private (bool Added, bool Located) DrainIncoming()
    {
        bool added = false;
        bool located = false;
        while (_incoming.TryDequeue(out var result))
        {
            if (result.Generation != _scanGeneration)
                continue;
            if (AddOrLocate(result.Candidate))
                added = true;
            else
                located = true;
        }
        return (added, located);
    }

    private bool AddOrLocate(MatchmakerCandidate server)
    {
        _listed.Add(server.JobId);
        if (!_byId.TryGetValue(server.JobId, out ServerCard? card))
        {
            Add(server);
            return true;
        }
        if (server.Datacenter != null)
        {
            if (!card.IsLocated || card.Ping != server.EstimatedPingMs)
                card.Locate(server, IsBlocked(server));
            return false;
        }
        if (card.Shows(server))
            return false;
        ServerCard updated = CreateCard(server);
        if (card is { IsLocated: true, Server: { } located })
            updated.Locate(located, card.IsBlocked);
        _byId[server.JobId] = updated;
        _all[_all.IndexOf(card)] = updated;
        return true;
    }

    private void Add(MatchmakerCandidate server)
    {
        ServerCard card = CreateCard(server);
        _byId[server.JobId] = card;
        _all.Add(card);
    }

    private ServerCard CreateCard(MatchmakerCandidate server)
    {
        bool current = _placeId == _gameData.PlaceId && string.Equals(server.JobId, _gameData.JobId, StringComparison.OrdinalIgnoreCase);
        return ServerCard.ForPublic(server, current, IsBlocked(server), locating: true);
    }

    private bool IsBlocked(MatchmakerCandidate server) =>
        server.Datacenter != null && _blocked.Contains(VoidstrapMatchmaker.BlockKey(server.Datacenter));

    private void StopLocating()
    {
        foreach (ServerCard card in _all)
            card.StopLocating();
    }

    private void UpdateRegions()
    {
        string selected = RegionBox.SelectedItem as string ?? AllRegions;
        List<string> regions = _all.Select(card => card.Region)
            .Where(region => region.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(region => region, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (
            RegionBox.Items.Count == regions.Count + 1
            && regions
                .Select((region, index) => string.Equals(RegionBox.Items[index + 1] as string, region, StringComparison.Ordinal))
                .All(same => same)
        )
            return;
        RegionBox.SelectionChanged -= Filter_Changed;
        RegionBox.Items.Clear();
        RegionBox.Items.Add(AllRegions);
        foreach (string region in regions)
            RegionBox.Items.Add(region);
        RegionBox.SelectedItem = RegionBox.Items.Contains(selected) ? selected : AllRegions;
        RegionBox.SelectionChanged += Filter_Changed;
    }

    // ---- Showing cards ----

    private void Render()
    {
        if (_closed)
            return;
        List<ServerCard> cards;
        if (_tab == BrowserTab.Private)
            cards = _private;
        else if (_tab == BrowserTab.Recent)
            cards = _recent;
        else
        {
            IEnumerable<ServerCard> query = _all;
            if (RegionBox.SelectedItem is string region && region != AllRegions)
                query = query.Where(card => string.Equals(card.Region, region, StringComparison.OrdinalIgnoreCase));
            if (HideFullToggle.IsChecked == true)
                query = query.Where(card => !card.IsFull);
            query = SortBox.SelectedIndex switch
            {
                1 => query.OrderBy(card => card.IsBlocked).ThenBy(card => card.Playing),
                2 => query.OrderBy(card => card.IsBlocked).ThenBy(card => card.Ping),
                _ => query.OrderBy(card => card.IsBlocked).ThenByDescending(card => card.Playing),
            };
            cards = query.ToList();
            CountText.Text = cards.Count == 1 ? "1 server" : cards.Count.ToString(CultureInfo.CurrentCulture) + " servers";
        }
        int count = (cards.Count + _columns - 1) / _columns;
        while (_rows.Count > count)
            _rows.RemoveAt(_rows.Count - 1);
        for (int index = 0; index < count; index++)
        {
            int start = index * _columns;
            List<ServerCard> row = cards.GetRange(start, Math.Min(_columns, cards.Count - start));
            if (index == _rows.Count)
                _rows.Add(new ServerRow(row, _columns));
            else if (_rows[index].Columns != _columns || !_rows[index].Cards.SequenceEqual(row))
                _rows[index] = new ServerRow(row, _columns);
        }
    }

    private void ServerList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Cards are at least about 260 wide, more columns as the panel gets wider
        int columns = Math.Clamp((int)((e.NewSize.Width - 8) / CardMinWidth), 1, 5);
        if (columns == _columns)
            return;
        _columns = columns;
        Render();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_closed || !_started)
            return;
        Render();
        ScrollToTop();
    }

    // Player pictures are only fetched for cards that are actually on screen, a few at a time.
    // The list reuses card views while scrolling, so a reused view asks for its new card's pictures too.
    private void Card_Loaded(object sender, RoutedEventArgs e) => RequestAvatars((sender as FrameworkElement)?.DataContext as ServerCard);

    private void Card_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsLoaded: true })
            RequestAvatars(e.NewValue as ServerCard);
    }

    private void RequestAvatars(ServerCard? card)
    {
        if (_closed || card == null || card.AvatarsRequested || card.Tokens.Length == 0)
            return;
        card.AvatarsRequested = true;
        if (ShowAvatars(card))
            return;
        _avatarQueue.Add(card);
        if (!_avatarTimer.IsEnabled && !_avatarsLoading)
            _avatarTimer.Start();
    }

    private static bool ShowAvatars(ServerCard card)
    {
        bool complete = true;
        for (int i = 0; i < card.Tokens.Length && i < card.Avatars.Count; i++)
        {
            if (card.Avatars[i].IsMore)
                continue;
            card.Avatars[i].Url ??= RobloxServers.KnownHeadshot(card.Tokens[i]);
            complete &= card.Avatars[i].Url != null;
        }
        return complete;
    }

    private async Task LoadQueuedAvatarsAsync()
    {
        if (_closed || _avatarQueue.Count == 0)
            return;
        _avatarsLoading = true;
        List<ServerCard> cards = _avatarQueue.ToList();
        _avatarQueue.Clear();
        try
        {
            await RobloxServers.GetHeadshotsAsync(cards.SelectMany(card => card.Tokens), _lifetimeToken);
            if (_closed)
                return;
            List<ServerCard> retry = cards.FindAll(card => !ShowAvatars(card) && ++card.AvatarAttempts < 4);
            if (retry.Count > 0)
                _ = RetryAvatarsAsync(retry);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionServerBrowser", "Player pictures could not be loaded: " + ex.Message);
        }
        finally
        {
            _avatarsLoading = false;
            if (!_closed && _avatarQueue.Count > 0)
                _avatarTimer.Start();
        }
    }

    private async Task RetryAvatarsAsync(List<ServerCard> cards)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2.5), _lifetimeToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_closed)
            return;
        foreach (ServerCard card in cards)
            _avatarQueue.Add(card);
        if (!_avatarTimer.IsEnabled && !_avatarsLoading)
            _avatarTimer.Start();
    }

    // ---- Joining ----

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = PortableOverlay.RunAsync(this, ScanServersAsync);

    private void JoinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_joining || sender is not FrameworkElement { DataContext: ServerCard card } || !card.CanJoin)
            return;
        _ = PortableOverlay.RunAsync(this, () => JoinAsync(card));
    }

    private async Task JoinAsync(ServerCard card)
    {
        if (_joining)
            return;
        long placeId = card.PlaceId > 0 ? card.PlaceId : _placeId;
        _joinBestWhenReady = false;
        _joining = true;
        ServerList.IsEnabled = false;
        UpdateLoadingBar();
        ShowStatus("Joining " + (card.Region.Length > 0 ? card.Region : "the server"));
        _scanCts?.Cancel();
        try
        {
            if (card.AccessCode.Length > 0)
            {
                if (Voidstrap.Utility.Platform.IsMacOS && _matchmaker != null)
                {
                    if (await Task.Run(() => _matchmaker.LaunchPlaceAsync(placeId, null, CancellationToken.None, card.AccessCode)))
                        return;
                    if (!_closed)
                        ShowStatus(Strings.ContextMenu_ServerBrowser_JoinFailed);
                    return;
                }
                LaunchUri(LaunchInterceptor.BuildExperienceUri(placeId, accessCode: card.AccessCode));
                return;
            }
            MatchmakerCandidate server = card.Server ?? new MatchmakerCandidate { JobId = card.JobId };
            if (_matchmaker != null)
            {
                // The handoff closes the current Roblox and this window with it, so it must not be tied to the window lifetime
                if (await Task.Run(() => _matchmaker.JoinServerAsync(placeId, server, CancellationToken.None)))
                    return;
            }
            else
            {
                LaunchUri(LaunchInterceptor.BuildExperienceUri(placeId, server.JobId));
                return;
            }
            if (!_closed)
                ShowStatus(Strings.ContextMenu_ServerBrowser_JoinFailed);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionServerBrowser", "The selected server could not be opened: " + ex.Message);
            if (!_closed)
                ShowStatus(Strings.ContextMenu_ServerBrowser_JoinFailed);
        }
        finally
        {
            _joining = false;
            if (!_closed)
            {
                ServerList.IsEnabled = true;
                UpdateLoadingBar();
            }
        }
    }

    private static void LaunchUri(string uri)
    {
        string processPath = Paths.LaunchExecutable;
        ProcessStartInfo startInfo = new()
        {
            FileName = processPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(processPath) ?? string.Empty,
        };
        startInfo.ArgumentList.Add("-player");
        startInfo.ArgumentList.Add(uri);
        startInfo.ArgumentList.Add("-overlayserverjoin");
        Process.Start(startInfo)?.Dispose();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_closed)
            return;
        _closed = true;
        Loaded -= OnLoaded;
        Closed -= OnClosed;
        _avatarTimer.Stop();
        _avatarTimer.Tick -= OnAvatarTimerTick;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _scanCts?.Cancel();
        _scanCts = null;
        _all.Clear();
        _byId.Clear();
        _incoming.Clear();
        _avatarQueue.Clear();
        ServerList.ItemsSource = null;
    }
}

public sealed class PlaceOption
{
    public long Id { get; }
    public string Name { get; }

    public PlaceOption(long id, string name)
    {
        Id = id;
        Name = name;
    }
}
