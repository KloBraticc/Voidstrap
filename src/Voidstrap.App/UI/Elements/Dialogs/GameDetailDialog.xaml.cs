using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Pages;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Dialogs
{
    public partial class GameDetailDialog : UserControl
    {
        private readonly long _placeId;
        private long _universeId;
        private readonly CancellationTokenSource _cts = new();
        private bool _released;
        private bool _detailsLoaded;
        private long? _price;
        private bool _isPurchased;

        public event EventHandler? CloseRequested;

        public event EventHandler? ViewPageRequested;

        public LibraryServersViewModel Servers { get; } = new(virtualized: true);

        public long PlaceId => _placeId;

        public long UniverseId => _universeId;

        internal string GameName => TitleText.Text;

        public GameDetailDialog(long placeId, long universeId, string name)
        {
            _placeId = placeId;
            _universeId = universeId;
            DataContext = this;
            InitializeComponent();
            TitleText.Text = string.IsNullOrEmpty(name) ? $"Place {placeId}" : name;
            AiTag.UniverseId = universeId;
            if (universeId != 0)
            {
                if (UniverseDetails.LoadFromCache(universeId)?.Data is GameDetailResponse known)
                    ShowInfo(known.Name, known.Creator?.Name, known.Creator?.HasVerifiedBadge == true, known.Genre);
                VoteBar.UniverseId = universeId;
                ShowLiveData(universeId);
                bool hasPurchased = GameLiveData.TryGetPurchased(universeId, out bool cachedOwned);
                if (GameLiveData.TryGetStats(universeId, out GameLiveStats cachedStats))
                    ApplyPrice(cachedStats.Price, hasPurchased ? cachedOwned : null);
                else
                    ApplyPrice(UniverseDetails.LoadFromCache(universeId)?.Data?.Price, hasPurchased ? cachedOwned : null);
            }
            Servers.SetViewActive(true);
            Servers.SetGame(new LibraryGameEntry { PlaceId = placeId, UniverseId = universeId, Name = TitleText.Text });
            ReviewControl.SetGame(universeId, placeId);
            _ = LoadAsync(_cts.Token);
            AccountBar.PlaceId = placeId;
            _ = RunLiveLoopAsync(_cts.Token);
            GameLiveData.Changed += OnLiveDataChanged;
            Servers.ShownFromStart += OnServersShownFromStart;
        }

        public void Activate()
        {
            if (!_released)
                Servers.IsServersTabSelected = true;
        }

        public void Release()
        {
            if (_released)
                return;
            _released = true;
            GameLiveData.Changed -= OnLiveDataChanged;
            Servers.ShownFromStart -= OnServersShownFromStart;
            _cts.Cancel();
            _cts.Dispose();
            Servers.SetViewActive(false);
            Servers.SetGame(null);
        }

        private async Task LoadAsync(CancellationToken token)
        {
            const string LOG_IDENT = "GameDetailDialog::LoadAsync";

            try
            {
                if (_universeId == 0)
                {
                    string uniJson = await Http.GetString($"https://apis.roblox.com/universes/v1/places/{_placeId}/universe", token);
                    using JsonDocument uniDoc = JsonDocument.Parse(uniJson);
                    if (uniDoc.RootElement.TryGetProperty("universeId", out JsonElement uid) && uid.ValueKind == JsonValueKind.Number)
                        _universeId = uid.GetInt64();
                }
                if (_universeId != 0)
                {
                    VoteBar.UniverseId = _universeId;
                    AiTag.UniverseId = _universeId;
                    ShowLiveData(_universeId);
                    if (GameLiveData.TryGetPrice(_universeId, out long? cachedPrice))
                    {
                        bool? cachedOwned = GameLiveData.TryGetPurchased(_universeId, out bool owned) ? owned : null;
                        ApplyPrice(cachedPrice, cachedOwned);
                    }
                }
                if (_universeId != 0)
                    await Task.WhenAll(LoadDetailsAsync(token), LoadImagesAsync(token));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
            }
        }

        private async Task LoadDetailsAsync(CancellationToken token)
        {
            const string LOG_IDENT = "GameDetailDialog::LoadDetailsAsync";

            try
            {
                string json = await Http.GetString($"https://games.roblox.com/v1/games?universeIds={_universeId}", token);
                using JsonDocument doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
                    return;
                JsonElement g = data[0];
                string name = g.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
                string creator = "";
                bool verified = false;
                if (g.TryGetProperty("creator", out JsonElement c))
                {
                    creator = c.TryGetProperty("name", out JsonElement cn) ? cn.GetString() ?? "" : "";
                    verified = c.TryGetProperty("hasVerifiedBadge", out JsonElement vb) && vb.ValueKind == JsonValueKind.True;
                }
                string genre = g.TryGetProperty("genre", out JsonElement ge) ? ge.GetString() ?? "" : "";
                long playing = g.TryGetProperty("playing", out JsonElement pl) && pl.ValueKind == JsonValueKind.Number ? pl.GetInt64() : 0;
                long visits = g.TryGetProperty("visits", out JsonElement vi) && vi.ValueKind == JsonValueKind.Number ? vi.GetInt64() : 0;
                long favorites = g.TryGetProperty("favoritedCount", out JsonElement fa) && fa.ValueKind == JsonValueKind.Number ? fa.GetInt64() : 0;
                long? price = GameLiveData.ReadPrice(g);
                GameLiveData.RememberPrice(_universeId, price);
                if (token.IsCancellationRequested)
                    return;
                _detailsLoaded = true;
                bool? cachedOwned = price is > 0 && GameLiveData.TryGetPurchased(_universeId, out bool owned) ? owned : null;
                ApplyPrice(price, cachedOwned);
                if (price is > 0)
                    _ = LoadPurchasedAsync(_cts.Token);
                ReviewControl.SetGame(_universeId, _placeId);
                ShowInfo(name, creator, verified, genre);
                CountUpText.SetValue(ActiveText, playing);
                CountUpText.SetValue(VisitsText, visits);
                CountUpText.SetValue(FavoritesText, favorites);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (ex is Http.RateLimitedException)
                    GameLiveData.NoteRateLimit();
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
            }
        }

        private void ShowInfo(string? name, string? creator, bool verified, string? genre)
        {
            if (!string.IsNullOrEmpty(name))
                TitleText.Text = name;
            CreatorText.Text = creator ?? "";
            CreatorChip.ToolTip = creator;
            CreatorChip.Visibility = string.IsNullOrEmpty(creator) ? Visibility.Collapsed : Visibility.Visible;
            VerifiedIcon.Visibility = verified ? Visibility.Visible : Visibility.Collapsed;
            GenreText.Text = genre ?? "";
            GenreChip.Visibility = string.IsNullOrEmpty(genre) || genre.Equals("All", StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async Task LoadImagesAsync(CancellationToken token)
        {
            await Task.WhenAll(
                LoadImageAsync(
                    $"https://thumbnails.roblox.com/v1/games/multiget/thumbnails?universeIds={_universeId}&countPerUniverse=1&defaults=true&size=768x432&format=Png&isCircular=false",
                    true,
                    960,
                    BannerHost,
                    token
                ),
                LoadImageAsync(
                    $"https://thumbnails.roblox.com/v1/games/icons?universeIds={_universeId}&size=150x150&format=Png&isCircular=false",
                    false,
                    160,
                    IconHost,
                    token
                )
            );
        }

        private async Task LoadImageAsync(string api, bool nested, int width, Border target, CancellationToken token)
        {
            const string LOG_IDENT = "GameDetailDialog::LoadImageAsync";

            try
            {
                string json = await Http.GetString(api, token);
                string? url = null;
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
                    {
                        JsonElement item = data[0];
                        if (nested)
                        {
                            if (item.TryGetProperty("thumbnails", out JsonElement thumbs) && thumbs.ValueKind == JsonValueKind.Array && thumbs.GetArrayLength() > 0)
                                item = thumbs[0];
                            else
                                return;
                        }
                        if (item.TryGetProperty("imageUrl", out JsonElement u))
                            url = u.GetString();
                    }
                }
                if (string.IsNullOrEmpty(url))
                    return;
                var bitmap = await AppImage.LoadAsync(url, width, token);
                if (bitmap != null && !token.IsCancellationRequested)
                {
                    if (Voidstrap.Utility.Platform.UsesPortableUi && ReferenceEquals(target, IconHost))
                    {
                        IconImage.Source = bitmap;
                        IconImage.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        target.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
            }
        }

        private void AccountBar_AccountSwitched(object? sender, EventArgs e)
        {
            if (!_released)
            {
                Servers.RefreshCommand.Execute(null);
                if (_price is > 0 && _universeId != 0)
                    _ = LoadPurchasedAsync(_cts.Token);
            }
        }

        private async Task RunLiveLoopAsync(CancellationToken token)
        {
            const string LOG_IDENT = "GameDetailDialog::RunLiveLoopAsync";

            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(GameLiveData.InBackoff() ? 60 : 20), token);
                    if (_detailsLoaded)
                        await GameLiveData.RefreshStatsAsync(_universeId, token);
                    else if (!GameLiveData.InBackoff())
                        await LoadAsync(token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
            }
        }

        private void OnLiveDataChanged(object? sender, long universeId)
        {
            if (Dispatcher.CheckAccess())
                ShowLiveData(universeId);
            else
                Dispatcher.BeginInvoke(new Action<long>(ShowLiveData), universeId);
        }

        private void ShowLiveData(long universeId)
        {
            if (_released || universeId != _universeId)
                return;
            if (GameLiveData.TryGetStats(universeId, out GameLiveStats stats))
            {
                CountUpText.SetValue(ActiveText, stats.Playing);
                CountUpText.SetValue(VisitsText, stats.Visits);
                CountUpText.SetValue(FavoritesText, stats.Favorites);
                ApplyPrice(stats.Price, GameLiveData.TryGetPurchased(universeId, out bool owned) ? owned : null);
            }
            if (GameLiveData.TryGetVotes(universeId, out GameVoteCounts votes) && !double.IsNaN(votes.LikePercent))
                CountUpText.SetValue(RatingText, votes.LikePercent);
        }

        private async Task LoadPurchasedAsync(CancellationToken token)
        {
            const string LOG_IDENT = "GameDetailDialog::LoadPurchasedAsync";

            try
            {
                Dictionary<long, bool> owned = await GameLiveData.FetchPurchasedAsync(new[] { _universeId }, token);
                if (token.IsCancellationRequested || _released || !owned.TryGetValue(_universeId, out bool isOwned))
                    return;
                ApplyPrice(_price, isOwned);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
            }
        }

        private void ApplyPrice(long? price, bool? isPurchased = null)
        {
            _price = price is > 0 ? price : null;
            if (isPurchased.HasValue)
                _isPurchased = isPurchased.Value;
            else if (_price == null)
                _isPurchased = false;
            bool visible = _price is > 0;
            bool owned = visible && _isPurchased;
            PriceRobuxIcon.Visibility = visible && !owned ? Visibility.Visible : Visibility.Collapsed;
            PricePurchasedIcon.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;
            string formatted = GameLiveData.FormatRobux(_price);
            PriceText.Text = owned ? Strings.Library_Store_Purchased : GameLiveData.FormatRobuxAmount(_price);
            PriceChip.ToolTip = owned ? $"{Strings.Library_Store_Purchased} ({formatted})" : formatted;
            PriceChip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static readonly HttpClient SubplaceHttp = VpnHttpClient.Create(TimeSpan.FromSeconds(20));

        private bool _subplacesRequested;

        private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, Tabs))
                return;
            if (SubplacesTab.IsSelected && !_subplacesRequested && !_released)
            {
                _subplacesRequested = true;
                _ = LoadSubplacesAsync(_cts.Token);
            }
        }

        private async Task LoadSubplacesAsync(CancellationToken token)
        {
            const string LOG_IDENT = "GameDetailDialog::LoadSubplacesAsync";

            ShowSubplaceStatus(Strings.Shortcuts_SubplaceLoading, true);
            string status = "";
            bool retry = false;
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                IReadOnlyList<RobloxSubplaces.Place> places = await RobloxSubplaces.GetAsync(SubplaceHttp, _placeId, timeout.Token, _universeId);
                if (token.IsCancellationRequested)
                    return;
                SubplaceList.ItemsSource = places;
                status = places.Count == 0 ? Strings.Shortcuts_SubplaceEmpty : "";
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested)
                    return;
                status = Strings.Shortcuts_SubplaceTimeout;
                retry = true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
                status = Strings.Shortcuts_SubplaceFailed;
                retry = true;
            }
            if (retry)
                _subplacesRequested = false;
            ShowSubplaceStatus(status, false);
        }

        private void ShowSubplaceStatus(string text, bool loading)
        {
            SubplaceProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            SubplaceStatusText.Text = text;
            SubplaceStatusText.Visibility = SubplaceProgress.Visibility;
            SubplaceMessageText.Text = text;
            SubplaceMessage.Visibility = !loading && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnServersShownFromStart(object? sender, EventArgs e)
        {
            if (ServerList.Template?.FindName("ServerScroll", ServerList) is ScrollViewer scroll)
                scroll.ScrollToTop();
        }

        private void ServerList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Servers.HasMoreServers && e.VerticalOffset > 0 && e.VerticalOffset + e.ViewportHeight * 2 >= e.ExtentHeight)
                Servers.LoadMoreCommand.Execute(null);
        }

        private void Subplace_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: RobloxSubplaces.Place place })
                HomePageViewModel.LaunchPlace(place.Id);
        }

        private void Play_Click(object sender, RoutedEventArgs e) => HomePageViewModel.LaunchPlace(_placeId);

        private void ViewPage_Click(object sender, RoutedEventArgs e) => ViewPageRequested?.Invoke(this, EventArgs.Empty);

        private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
