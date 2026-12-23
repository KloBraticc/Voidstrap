using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Models.Entities;
using Voidstrap.Resources;
using Voidstrap.Utility;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionGameBrowser : Window, System.ComponentModel.INotifyPropertyChanged
{
    private const double TileMinWidth = 150;
    private int _columns = 4;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    // How many tiles fit side by side, they share the width evenly so nothing is left over on the right
    public int Columns
    {
        get => _columns;
        private set
        {
            if (_columns == value)
                return;
            _columns = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Columns)));
        }
    }

    private void TileScroller_SizeChanged(object sender, SizeChangedEventArgs e)
        => Columns = Math.Clamp((int)((e.NewSize.Width - 4) / TileMinWidth), 2, 8);

    private const int MaxRecentGames = 24;
    private const int MaxFavorites = 48;
    private const int MaxSearchResults = 20;
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const long MaxHistoryBytes = 8 * 1024 * 1024;
    private static readonly string SearchSessionId = Guid.NewGuid().ToString();
    private readonly ActivityWatcher _activity;
    private readonly ServerMatchmaker? _matchmaker;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private CancellationTokenSource? _searchCts;
    private bool _continueLoaded;
    private bool _favoritesLoaded;
    private List<GameBrowserTile> _continue = new();
    private List<GameBrowserTile> _favorites = new();
    private bool _closed;
    // The search tab is checked in the XAML, which raises Checked before the rest of the window exists
    private bool _ready;
    private bool _launching;
    private int _searchGeneration;
    private string _mode = "search";

    public ObservableCollection<GameBrowserTile> Games { get; } = new();

    public SessionGameBrowser(ActivityWatcher activity, ServerMatchmaker? matchmaker = null)
    {
        _lifetimeToken = _lifetime.Token;
        _activity = activity;
        _matchmaker = matchmaker;
        DataContext = this;
        InitializeComponent();
        _ready = true;
        Loaded += OnLoaded;
        Closed += OnClosed;
        _searchTimer.Tick += OnSearchTick;
        Integrations.FavoriteGames.Changed += OnFavoriteGameChanged;
    }

    private void OnFavoriteGameChanged(object? sender, long placeId)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnFavoriteGameChanged(sender, placeId)));
            return;
        }
        if (_closed)
            return;
        bool favorite = Integrations.FavoriteGames.Contains(placeId);
        foreach (GameBrowserTile tile in Games.Concat(_continue).Concat(_favorites))
        {
            if (tile.PlaceId == placeId)
                tile.IsFavorite = favorite;
        }
        _favoritesLoaded = false;
        if (_mode != "favorites")
            return;
        if (favorite)
        {
            _ = LoadFavoritesAsync();
            return;
        }
        foreach (GameBrowserTile tile in Games.Where(tile => tile.PlaceId == placeId).ToList())
            Games.Remove(tile);
        _favorites.RemoveAll(tile => tile.PlaceId == placeId);
        if (Games.Count == 0)
            SetBusy(false, Strings.ContextMenu_GameBrowser_NoFavorites);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
        => _ = PortableOverlay.RunAsync(this, () => OnLoadedAsync(sender, e));

    private async Task OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            await LoadContinueAsync();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Recent games could not be shown: " + ex.Message);
        }
    }

    // The search tab shows the games you played last until something is typed
    private async Task LoadContinueAsync()
    {
        if (_closed)
            return;
        SectionText.Text = "Continue";
        if (_continueLoaded)
        {
            ReplaceGames(_continue);
            SetBusy(false, Games.Count == 0 ? Strings.ContextMenu_GameBrowser_NoContinue : string.Empty);
            return;
        }
        string mode = _mode;
        SetBusy(true, Strings.ContextMenu_GameBrowser_Loading);
        try
        {
            List<ActivityData> games = await LoadRecentEntriesAsync(_activity, MaxRecentGames, _lifetimeToken);
            await UniverseDetails.FetchForEntriesAsync(games, _lifetimeToken);
            _continue = games.Select(game => new GameBrowserTile(game)).ToList();
            _continueLoaded = true;
            if (_closed || _mode != mode || SearchBox.Text.Trim().Length >= 2)
                return;
            ReplaceGames(_continue);
            StatusText.Text = Games.Count == 0 ? Strings.ContextMenu_GameBrowser_NoContinue : string.Empty;
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Recent games could not be loaded: " + ex.Message);
            if (!_closed)
                StatusText.Text = Strings.ContextMenu_GameBrowser_Failed;
        }
        finally
        {
            if (!_closed && _mode == mode)
            {
                SetBusy(false, StatusText.Text);
                UpdateCount();
            }
        }
    }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;

    internal static async Task<List<ActivityData>> LoadRecentEntriesAsync(ActivityWatcher activity, int limit, CancellationToken token)
    {
        List<ActivityData> recent = new();
        if (activity.InGame)
            recent.Add(activity.Data);
        lock (activity.History)
            recent.AddRange(activity.History);
        recent.AddRange(await Task.Run(LoadStoredHistory, token).ConfigureAwait(false));
        return recent.Where(game => game.PlaceId > 0)
            .OrderByDescending(game => game.TimeJoined)
            .DistinctBy(game => game.PlaceId)
            .Take(limit)
            .ToList();
    }

    private static List<ActivityData> LoadStoredHistory()
    {
        try
        {
            if (!File.Exists(Paths.ServerHistory))
                return new List<ActivityData>();
            FileInfo file = new(Paths.ServerHistory);
            if (file.Length <= 0 || file.Length > MaxHistoryBytes)
                return new List<ActivityData>();
            return JsonFile.Deserialize<List<ActivityData>>(Paths.ServerHistory, JsonOptions.Tolerant, MaxHistoryBytes)
                .Where(HistoryPersister.IsWithinDesktopRetention)
                .OrderByDescending(game => game.TimeJoined)
                .Take(100)
                .ToList();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Saved game history could not be loaded: " + ex.Message);
            return new List<ActivityData>();
        }
    }

    private async Task LoadFavoritesAsync()
    {
        if (_closed)
            return;
        SectionText.Text = "Favorites";
        if (_favoritesLoaded)
        {
            ReplaceGames(_favorites);
            SetBusy(false, Games.Count == 0 ? Strings.ContextMenu_GameBrowser_NoFavorites : string.Empty);
            return;
        }
        string mode = _mode;
        SetBusy(true, Strings.ContextMenu_GameBrowser_Loading);
        try
        {
            List<ActivityData> favorites = (App.Settings.Prop.FavoriteGamePlaceIds ?? new List<long>())
                .Where(placeId => placeId > 0)
                .Distinct()
                .Take(MaxFavorites)
                .Select(placeId => new ActivityData { PlaceId = placeId })
                .ToList();
            await UniverseDetails.FetchForEntriesAsync(favorites, _lifetimeToken);
            _favorites = favorites.Select(game => new GameBrowserTile(game)).ToList();
            _favoritesLoaded = true;
            if (_closed || _mode != mode)
                return;
            ReplaceGames(_favorites);
            StatusText.Text = Games.Count == 0 ? Strings.ContextMenu_GameBrowser_NoFavorites : string.Empty;
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Favorite games could not be loaded: " + ex.Message);
            if (!_closed)
                StatusText.Text = Strings.ContextMenu_GameBrowser_Failed;
        }
        finally
        {
            if (!_closed && _mode == mode)
            {
                SetBusy(false, StatusText.Text);
                UpdateCount();
            }
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_closed || !_ready)
            return;
        _mode = ReferenceEquals(sender, FavoritesTab) ? "favorites" : "search";
        _searchTimer.Stop();
        CancelSearch();
        if (_mode == "favorites")
            _ = LoadFavoritesAsync();
        else if (SearchBox.Text.Trim().Length >= 2)
            StartSearch();
        else
            _ = PortableOverlay.RunAsync(this, LoadContinueAsync);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_closed || !_ready)
            return;
        _searchTimer.Stop();
        CancelSearch();
        // Typing always searches, even from the favorites tab
        if (_mode != "search")
        {
            _mode = "search";
            FavoritesTab.Checked -= Tab_Checked;
            SearchTab.Checked -= Tab_Checked;
            SearchTab.IsChecked = true;
            FavoritesTab.Checked += Tab_Checked;
            SearchTab.Checked += Tab_Checked;
        }
        if (SearchBox.Text.Trim().Length < 2)
        {
            _ = PortableOverlay.RunAsync(this, LoadContinueAsync);
            return;
        }
        SectionText.Text = "Results";
        _searchTimer.Start();
    }

    private void StartSearch() => _searchTimer.Start();

    private void OnSearchTick(object? sender, EventArgs e)
        => _ = PortableOverlay.RunAsync(this, () => OnSearchTickAsync(sender, e));

    private async Task OnSearchTickAsync(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        if (_closed)
            return;
        try
        {
            await SearchAsync(SearchBox.Text.Trim());
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Game search could not be shown: " + ex.Message);
        }
    }

    private async Task SearchAsync(string query)
    {
        int generation = ++_searchGeneration;
        using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        request.CancelAfter(TimeSpan.FromSeconds(12));
        _searchCts = request;
        SetBusy(true, Strings.ContextMenu_GameBrowser_Loading);
        try
        {
            List<ActivityData> results = long.TryParse(query, out long placeId) && placeId > 0
                ? [new ActivityData { PlaceId = placeId }]
                : await SearchGamesAsync(query, request.Token);
            if (_closed || generation != _searchGeneration)
                return;
            await UniverseDetails.FetchForEntriesAsync(results, request.Token);
            if (_closed || generation != _searchGeneration)
                return;
            ReplaceGames(results.Select(game => new GameBrowserTile(game)));
            StatusText.Text = Games.Count == 0
                ? string.Format(Locale.CurrentCulture, Strings.ContextMenu_GameBrowser_NoResults, query)
                : string.Empty;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!_closed && generation == _searchGeneration)
                StatusText.Text = Strings.ContextMenu_GameBrowser_Failed;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Game search failed: " + ex.Message);
            if (!_closed && generation == _searchGeneration)
                if (!_closed)
                    StatusText.Text = Strings.ContextMenu_GameBrowser_Failed;
        }
        finally
        {
            if (ReferenceEquals(_searchCts, request))
                _searchCts = null;
            if (!_closed && generation == _searchGeneration)
            {
                SetBusy(false, StatusText.Text);
                UpdateCount();
            }
        }
    }

    internal static async Task<List<ActivityData>> SearchGamesAsync(string query, CancellationToken token)
    {
        string url = "https://apis.roblox.com/search-api/omni-search?searchQuery=" + Uri.EscapeDataString(query)
            + "&pageToken=&sessionId=" + SearchSessionId + "&pageType=all";
        using HttpResponseMessage response = await App.HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        string body = await Http.ReadStringBoundedAsync(response.Content, MaxResponseBytes, token);
        using JsonDocument document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("searchResults", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array)
            return new List<ActivityData>();
        List<ActivityData> results = new();
        HashSet<long> seen = new();
        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (!group.TryGetProperty("contents", out JsonElement contents) || contents.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement item in contents.EnumerateArray())
            {
                if (results.Count >= MaxSearchResults)
                    return results;
                if (item.TryGetProperty("isSponsored", out JsonElement sponsored) && sponsored.ValueKind == JsonValueKind.True)
                    continue;
                if (!item.TryGetProperty("rootPlaceId", out JsonElement place) || !place.TryGetInt64(out long id) || id <= 0 || !seen.Add(id))
                    continue;
                ActivityData activity = new() { PlaceId = id };
                if (item.TryGetProperty("universeId", out JsonElement universe) && universe.TryGetInt64(out long universeId))
                    activity.UniverseId = universeId;
                results.Add(activity);
            }
        }
        return results;
    }

    // Adds or removes the game from Favorites without launching it
    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_closed || sender is not FrameworkElement { Tag: GameBrowserTile tile } || tile.PlaceId <= 0)
            return;
        Integrations.FavoriteGames.Toggle(tile.PlaceId);
    }

    private void ServerOptions_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_closed || sender is not FrameworkElement { Tag: GameBrowserTile tile } element || tile.PlaceId <= 0)
            return;
        ShowServerMenu(element, tile, PlacementMode.Bottom);
    }

    private void GameTile_MouseRightButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_closed || sender is not FrameworkElement { Tag: GameBrowserTile tile } element || tile.PlaceId <= 0)
            return;
        ShowServerMenu(element, tile, PlacementMode.MousePoint);
    }

    private void ShowServerMenu(FrameworkElement target, GameBrowserTile tile, PlacementMode placement)
    {
        System.Windows.Controls.ContextMenu menu = new()
        {
            PlacementTarget = target,
            Placement = placement,
            MinWidth = 240
        };

        MenuItem playItem = new()
        {
            Header = Strings.Ui_Pages_Play,
            Icon = new TextBlock
            {
                Text = "\uE768",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14
            }
        };
        playItem.Click += (_, _) => _ = LaunchGameAsync(tile, null);
        menu.Items.Add(playItem);

        menu.Items.Add(new Separator());

        MenuItem privateServersItem = new()
        {
            Header = Strings.ContextMenu_ServerBrowser_PrivateServer,
            Icon = new TextBlock
            {
                Text = "\uE716",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14
            }
        };

        MenuItem loadingItem = new()
        {
            Header = Strings.Library_Servers_PrivateLoading,
            IsEnabled = false
        };
        privateServersItem.Items.Add(loadingItem);
        menu.Items.Add(privateServersItem);

        menu.Items.Add(new Separator());

        MenuItem browseItem = new()
        {
            Header = Strings.Ui_Session_Servers,
            Icon = new TextBlock
            {
                Text = "\uE753",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14
            }
        };
        browseItem.Click += (_, _) =>
        {
            if (SessionDock.ActiveInstance is { } dock)
            {
                dock.CloseTool("browser");
                dock.ShowTool("browser", "Servers", () => new SessionServerBrowser(_activity, _matchmaker, tile.PlaceId, tile.Name));
            }
            else
            {
                new SessionServerBrowser(_activity, _matchmaker, tile.PlaceId, tile.Name).Show();
            }
        };
        menu.Items.Add(browseItem);

        _ = PopulatePrivateServersAsync(privateServersItem, tile);

        menu.IsOpen = true;
    }

    private async Task PopulatePrivateServersAsync(MenuItem parent, GameBrowserTile tile)
    {
        try
        {
            (PrivateServersStatus status, List<RobloxPrivateServer> servers) = await RobloxServers.GetPrivateServersAsync(tile.PlaceId, _lifetimeToken);
            if (_closed)
                return;
            await Dispatcher.InvokeAsync(() =>
            {
                parent.Items.Clear();
                if (status == PrivateServersStatus.NotSignedIn)
                {
                    parent.Items.Add(new MenuItem { Header = Strings.Library_Servers_PrivateSignedOut, IsEnabled = false });
                    return;
                }
                if (status == PrivateServersStatus.Unavailable)
                {
                    parent.Items.Add(new MenuItem { Header = Strings.Library_Servers_PrivateUnavailable, IsEnabled = false });
                    return;
                }
                List<RobloxPrivateServer> valid = servers.Where(s => !string.IsNullOrEmpty(s.AccessCode)).ToList();
                if (valid.Count == 0)
                {
                    parent.Items.Add(new MenuItem { Header = Strings.Library_Servers_PrivateEmpty, IsEnabled = false });
                    return;
                }
                parent.Header = $"{Strings.ContextMenu_ServerBrowser_PrivateServer} ({valid.Count})";
                foreach (RobloxPrivateServer server in valid)
                {
                    string label = string.IsNullOrEmpty(server.Name) ? Strings.ContextMenu_ServerBrowser_PrivateServer : server.Name;
                    if (!string.IsNullOrEmpty(server.OwnerName))
                        label += $" ({server.OwnerName})";
                    if (server.MaxPlayers > 0)
                        label += $" - {server.Playing}/{server.MaxPlayers}";
                    MenuItem serverItem = new()
                    {
                        Header = label,
                        Icon = new TextBlock
                        {
                            Text = "\uE77B",
                            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                            FontSize = 14
                        }
                    };
                    string code = server.AccessCode;
                    serverItem.Click += (_, _) => _ = LaunchGameAsync(tile, code);
                    parent.Items.Add(serverItem);
                }
            });
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "Private servers could not be loaded: " + ex.Message);
            if (!_closed)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    parent.Items.Clear();
                    parent.Items.Add(new MenuItem { Header = Strings.Library_Servers_PrivateUnavailable, IsEnabled = false });
                });
            }
        }
    }

    private void GameTile_Click(object sender, RoutedEventArgs e)
        => _ = PortableOverlay.RunAsync(this, () => GameTile_ClickAsync(sender, e));

    private async Task GameTile_ClickAsync(object sender, RoutedEventArgs e)
    {
        // The star inside a tile is its own button, its click is not a launch
        if (e.OriginalSource is FrameworkElement { Tag: GameBrowserTile } source && !ReferenceEquals(source, sender))
            return;
        if (_launching || _closed || sender is not Button { Tag: GameBrowserTile tile } || tile.PlaceId <= 0)
            return;
        await LaunchGameAsync(tile, null);
    }

    private async Task LaunchGameAsync(GameBrowserTile tile, string? accessCode)
    {
        const string LOG_IDENT = "SessionGameBrowser::LaunchGameAsync";
        if (_launching || _closed || tile.PlaceId <= 0)
            return;
        _launching = true;
        bool handoff = _matchmaker != null && _activity.InGame;
        if (handoff)
            SetBusy(true, Strings.ContextMenu_GameBrowser_Loading);
        bool launched = false;
        try
        {
            launched = await LaunchExperienceAsync(_activity, _matchmaker, tile.PlaceId, accessCode);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The selected game could not be opened: " + ex.Message);
        }
        finally
        {
            _launching = false;
            if (handoff && !_closed)
                SetBusy(false, string.Empty);
        }
        if (!launched && !_closed)
            StatusText.Text = Strings.ContextMenu_GameBrowser_Failed;
    }

    internal static async Task<bool> LaunchExperienceAsync(ActivityWatcher activity, ServerMatchmaker? matchmaker, long placeId, string? accessCode = null)
    {
        if (matchmaker != null && activity.InGame)
            return await Task.Run(() => matchmaker.LaunchPlaceAsync(placeId, null, CancellationToken.None, accessCode)).ConfigureAwait(false);

        string executable = Paths.LaunchExecutable;
        ProcessStartInfo startInfo = new()
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? string.Empty
        };
        startInfo.ArgumentList.Add("-player");
        startInfo.ArgumentList.Add(LaunchInterceptor.BuildExperienceUri(placeId, accessCode: accessCode));
        if (activity.InGame)
            startInfo.ArgumentList.Add("-overlayserverjoin");
        using Process? process = Process.Start(startInfo);
        return process != null;
    }

    // One tile per game: a game's subplaces and the same game reached from different places are the same tile
    private void ReplaceGames(IEnumerable<GameBrowserTile> games)
    {
        Games.Clear();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (GameBrowserTile game in games)
        {
            if (seen.Add(game.GameKey))
                Games.Add(game);
        }
    }

    private void SetBusy(bool busy, string status)
    {
        LoadingBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = status;
    }

    private void UpdateCount()
    {
    }

    private void CancelSearch()
    {
        _searchGeneration++;
        _searchCts?.Cancel();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_closed)
            return;
        _closed = true;
        Loaded -= OnLoaded;
        Closed -= OnClosed;
        Integrations.FavoriteGames.Changed -= OnFavoriteGameChanged;
        SearchBox.TextChanged -= SearchBox_TextChanged;
        _searchTimer.Stop();
        _searchTimer.Tick -= OnSearchTick;
        _searchCts?.Cancel();
        _searchCts = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
        Games.Clear();
        DataContext = null;
    }
}

