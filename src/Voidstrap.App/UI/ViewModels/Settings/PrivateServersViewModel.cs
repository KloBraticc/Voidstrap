using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Dialogs;
using ControlAppearance = Wpf.Ui.Common.ControlAppearance;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class PrivateServersViewModel : NotifyPropertyChangedViewModel
{
    private const int PrefetchedIcons = 24;

    private const int SettingsPerGame = 10;

    private static readonly TimeSpan LiveDelay = TimeSpan.FromMilliseconds(180);

    private static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan ShutDownDelay = TimeSpan.FromSeconds(3);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private readonly Dictionary<long, PrivateServerRow> _rows = [];

    private readonly Dictionary<(bool Mine, long UniverseId), PrivateServerGame> _gamesByKey = [];

    private readonly Dictionary<bool, PrivateServerGame?> _lastSelected = [];

    private PrivateServersSnapshot? _shown;

    private List<PrivateServerGame> _mineGames = [];

    private List<PrivateServerGame> _friendGames = [];

    private CancellationTokenSource? _liveCts;

    private PrivateServerGame? _selectedGame;

    private PrivateServersStatus? _result;

    private string _searchText = string.Empty;

    private string _status = string.Empty;

    private bool _showFriends;

    private bool _isLoading;

    private bool _applying;

    private bool _active;

    private bool _creating;

    public PrivateServersViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        JoinCommand = new AsyncRelayCommand<PrivateServerRow>(JoinAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ToggleCommand = new AsyncRelayCommand<PrivateServerRow>(ToggleAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        CopyLinkCommand = new AsyncRelayCommand<PrivateServerRow>(CopyLinkAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ShutDownCommand = new AsyncRelayCommand<PrivateServerRow>(ShutDownAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        CreateCommand = new AsyncRelayCommand(CreateAsync);
        ManageCommand = new RelayCommand<PrivateServerRow>(Manage);
        PinCommand = new RelayCommand(TogglePin);
        ViewGameCommand = new RelayCommand(ViewGame);
        ShowMineCommand = new RelayCommand(() => SetShowFriends(false));
        ShowFriendsCommand = new RelayCommand(() => SetShowFriends(true));
        Apply();
    }

    public IReadOnlyList<PrivateServerGame> Games { get; private set; } = [];

    public ICommand RefreshCommand { get; }

    public ICommand JoinCommand { get; }

    public ICommand ToggleCommand { get; }

    public ICommand CopyLinkCommand { get; }

    public ICommand ShutDownCommand { get; }

    public ICommand CreateCommand { get; }

    public ICommand ManageCommand { get; }

    public ICommand PinCommand { get; }

    public ICommand ViewGameCommand { get; }

    public ICommand ShowMineCommand { get; }

    public ICommand ShowFriendsCommand { get; }

    public ControlAppearance MineAppearance => _showFriends ? ControlAppearance.Secondary : ControlAppearance.Primary;

    public ControlAppearance FriendsAppearance => _showFriends ? ControlAppearance.Primary : ControlAppearance.Secondary;

    public PrivateServerGame? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (_applying || value == null || ReferenceEquals(_selectedGame, value))
                return;
            Select(value);
        }
    }

    public Visibility DetailVisibility => _selectedGame == null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility EmptyVisibility => _selectedGame == null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RetryVisibility =>
        !_isLoading && _result is PrivateServersStatus.Unavailable or PrivateServersStatus.NotSignedIn ? Visibility.Visible : Visibility.Collapsed;

    public string EmptyText
    {
        get
        {
            if (_searchText.Trim().Length > 0 && (_showFriends ? _friendGames : _mineGames).Count > 0)
                return Strings.Ui_Main_NoResults;
            if (_result == null)
                return Strings.PrivateServers_Loading;
            return DescribeResult() is { Length: > 0 } problem ? problem
                : _showFriends ? Strings.PrivateServers_EmptyShared
                : Strings.PrivateServers_Empty;
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
                ApplyFilter();
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(RetryVisibility));
        }
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
                OnPropertyChanged(nameof(StatusVisibility));
        }
    }

    public Visibility StatusVisibility => _status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public void Prefetch(double dpi)
    {
        foreach (PrivateServerGame game in Games.Take(PrefetchedIcons))
            DynamicRenderSystem.PrefetchFor(game.IconUrl, 18, 18, dpi);
        DynamicRenderSystem.PrefetchFor(_selectedGame?.IconUrl, 72, 72, dpi);
        DynamicRenderSystem.PrefetchFor(_selectedGame?.BannerUrl, 760, 156, dpi);
    }

    public void Activate()
    {
        if (_active)
            return;
        _active = true;
        PrivateServerStore.Changed += OnStoreChanged;
        SavedAccounts.Changed += OnAccountsChanged;
        LocalizedStrings.Instance.PropertyChanged += OnLanguageChanged;
        Apply();
        RestartLive();
        _ = SyncAsync();
    }

    public void Deactivate()
    {
        if (!_active)
            return;
        _active = false;
        PrivateServerStore.Changed -= OnStoreChanged;
        SavedAccounts.Changed -= OnAccountsChanged;
        LocalizedStrings.Instance.PropertyChanged -= OnLanguageChanged;
        StopLive();
        Status = string.Empty;
    }

    private void OnStoreChanged() => _dispatcher.BeginInvoke(Apply);

    private void OnAccountsChanged() => _dispatcher.BeginInvoke(() => _ = SyncAsync());

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => _dispatcher.BeginInvoke(RefreshTexts);

    private void RefreshTexts()
    {
        foreach (PrivateServerGame game in _mineGames.Concat(_friendGames))
            game.Refresh();
        Status = _result is PrivateServersStatus.Ready or null || _selectedGame == null ? string.Empty : DescribeResult();
        OnPropertyChanged(nameof(EmptyText));
    }

    private async Task SyncAsync()
    {
        const string LOG_IDENT = "PrivateServersViewModel::SyncAsync";
        try
        {
            await PrivateServerStore.LoadSavedAsync();
            if (PrivateServerStore.IsStale)
                await RefreshAsync();
            else
                ShowResult(PrivateServersStatus.Ready);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private async Task RefreshAsync()
    {
        const string LOG_IDENT = "PrivateServersViewModel::RefreshAsync";
        IsLoading = true;
        PrivateServersStatus result = PrivateServersStatus.Unavailable;
        try
        {
            result = await Task.Run(() => PrivateServerStore.RefreshAsync(CancellationToken.None));
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        IsLoading = false;
        Apply();
        ShowResult(result);
    }

    private void ShowResult(PrivateServersStatus result)
    {
        _result = result;
        Status = _selectedGame == null ? string.Empty : DescribeResult();
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(RetryVisibility));
    }

    private string DescribeResult() =>
        _result switch
        {
            PrivateServersStatus.NotSignedIn => Strings.PrivateServers_SignIn,
            PrivateServersStatus.Unavailable => Strings.PrivateServers_Failed,
            _ => string.Empty,
        };

    private void Apply()
    {
        PrivateServersSnapshot? snapshot = PrivateServerStore.Current;
        if (ReferenceEquals(snapshot, _shown))
            return;
        if (snapshot?.UserId != _shown?.UserId)
        {
            _rows.Clear();
            _gamesByKey.Clear();
            _lastSelected.Clear();
        }
        _shown = snapshot;
        _mineGames = BuildGames(snapshot, true);
        _friendGames = BuildGames(snapshot, false);
        ApplyFilter();
    }

    private List<PrivateServerGame> BuildGames(PrivateServersSnapshot? snapshot, bool mine)
    {
        List<PrivateServerGame> games = [];
        if (snapshot == null)
            return games;
        HashSet<long> pinned = App.Settings.Prop.PinnedPrivateServerGames.ToHashSet();
        foreach (IGrouping<long, AccountPrivateServer> group in snapshot.Servers.Where(server => server.IsMine == mine).GroupBy(server => server.UniverseId))
        {
            if (group.Any(server => IsDeleted(server.GameName)))
                continue;
            if (!_gamesByKey.TryGetValue((mine, group.Key), out PrivateServerGame? game))
                _gamesByKey[(mine, group.Key)] = game = new PrivateServerGame(group.Key);
            game.Name = group.Select(server => server.GameName).FirstOrDefault(name => name.Length > 0) ?? string.Empty;
            game.IconUrl = snapshot.Icons.GetValueOrDefault(group.Key);
            game.BannerUrl = snapshot.Banners.GetValueOrDefault(group.Key);
            game.IsPinned = pinned.Contains(group.Key);
            game.Servers = group
                .OrderByDescending(server => mine || server.Active)
                .ThenBy(server => server.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(server => server.Id)
                .Select(FindRow)
                .ToList();
            games.Add(game);
        }
        return SortGames(games);
    }

    private static List<PrivateServerGame> SortGames(List<PrivateServerGame> games) =>
        games
            .OrderByDescending(game => game.IsPinned)
            .ThenByDescending(game => game.Servers.Exists(row => row.Server.IsMine || row.Server.Active))
            .ThenBy(game => game.Name.TrimStart('[', ' ', '(', '{'), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private PrivateServerRow FindRow(AccountPrivateServer server)
    {
        if (_rows.TryGetValue(server.Id, out PrivateServerRow? row))
            row.Server = server;
        else
            _rows[server.Id] = row = new PrivateServerRow(server);
        return row;
    }

    private static bool IsDeleted(string name) => name.Contains("Content Deleted", StringComparison.OrdinalIgnoreCase);

    private void ApplyFilter()
    {
        List<PrivateServerGame> games = SearchFilter.Apply(_showFriends ? _friendGames : _mineGames, _searchText, static game => game.SearchTexts).ToList();
        PrivateServerGame? selected = _selectedGame ?? _lastSelected.GetValueOrDefault(_showFriends);
        if (selected == null || !games.Contains(selected))
            selected = games.FirstOrDefault();
        if (!games.SequenceEqual(Games))
        {
            Games = games;
            _applying = true;
            try
            {
                OnPropertyChanged(nameof(Games));
            }
            finally
            {
                _applying = false;
            }
        }
        Select(selected);
        OnPropertyChanged(nameof(EmptyText));
    }

    private void Select(PrivateServerGame? game)
    {
        bool changed = !ReferenceEquals(_selectedGame, game);
        _selectedGame = game;
        OnPropertyChanged(nameof(SelectedGame));
        if (!changed)
            return;
        if (game != null)
            _lastSelected[_showFriends] = game;
        OnPropertyChanged(nameof(DetailVisibility));
        OnPropertyChanged(nameof(EmptyVisibility));
        Status = game == null ? string.Empty : DescribeResult();
        RestartLive();
    }

    private void SetShowFriends(bool friends)
    {
        if (_showFriends == friends)
            return;
        _showFriends = friends;
        OnPropertyChanged(nameof(MineAppearance));
        OnPropertyChanged(nameof(FriendsAppearance));
        _selectedGame = null;
        ApplyFilter();
    }

    private void TogglePin()
    {
        if (_selectedGame is not PrivateServerGame game)
            return;
        List<long> pinned = App.Settings.Prop.PinnedPrivateServerGames;
        if (!pinned.Remove(game.UniverseId))
            pinned.Add(game.UniverseId);
        App.Settings.SaveDeferred();
        foreach (PrivateServerGame other in _mineGames.Concat(_friendGames).Where(other => other.UniverseId == game.UniverseId))
            other.IsPinned = pinned.Contains(game.UniverseId);
        _mineGames = SortGames(_mineGames);
        _friendGames = SortGames(_friendGames);
        ApplyFilter();
    }

    private void ViewGame()
    {
        if (_selectedGame is { PlaceId: > 0 } game)
            Utilities.OpenWebLink("https://www.roblox.com/games/" + game.PlaceId.ToString(CultureInfo.InvariantCulture));
    }

    private void StopLive()
    {
        _liveCts?.Cancel();
        _liveCts?.Dispose();
        _liveCts = null;
    }

    private void RestartLive()
    {
        StopLive();
        if (!_active || _selectedGame is not PrivateServerGame game)
            return;
        _liveCts = new CancellationTokenSource();
        _ = WatchLiveAsync(game, _liveCts.Token);
    }

    private static async Task WatchLiveAsync(PrivateServerGame game, CancellationToken token)
    {
        const string LOG_IDENT = "PrivateServersViewModel::WatchLiveAsync";
        try
        {
            await Task.Delay(LiveDelay, token);
            _ = LoadSettingsAsync(game, token);
            while (!token.IsCancellationRequested)
            {
                if (Application.Current?.MainWindow is not { WindowState: System.Windows.WindowState.Minimized })
                    await LoadLiveAsync(game, token);
                await Task.Delay(LiveInterval, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The players in your private servers could not be loaded: " + ex.Message);
        }
    }

    private static async Task LoadLiveAsync(PrivateServerGame game, CancellationToken token)
    {
        if (game.PlaceId <= 0)
            return;
        (PrivateServersStatus status, List<RobloxPrivateServer> servers) = await Task.Run(
            () => RobloxServers.GetPrivateServersAsync(game.PlaceId, token),
            token
        );
        token.ThrowIfCancellationRequested();
        if (status != PrivateServersStatus.Ready)
            return;
        Dictionary<long, RobloxPrivateServer> live = [];
        foreach (RobloxPrivateServer server in servers)
            live[server.VipServerId] = server;
        List<PrivateServerRow> rows = game.Servers;
        foreach (PrivateServerRow row in rows)
            row.ShowLive(row.Server.Active ? live.GetValueOrDefault(row.Server.Id) : null);
        List<string> tokens = rows.SelectMany(row => row.PlayerTokens.Take(row.Avatars.Count)).ToList();
        if (tokens.Count == 0)
            return;
        Dictionary<string, string> heads = await Task.Run(() => RobloxServers.GetHeadshotsAsync(tokens, token), token);
        foreach (PrivateServerRow row in rows)
        {
            for (int i = 0; i < row.Avatars.Count && i < row.PlayerTokens.Length; i++)
            {
                if (!row.Avatars[i].IsMore && heads.TryGetValue(row.PlayerTokens[i], out string? url))
                    row.Avatars[i].Url = url;
            }
        }
    }

    private static async Task LoadSettingsAsync(PrivateServerGame game, CancellationToken token)
    {
        const string LOG_IDENT = "PrivateServersViewModel::LoadSettingsAsync";
        try
        {
            await Task.WhenAll(
                game.Servers.Where(row => row.Server.IsMine).Take(SettingsPerGame).Select(row => RefreshSettingsAsync(row, token))
            );
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The settings of your private servers could not be loaded: " + ex.Message);
        }
    }

    private static async Task RefreshSettingsAsync(PrivateServerRow row, CancellationToken token)
    {
        PrivateServerSettings? settings = await Task.Run(() => RobloxServers.GetPrivateServerSettingsAsync(row.Server.Id, token), token);
        token.ThrowIfCancellationRequested();
        if (settings != null && !row.Busy)
            row.Settings = settings;
    }

    private async Task ShowNoticeAsync(string text)
    {
        Status = text;
        await Task.Delay(NoticeTime);
        if (Status == text)
            Status = string.Empty;
    }

    private async Task RunAsync(PrivateServerRow row, string failure, Func<Task> action)
    {
        const string LOG_IDENT = "PrivateServersViewModel::RunAsync";
        if (row.Busy)
            return;
        row.Busy = true;
        Status = string.Empty;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Status = failure;
        }
        finally
        {
            row.Busy = false;
        }
    }

    private async Task JoinAsync(PrivateServerRow? row)
    {
        if (row is not { CanJoin: true })
            return;
        await RunAsync(row, Strings.ContextMenu_ServerBrowser_JoinFailed, async () =>
        {
            Status = string.Format(Strings.ContextMenu_ServerBrowser_Joining, row.Title);
            string? accessCode = row.AccessCode
                ?? await Task.Run(() => RobloxServers.GetAccessCodeAsync(row.Server.PlaceId, row.Server.Id, CancellationToken.None));
            if (string.IsNullOrEmpty(accessCode))
            {
                Status = Strings.PrivateServers_CannotJoin;
                return;
            }
            if (!LibraryViewModel.TryLaunchPlayer(LaunchInterceptor.BuildExperienceUri(row.Server.PlaceId, null, accessCode)))
            {
                Status = Strings.ContextMenu_ServerBrowser_JoinFailed;
                return;
            }
            Status = string.Empty;
            if (!LaunchHandler.ShouldKeepCurrentSettingsWindow())
                Application.Current.Shutdown();
        });
    }

    private async Task ToggleAsync(PrivateServerRow? row)
    {
        if (row is not { Server.IsMine: true })
            return;
        await RunAsync(row, Strings.PrivateServers_ChangeFailed, async () =>
        {
            bool active = !row.Server.Active;
            string error = await Task.Run(() => RobloxServers.SetPrivateServerActiveAsync(row.Server.Id, active, CancellationToken.None));
            if (error.Length > 0)
            {
                Status = error;
                return;
            }
            if (row.Settings != null)
                row.Settings = row.Settings with { Active = active };
            row.ShowLive(null);
            PrivateServerStore.Update(row.Server with { Active = active });
            RestartLive();
        });
    }

    private async Task CopyLinkAsync(PrivateServerRow? row)
    {
        if (row is not { Server.IsMine: true })
            return;
        bool copied = false;
        await RunAsync(row, Strings.Library_PrivateServers_Settings_LoadFailed, async () =>
        {
            PrivateServerSettings? settings = row.Settings ??= await Task.Run(() =>
                RobloxServers.GetPrivateServerSettingsAsync(row.Server.Id, CancellationToken.None)
            );
            copied = settings is { Link.Length: > 0 } && await ClipboardService.SetTextAsync(settings.Link);
            if (!copied)
                Status = Strings.Library_PrivateServers_Settings_LoadFailed;
        });
        if (copied)
            await ShowNoticeAsync(Strings.Menu_FastFlagEditor_JsonCopiedToClipboard);
    }

    private async Task ShutDownAsync(PrivateServerRow? row)
    {
        if (row is not { Server.IsMine: true, JobId.Length: > 0, Busy: false })
            return;
        string jobId = row.JobId;
        if (
            Frontend.ShowMessageBox(
                string.Format(Strings.PrivateServers_ShutDown_Confirm, row.Title),
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo,
                MessageBoxResult.No
            ) != MessageBoxResult.Yes
        )
            return;
        await RunAsync(row, Strings.PrivateServers_ChangeFailed, async () =>
        {
            string error = await Task.Run(() =>
                RobloxServers.ShutDownPrivateServerAsync(row.Server.PlaceId, jobId, row.Server.Id, CancellationToken.None)
            );
            if (error.Length > 0)
            {
                Status = error;
                return;
            }
            await Task.Delay(ShutDownDelay);
            row.ShowLive(null);
            RestartLive();
        });
    }

    private async Task CreateAsync()
    {
        if (_creating || _selectedGame is not PrivateServerGame game)
            return;
        _creating = true;
        try
        {
            if (!await PrivateServerCreator.RunAsync(game.PlaceId, game.UniverseId, () => _active && ReferenceEquals(_selectedGame, game)))
                return;
            SetShowFriends(false);
            await RefreshAsync();
            if (_mineGames.Find(mine => mine.UniverseId == game.UniverseId) is PrivateServerGame created && Games.Contains(created))
                Select(created);
        }
        finally
        {
            _creating = false;
        }
    }

    private void Manage(PrivateServerRow? row)
    {
        if (row is not { Server.IsMine: true, Busy: false })
            return;
        PrivateServerSettingsDialog dialog = new(row.Server.Id, row.Title, row.Settings);
        dialog.ShowOwnedDialog();
        if (dialog.Settings is not PrivateServerSettings settings)
            return;
        row.Settings = settings;
        if (!dialog.Changed)
            return;
        row.ShowLive(null);
        PrivateServerStore.Update(
            row.Server with { Name = settings.Name, Active = settings.Active, WillRenew = settings.Price > 0 ? settings.RenewActive : row.Server.WillRenew }
        );
        RestartLive();
        _ = RefreshAsync();
    }
}
