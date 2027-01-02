using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Pages
{
    internal sealed class DiscoverGameEntry : NotifyPropertyChangedViewModel
    {
        private string _playerCount = string.Empty;

        private string _likePercent = string.Empty;

        private string? _thumbnailUrl;

        private bool _isFavorite;

        private long? _price;

        private bool _isPurchased;

        public long UniverseId { get; init; }

        public long PlaceId { get; init; }

        public string Name { get; init; } = string.Empty;

        public string PlayerCount
        {
            get => _playerCount;
            set => SetProperty(ref _playerCount, value);
        }

        public string LikePercent
        {
            get => _likePercent;
            set
            {
                if (SetProperty(ref _likePercent, value))
                    OnPropertyChanged(nameof(LikeVisibility));
            }
        }

        public long Players { get; init; }

        public int Rating { get; init; } = -1;

        public Visibility LikeVisibility => LikePercent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public void Update(DiscoverGameEntry latest)
        {
            PlayerCount = latest.PlayerCount;
            LikePercent = latest.LikePercent;
            ThumbnailUrl = latest.ThumbnailUrl;
            Price = latest.Price;
            IsPurchased = latest.IsPurchased;
        }

        public static DiscoverGameEntry From(RobloxGame game) => new()
        {
            UniverseId = game.UniverseId,
            PlaceId = UniverseDetails.TryGetRootPlaceId(game.UniverseId, out long rootPlaceId) ? rootPlaceId : game.PlaceId,
            Name = game.Name,
            PlayerCount = HomePageViewModel.FormatCount(game.Players),
            Players = game.Players,
            Rating = game.Rating,
            LikePercent = game.Rating >= 0 ? game.Rating + "%" : string.Empty,
            Price = GameLiveData.TryGetPrice(game.UniverseId, out long? price) ? price : null,
        };

        public long? Price
        {
            get => _price;
            set
            {
                if (SetProperty(ref _price, value))
                {
                    OnPropertyChanged(nameof(HasPrice));
                    OnPropertyChanged(nameof(PriceDisplay));
                    OnPropertyChanged(nameof(PriceAmountDisplay));
                    OnPropertyChanged(nameof(PriceBadgeText));
                    OnPropertyChanged(nameof(RobuxIconVisibility));
                    OnPropertyChanged(nameof(PurchasedIconVisibility));
                    OnPropertyChanged(nameof(PriceTooltip));
                    OnPropertyChanged(nameof(PriceVisibility));
                }
            }
        }

        public bool IsPurchased
        {
            get => _isPurchased;
            set
            {
                if (SetProperty(ref _isPurchased, value))
                {
                    OnPropertyChanged(nameof(PriceBadgeText));
                    OnPropertyChanged(nameof(RobuxIconVisibility));
                    OnPropertyChanged(nameof(PurchasedIconVisibility));
                    OnPropertyChanged(nameof(PriceTooltip));
                }
            }
        }

        public bool HasPrice => _price is > 0;

        public string PriceDisplay => GameLiveData.FormatRobux(_price);

        public string PriceAmountDisplay => GameLiveData.FormatRobuxAmount(_price);

        public string PriceBadgeText => IsPurchased ? Resources.Strings.Library_Store_Purchased : PriceAmountDisplay;

        public Visibility RobuxIconVisibility => HasPrice && !IsPurchased ? Visibility.Visible : Visibility.Collapsed;

        public Visibility PurchasedIconVisibility => HasPrice && IsPurchased ? Visibility.Visible : Visibility.Collapsed;

        public string PriceTooltip => HasPrice ? (IsPurchased ? $"{Resources.Strings.Library_Store_Purchased} ({PriceDisplay})" : PriceDisplay) : string.Empty;

        public Visibility PriceVisibility => HasPrice ? Visibility.Visible : Visibility.Collapsed;

        public string? ThumbnailUrl
        {
            get => _thumbnailUrl;
            set => SetProperty(ref _thumbnailUrl, value);
        }

        public bool IsFavorite
        {
            get => _isFavorite;
            set => SetProperty(ref _isFavorite, value);
        }
    }

    internal sealed partial class HomePageViewModel
    {
        private const int RecommendedLimit = 6;

        private const int FeaturedCandidateLimit = 10;

        private static readonly TimeSpan PictureLimit = TimeSpan.FromSeconds(4);

        private DiscoverGameEntry? _featuredGame;

        private string? _featuredVideoPath;

        public ObservableCollection<DiscoverGameEntry> Recommended { get; } = new();

        public DiscoverGameEntry? FeaturedGame
        {
            get => _featuredGame;
            private set
            {
                if (SetProperty(ref _featuredGame, value))
                    OnPropertyChanged(nameof(FeaturedVisibility));
            }
        }

        public string? FeaturedVideoPath
        {
            get => _featuredVideoPath;
            private set => SetProperty(ref _featuredVideoPath, value);
        }

        public Visibility FeaturedVisibility => _featuredGame != null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility RecommendedVisibility => Recommended.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private ICommand? _playDiscoverCommand;

        public ICommand PlayDiscoverCommand => _playDiscoverCommand ??= new RelayCommand<DiscoverGameEntry>(PlayDiscover);

        private sealed record DiscoverGames(
            string? Login,
            List<DiscoverGameEntry> Picks,
            List<DiscoverGameEntry> Popular,
            Dictionary<long, DiscoverGameEntry> Found
        );

        private const int DiscoverAttempts = 2;

        private static readonly Lock DiscoverLock = new();

        private static Task<DiscoverGames>? _discoverRequest;

        private SavedHomePage? _shownPage;

        private static SavedGame ToSaved(DiscoverGameEntry game) =>
            new(game.UniverseId, game.PlaceId, game.Name, game.PlayerCount, game.LikePercent, game.ThumbnailUrl, game.Price, Purchased: game.IsPurchased);

        private static DiscoverGameEntry FromSaved(SavedGame game) =>
            new()
            {
                UniverseId = game.UniverseId,
                PlaceId = game.PlaceId,
                Name = game.Name,
                PlayerCount = game.PlayerCount,
                LikePercent = game.LikePercent,
                ThumbnailUrl = game.ThumbnailUrl,
                Price = game.Price,
                IsPurchased = game.Purchased,
            };

        internal void ShowSavedPicks()
        {
            SavedHomePage? page = HomePageCache.Current;
            if (page == null || ReferenceEquals(page, _shownPage))
                return;
            if (_shownPage is { Login: not null } before && before.Login != page.Login)
            {
                foreach (HistoryGameEntry card in _gameHistory)
                    card.IsPurchased = false;
            }
            _shownPage = page;
            ShowRecommended(page.Recommended.ConvertAll(FromSaved));
            if (page.Featured == null)
                return;
            FeaturedGame = FromSaved(page.Featured);
            FeaturedVideoPath = page.FeaturedVideoPath;
        }

        private void ShowRecommended(List<DiscoverGameEntry> games)
        {
            for (int index = 0; index < games.Count; index++)
            {
                if (index == Recommended.Count)
                    Recommended.Add(games[index]);
                else if (Recommended[index].UniverseId == games[index].UniverseId)
                    Recommended[index].Update(games[index]);
                else
                    Recommended[index] = games[index];
            }
            while (Recommended.Count > games.Count)
                Recommended.RemoveAt(Recommended.Count - 1);
            OnPropertyChanged(nameof(RecommendedVisibility));
        }

        private static async Task LoadDiscoverAsync(WeakReference<HomePageViewModel> home, bool force)
        {
            bool keepShown = !force && HomePageCache.ArePicksCurrent;
            DiscoverGames games = await RequestDiscoverAsync(home.TryGetTarget(out HomePageViewModel? asking) ? asking._history : null);
            await Task.WhenAll(LoadPicksAsync(home, games, keepShown), LoadFeaturedAsync(home, games.Login, games.Popular));
        }

        private static async Task LoadPicksAsync(WeakReference<HomePageViewModel> home, DiscoverGames games, bool keepShown)
        {
            bool hasPictures = games.Picks.Exists(static game => !string.IsNullOrEmpty(game.ThumbnailUrl));
            if (!hasPictures && (games.Picks.Count == 0 || HomePageCache.Current is { Recommended.Count: > 0 }))
                return;
            Task pictures = Task.WhenAll(games.Picks.Select(static game => HomePageCache.LoadPictureAsync(game.ThumbnailUrl)));
            List<SavedGame> picks = games.Picks.ConvertAll(ToSaved);
            await Task.Run(() => HomePageCache.SavePicks(games.Login, picks));
            if (keepShown && home.TryGetTarget(out HomePageViewModel? page) && page.Recommended.Count > 0)
            {
                await RefreshRecommendedAsync(page.Recommended.ToList(), games.Found);
                return;
            }
            await Task.WhenAny(pictures, Task.Delay(PictureLimit));
            if (home.TryGetTarget(out page))
                page.ShowRecommended(games.Picks);
        }

        private static async Task RefreshRecommendedAsync(List<DiscoverGameEntry> shown, Dictionary<long, DiscoverGameEntry> found)
        {
            foreach (DiscoverGameEntry game in shown)
            {
                if (!found.TryGetValue(game.UniverseId, out DiscoverGameEntry? latest))
                    continue;
                game.PlayerCount = latest.PlayerCount;
                game.LikePercent = latest.LikePercent;
            }
            List<long> missing = shown.Select(static game => game.UniverseId).Where(id => !found.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                Task<Dictionary<long, GameDetailResponse>> details = Task.Run(() => RobloxGamesApi.GetManyAsync(missing, CancellationToken.None));
                Dictionary<long, string> likes = await Task.Run(() => FetchLikesAsync(missing, CancellationToken.None));
                Dictionary<long, GameDetailResponse> live = await details;
                foreach (DiscoverGameEntry game in shown)
                {
                    if (live.TryGetValue(game.UniverseId, out GameDetailResponse? latest))
                        game.PlayerCount = FormatCount(latest.Playing);
                    if (likes.TryGetValue(game.UniverseId, out string? like))
                        game.LikePercent = like;
                }
            }
            await Task.Run(() => FillGamePricesAsync(shown, CancellationToken.None));
        }

        private static async Task LoadFeaturedAsync(WeakReference<HomePageViewModel> home, string? login, List<DiscoverGameEntry> popular)
        {
            const string LOG_IDENT = "HomePageViewModel::LoadFeaturedAsync";
            if (popular.Count == 0)
                return;
            DiscoverGameEntry mostPlayed = popular.Find(static game => !string.IsNullOrEmpty(game.ThumbnailUrl)) ?? popular[0];
            if (HomePageCache.Current?.Featured == null)
                await ShowFeaturedAsync(home, login, mostPlayed, null);
            foreach (DiscoverGameEntry game in popular)
            {
                string? video = await Task.Run(() => GameVideoStore.GetLocalVideoAsync(game.UniverseId, CancellationToken.None));
                if (string.IsNullOrEmpty(video))
                    continue;
                if (HomePageCache.Current?.Featured?.UniverseId != game.UniverseId)
                    App.Logger.WriteLine(LOG_IDENT, "Most played game with a trailer is now " + game.Name + " with " + game.Players + " players");
                await ShowFeaturedAsync(home, login, game, video);
                return;
            }
            App.Logger.WriteLine(LOG_IDENT, "None of the top games has a trailer video");
            if (!await Task.Run(static () => GameVideoStore.IsPlayableVideo(HomePageCache.Current?.FeaturedVideoPath)))
                await ShowFeaturedAsync(home, login, mostPlayed, null);
        }

        private static async Task ShowFeaturedAsync(WeakReference<HomePageViewModel> home, string? login, DiscoverGameEntry game, string? video)
        {
            await HomePageCache.LoadFeaturedPictureAsync(game.ThumbnailUrl);
            if (home.TryGetTarget(out HomePageViewModel? page))
            {
                page.FeaturedGame = game;
                page.FeaturedVideoPath = video;
            }
            SavedGame saved = ToSaved(game);
            await Task.Run(() => HomePageCache.SaveFeatured(login, saved, video));
        }

        private static async Task<DiscoverGames> RequestDiscoverAsync(IEnumerable<ActivityData>? history)
        {
            HashSet<long> played = (history ?? []).Select(static session => session.UniverseId).ToHashSet();
            for (int attempt = 1; ; attempt++)
            {
                DiscoverGames games = await ShareDiscoverRequest(played).ConfigureAwait(false);
                if (games.Login == SavedAccounts.ReadLiveLogin().Fingerprint)
                    return games;
                if (attempt == DiscoverAttempts)
                    return games with { Picks = [] };
            }
        }

        private static Task<DiscoverGames> ShareDiscoverRequest(HashSet<long> played)
        {
            lock (DiscoverLock)
            {
                if (_discoverRequest is not { IsCompleted: false })
                    _discoverRequest = Task.Run(() => FindDiscoverGamesAsync(played));
                return _discoverRequest;
            }
        }

        private static async Task<DiscoverGames> FindDiscoverGamesAsync(HashSet<long> played)
        {
            string session = Guid.NewGuid().ToString();
            string? login = SavedAccounts.ReadLiveLogin().Fingerprint;
            Task<List<DiscoverGameEntry>> recommending = ReadOmniRecommendationsAsync(session);
            Task<RobloxApiResponse> sorting = RobloxCookie.SendGetWithCookieAsync(
                "https://apis.roblox.com/explore-api/v1/get-sorts?sessionId=" + session,
                null,
                CancellationToken.None
            );
            await Task.WhenAll(recommending, sorting).ConfigureAwait(false);
            List<DiscoverGameEntry> recommended = await recommending.ConfigureAwait(false);
            RobloxApiResponse sorts = await sorting.ConfigureAwait(false);
            List<DiscoverGameEntry> topPlaying = new();
            List<DiscoverGameEntry> fallback = new();
            if (sorts.StatusCode == 200 && sorts.Body != null)
                ReadExploreSorts(sorts.Body, topPlaying, fallback);

            List<DiscoverGameEntry> picks = recommended.Concat(fallback)
                .Where(game => !played.Contains(game.UniverseId))
                .DistinctBy(static game => game.UniverseId)
                .Take(RecommendedLimit)
                .ToList();
            List<DiscoverGameEntry> popular = (topPlaying.Count > 0 ? topPlaying : fallback)
                .Where(static game => !game.Name.Contains("Brookhaven", StringComparison.OrdinalIgnoreCase))
                .DistinctBy(static game => game.UniverseId)
                .OrderByDescending(static game => game.Players)
                .Take(FeaturedCandidateLimit)
                .ToList();
            List<DiscoverGameEntry> shown = picks.Concat(popular).ToList();
            await Task.WhenAll(
                    FillDiscoverThumbnailsAsync(shown, CancellationToken.None),
                    FillGamePricesAsync(shown, CancellationToken.None)
                )
                .ConfigureAwait(false);
            FillKnownThumbnails(shown);
            return new DiscoverGames(
                login,
                picks,
                popular,
                recommended.Concat(topPlaying).Concat(fallback).DistinctBy(static game => game.UniverseId).ToDictionary(static game => game.UniverseId)
            );
        }

        private static void FillKnownThumbnails(List<DiscoverGameEntry> games)
        {
            if (HomePageCache.Current is not { } page)
                return;
            Dictionary<long, string?> known = page.Recommended
                .Append(page.Featured)
                .OfType<SavedGame>()
                .DistinctBy(static game => game.UniverseId)
                .ToDictionary(static game => game.UniverseId, static game => game.ThumbnailUrl);
            foreach (DiscoverGameEntry game in games)
            {
                if (string.IsNullOrEmpty(game.ThumbnailUrl))
                    game.ThumbnailUrl = known.GetValueOrDefault(game.UniverseId);
            }
        }

        private static void ReadExploreSorts(string body, List<DiscoverGameEntry> topPlaying, List<DiscoverGameEntry> fallback)
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("sorts", out JsonElement sorts) || sorts.ValueKind != JsonValueKind.Array)
                return;
            foreach (JsonElement sort in sorts.EnumerateArray())
            {
                if (!sort.TryGetProperty("games", out JsonElement games) || games.ValueKind != JsonValueKind.Array)
                    continue;
                string sortId = sort.TryGetProperty("sortId", out JsonElement id) ? id.GetString() ?? "" : "";
                List<DiscoverGameEntry> target = sortId.Contains("top-playing", StringComparison.OrdinalIgnoreCase) ? topPlaying : fallback;
                foreach (JsonElement game in games.EnumerateArray())
                    if (RobloxGameSearch.ReadGame(game) is { } entry)
                        target.Add(DiscoverGameEntry.From(entry));
            }
        }

        internal static async Task<List<DiscoverGameEntry>> ReadOmniRecommendationsAsync(string session)
        {
            List<DiscoverGameEntry> result = new();
            string? cookie = RobloxCookie.Get();
            if (string.IsNullOrEmpty(cookie))
                return result;
            RobloxApiResponse response = await RobloxCookie
                .SendPostWithCookieAsync(
                    "https://apis.roblox.com/discovery-api/omni-recommendation",
                    "{\"pageType\":\"Home\",\"sessionId\":\"" + session + "\"}",
                    cookie,
                    CancellationToken.None
                )
                .ConfigureAwait(false);
            if (response.StatusCode != 200 || response.Body == null)
                return result;
            using JsonDocument doc = JsonDocument.Parse(response.Body);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("contentMetadata", out JsonElement metadata)
                || !metadata.TryGetProperty("Game", out JsonElement gameData)
                || !root.TryGetProperty("sorts", out JsonElement sorts)
                || sorts.ValueKind != JsonValueKind.Array)
                return result;
            foreach (JsonElement sort in sorts.EnumerateArray())
            {
                string topic = sort.TryGetProperty("topic", out JsonElement t) ? t.GetString() ?? "" : "";
                if (topic.Contains("Continue", StringComparison.OrdinalIgnoreCase) || topic.Contains("Favorite", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!sort.TryGetProperty("recommendationList", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (JsonElement item in list.EnumerateArray())
                {
                    if (!item.TryGetProperty("contentType", out JsonElement type) || type.GetString() != "Game")
                        continue;
                    if (!item.TryGetProperty("contentId", out JsonElement contentId))
                        continue;
                    if (gameData.TryGetProperty(contentId.ToString(), out JsonElement game) && RobloxGameSearch.ReadGame(game) is { } entry)
                        result.Add(DiscoverGameEntry.From(entry));
                }
            }
            return result;
        }

        private static long ReadLong(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out JsonElement value))
                return 0;
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : 0;
        }

        internal static async Task FillGamePricesAsync(List<DiscoverGameEntry> games, CancellationToken token)
        {
            if (games.Count == 0)
                return;
            Dictionary<long, long?> prices = await GameLiveData
                .FetchPricesAsync(games.Select(static game => game.UniverseId), token)
                .ConfigureAwait(false);
            if (prices.Count == 0 || token.IsCancellationRequested)
                return;
            List<long> paidIds = prices.Where(static pair => pair.Value is > 0).Select(static pair => pair.Key).ToList();
            Dictionary<long, bool> owned = paidIds.Count > 0
                ? await GameLiveData.FetchPurchasedAsync(paidIds, token).ConfigureAwait(false)
                : new Dictionary<long, bool>();
            if (token.IsCancellationRequested)
                return;
            void Apply()
            {
                foreach (DiscoverGameEntry game in games)
                {
                    if (prices.TryGetValue(game.UniverseId, out long? price))
                        game.Price = price;
                    if (owned.TryGetValue(game.UniverseId, out bool isOwned))
                        game.IsPurchased = isOwned;
                }
            }
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
                await dispatcher.InvokeAsync(Apply);
            else
                Apply();
        }

        internal static async Task FillGameIconsAsync(List<DiscoverGameEntry> games, CancellationToken token)
        {
            Dictionary<long, List<DiscoverGameEntry>> byId = games.GroupBy(game => game.UniverseId).ToDictionary(group => group.Key, group => group.ToList());
            List<long> ids = byId.Keys.ToList();
            for (int i = 0; i < ids.Count; i += 50)
            {
                string chunk = string.Join(",", ids.Skip(i).Take(50));
                RobloxApiResponse response = await RobloxCookie
                    .SendGetWithCookieAsync("https://thumbnails.roblox.com/v1/games/icons?universeIds=" + chunk + "&size=512x512&format=Png&isCircular=false", null, token)
                    .ConfigureAwait(false);
                if (response.StatusCode != 200 || response.Body == null)
                    continue;
                using JsonDocument doc = JsonDocument.Parse(response.Body);
                if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    string url = item.TryGetProperty("imageUrl", out JsonElement u) ? u.GetString() ?? "" : "";
                    if (url.Length == 0 || !byId.TryGetValue(ReadLong(item, "targetId"), out List<DiscoverGameEntry>? targets))
                        continue;
                    foreach (DiscoverGameEntry target in targets)
                        target.ThumbnailUrl = url;
                }
            }
        }

        internal static async Task FillDiscoverThumbnailsAsync(List<DiscoverGameEntry> games, CancellationToken token)
        {
            Dictionary<long, List<DiscoverGameEntry>> byId = games.GroupBy(game => game.UniverseId).ToDictionary(group => group.Key, group => group.ToList());
            List<long> ids = byId.Keys.ToList();
            for (int i = 0; i < ids.Count; i += 30)
            {
                string chunk = string.Join(",", ids.Skip(i).Take(30));
                RobloxApiResponse response = await RobloxCookie
                    .SendGetWithCookieAsync(
                        "https://thumbnails.roblox.com/v1/games/multiget/thumbnails?universeIds=" + chunk + "&countPerUniverse=1&defaults=true&size=768x432&format=Png&isCircular=false",
                        null,
                        token
                    )
                    .ConfigureAwait(false);
                if (response.StatusCode != 200 || response.Body == null)
                    continue;
                using JsonDocument doc = JsonDocument.Parse(response.Body);
                if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    long universeId = ReadLong(item, "universeId");
                    if (!byId.TryGetValue(universeId, out List<DiscoverGameEntry>? targets)
                        || !item.TryGetProperty("thumbnails", out JsonElement thumbs)
                        || thumbs.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (JsonElement thumb in thumbs.EnumerateArray())
                    {
                        string url = thumb.TryGetProperty("imageUrl", out JsonElement u) ? u.GetString() ?? "" : "";
                        if (url.Length == 0)
                            continue;
                        foreach (DiscoverGameEntry target in targets)
                            target.ThumbnailUrl = url;
                        break;
                    }
                }
            }
        }

        private void PlayDiscover(DiscoverGameEntry? game)
        {
            if (game == null)
                return;
            LaunchPlace(game.PlaceId);
        }
    }
}