public sealed class GameBrowserTile : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isFavorite;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
                return;
            _isFavorite = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsFavorite)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FavoriteGlyph)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FavoriteTip)));
        }
    }

    public string FavoriteGlyph => _isFavorite ? "\uEB52" : "\uEB51";

    public string FavoriteTip => _isFavorite ? "Remove from favorites" : "Add to favorites";
    private readonly ActivityData _activity;

    public long PlaceId => _activity.PlaceId;

    // The game a tile is for: its universe when known, otherwise its place
    public string GameKey => _activity.UniverseDetails?.Data?.Id is long universe and > 0 ? "u" + universe
        : _activity.UniverseId > 0 ? "u" + _activity.UniverseId
        : "p" + _activity.PlaceId;
    public string Name => _activity.UniverseDetails?.Data?.Name ?? _activity.GameName;
    private BitmapSource? _thumbnail;
    private bool _thumbnailResolved;

    public string ThumbnailUrl => _activity.UniverseDetails?.Thumbnail?.ImageUrl ?? string.Empty;

    // Decoded at tile size, the full thumbnail is several times larger than the 148 pixel tile
    public ImageSource? Thumbnail
    {
        get
        {
            if (_thumbnailResolved)
                return _thumbnail;
            _thumbnailResolved = true;
            if (!Uri.TryCreate(ThumbnailUrl, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                return null;
            if (Voidstrap.Utility.Platform.UsesPortableUi)
            {
                _ = LoadPortableThumbnailAsync(uri, Dispatcher.CurrentDispatcher);
                return _thumbnail;
            }
            try
            {
                BitmapImage image = new();
                image.BeginInit();
                image.UriSource = uri;
                image.DecodePixelWidth = 320;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.EndInit();
                _thumbnail = image;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("SessionGameBrowser", "A game thumbnail could not be loaded: " + ex.Message);
            }
            return _thumbnail;
        }
    }
    private async Task LoadPortableThumbnailAsync(Uri uri, Dispatcher dispatcher)
    {
        try
        {
            BitmapSource? image = await DynamicRenderSystem.LoadWebImageAsync(uri.AbsoluteUri, 320).ConfigureAwait(false);
            if (image == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;
            await dispatcher.InvokeAsync(() =>
            {
                _thumbnail = image;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumbnail)));
            }, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SessionGameBrowser", "A game thumbnail could not be loaded: " + ex.Message.Split('\n')[0]);
        }
    }

    public string PlayingText => _activity.UniverseDetails?.Data?.Playing is long playing ? Compact(playing) + " playing" : string.Empty;

    // 52, 1.1K, 23K, 1.2M
    private static string Compact(long value)
    {
        System.Globalization.CultureInfo culture = Locale.CurrentCulture;
        if (value >= 1_000_000)
            return (value / 1_000_000d).ToString(value >= 10_000_000 ? "0" : "0.#", culture) + "M";
        if (value >= 1_000)
            return (value / 1_000d).ToString(value >= 10_000 ? "0" : "0.#", culture) + "K";
        return value.ToString(culture);
    }

    public GameBrowserTile(ActivityData activity)
    {
        _activity = activity;
        _isFavorite = Integrations.FavoriteGames.Contains(activity.PlaceId);
    }
}
