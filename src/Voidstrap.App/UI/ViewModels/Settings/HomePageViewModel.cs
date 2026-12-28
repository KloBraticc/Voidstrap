using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;
using Voidstrap.Models.APIs;
using Voidstrap.Models.Entities;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Pages
{
    public sealed class DatacenterOption
    {
        public string Key { get; init; } = "";
        public string Display { get; init; } = "";

        public override string ToString() => Display;
    }

    internal sealed class HistoryGameEntry : NotifyPropertyChangedViewModel
    {
        internal static bool RebuildingDatacenterOptions;

        private readonly ObservableCollection<DatacenterOption> _datacenterOptions;
        private DatacenterOption? _selectedDatacenter;
        private string _likePercent = "--";
        private string _playerCount = "--";
        private bool _isPurchased;

        private string _shownName = string.Empty;
        private string _shownCreator = string.Empty;
        private string? _shownThumbnail;
        private long? _shownPrice;
        private string _shownPriceBadge = string.Empty;
        private string _shownPriceTooltip = string.Empty;
        private Visibility _shownRobuxIcon = Visibility.Collapsed;
        private Visibility _shownPurchasedIcon = Visibility.Collapsed;
        private Visibility _shownPriceVisibility = Visibility.Collapsed;
        private string _shownPriceAmount = string.Empty;

        private readonly Action<HistoryGameEntry>? _favoriteChanged;

        public HistoryGameEntry(
            ActivityData data,
            ObservableCollection<DatacenterOption> datacenterOptions,
            Action<HistoryGameEntry>? favoriteChanged = null
        )
        {
            Data = data;
            _datacenterOptions = datacenterOptions;
            _favoriteChanged = favoriteChanged;
            _selectedDatacenter = FindSavedDatacenter();
            _shownName = Name;
            _shownCreator = CreatorName;
            _shownThumbnail = ThumbnailUrl;
            _shownPrice = Price;
            _shownPriceAmount = PriceAmountDisplay;
            _shownPriceBadge = PriceBadgeText;
            _shownPriceTooltip = PriceTooltip;
            _shownRobuxIcon = RobuxIconVisibility;
            _shownPurchasedIcon = PurchasedIconVisibility;
            _shownPriceVisibility = PriceVisibility;
        }

        public bool IsFavorite => Integrations.FavoriteGames.Contains(PlaceId);

        public string FavoriteTooltip => IsFavorite ? "Remove from favourites" : "Add to favourites, favourites stay at the top";

        public ICommand ToggleFavoriteCommand => new RelayCommand(ToggleFavorite);

        private void ToggleFavorite()
        {
            Integrations.FavoriteGames.Toggle(PlaceId);
            _favoriteChanged?.Invoke(this);
        }

        public void NotifyFavoriteChanged()
        {
            OnPropertyChanged(nameof(IsFavorite));
            OnPropertyChanged(nameof(FavoriteTooltip));
        }

        private DatacenterOption? FindSavedDatacenter()
        {
            string savedKey = "";
            try
            {
                var perGame = App.Settings.Prop.PerGamePreferredDatacenters;
                if (perGame != null && perGame.TryGetValue(Data.PlaceId, out var key))
                    savedKey = key ?? "";
            }
            catch { }

            return _datacenterOptions.FirstOrDefault(o => string.Equals(o.Key, savedKey, StringComparison.OrdinalIgnoreCase))
                ?? _datacenterOptions.FirstOrDefault();
        }

        public void ResolveDatacenter()
        {
            DatacenterOption? resolved = FindSavedDatacenter();
            if (ReferenceEquals(_selectedDatacenter, resolved))
                return;
            _selectedDatacenter = resolved;
            OnPropertyChanged(nameof(SelectedDatacenter));
        }

        public ActivityData Data { get; }

        public long PlaceId => Data.PlaceId;

        public long UniverseId => Data.UniverseId;

        public DateTime TimeJoined => Data.TimeJoined;

        public string Name => Data.UniverseDetails?.Data?.Name ?? (Data.PlaceId != 0 ? $"Place {Data.PlaceId}" : "Unknown");

        public string CreatorName
        {
            get
            {
                string? creator = Data.UniverseDetails?.Data?.Creator?.Name;
                return string.IsNullOrEmpty(creator) ? "" : $"by {creator}";
            }
        }

        public string? ThumbnailUrl => Data.UniverseDetails?.Thumbnail?.ImageUrl;

        public bool HasThumbnail => !string.IsNullOrEmpty(ThumbnailUrl);

        public long? Price => Data.UniverseDetails?.Data?.Price is long price && price > 0 ? price : null;

        public bool IsPurchased
        {
            get => _isPurchased;
            set
            {
                if (_isPurchased != value)
                {
                    _isPurchased = value;
                    _shownPriceBadge = PriceBadgeText;
                    _shownPriceTooltip = PriceTooltip;
                    _shownRobuxIcon = RobuxIconVisibility;
                    _shownPurchasedIcon = PurchasedIconVisibility;
                    OnPropertyChanged(nameof(IsPurchased));
                    OnPropertyChanged(nameof(PriceBadgeText));
                    OnPropertyChanged(nameof(RobuxIconVisibility));
                    OnPropertyChanged(nameof(PurchasedIconVisibility));
                    OnPropertyChanged(nameof(PriceTooltip));
                }
            }
        }

        public string PriceDisplay => GameLiveData.FormatRobux(Price);

        public string PriceAmountDisplay => GameLiveData.FormatRobuxAmount(Price);

        public string PriceBadgeText => IsPurchased ? Resources.Strings.Library_Store_Purchased : PriceAmountDisplay;

        public Visibility RobuxIconVisibility => Price.HasValue && !IsPurchased ? Visibility.Visible : Visibility.Collapsed;

        public Visibility PurchasedIconVisibility => Price.HasValue && IsPurchased ? Visibility.Visible : Visibility.Collapsed;

        public string PriceTooltip => Price.HasValue ? (IsPurchased ? $"{Resources.Strings.Library_Store_Purchased} ({PriceDisplay})" : PriceDisplay) : string.Empty;

        public Visibility PriceVisibility => Price.HasValue ? Visibility.Visible : Visibility.Collapsed;

        public string LikePercent
        {
            get => _likePercent;
            set
            {
                if (_likePercent == value)
                    return;
                _likePercent = value;
                OnPropertyChanged(nameof(LikePercent));
            }
        }

        public string PlayerCount
        {
            get => _playerCount;
            set
            {
                if (_playerCount == value)
                    return;
                _playerCount = value;
                OnPropertyChanged(nameof(PlayerCount));
            }
        }

        public ObservableCollection<DatacenterOption> DatacenterOptions => _datacenterOptions;

        public bool ExcludedFromMatchmaker => Voidstrap.Integrations.ServerMatchmaker.IsExcluded(PlaceId);

        public bool MatchmakerEnabledForGame => !ExcludedFromMatchmaker;

        public void RefreshMatchmaker()
        {
            OnPropertyChanged(nameof(ExcludedFromMatchmaker));
            OnPropertyChanged(nameof(MatchmakerEnabledForGame));
            OnPropertyChanged(nameof(DatacenterToolTip));
            OnPropertyChanged(nameof(SkipMatchmakerLabel));
            OnPropertyChanged(nameof(SkipMatchmakerIcon));
            OnPropertyChanged(nameof(SkipMatchmakerTooltip));
        }

        public string DatacenterToolTip =>
            ExcludedFromMatchmaker ? "The matchmaker is skipped for this game" : "Preferred server for rejoining this game";

        public string SkipMatchmakerLabel => ExcludedFromMatchmaker ? "Matchmaker skipped" : "Skip matchmaker";

        public Wpf.Ui.Common.SymbolRegular SkipMatchmakerIcon =>
            ExcludedFromMatchmaker ? Wpf.Ui.Common.SymbolRegular.CheckmarkCircle24 : Wpf.Ui.Common.SymbolRegular.ArrowRouting24;

        public string SkipMatchmakerTooltip =>
            ExcludedFromMatchmaker
                ? "Voidstrap joins this game normally. Click to let it pick servers again."
                : "For games that put you in their own server when you pick a map or a village. Click so Voidstrap joins normally and never moves you.";

        public ICommand ToggleSkipMatchmakerCommand => new RelayCommand(ToggleSkipMatchmaker);

        private void ToggleSkipMatchmaker()
        {
            Voidstrap.Integrations.ServerMatchmaker.SetExcluded(PlaceId, !ExcludedFromMatchmaker);
            RefreshMatchmaker();
        }

        public DatacenterOption? SelectedDatacenter
        {
            get => _selectedDatacenter;
            set
            {
                if (value == null || _selectedDatacenter == value || RebuildingDatacenterOptions)
                    return;
                _selectedDatacenter = value;
                OnPropertyChanged(nameof(SelectedDatacenter));

                try
                {
                    var perGame = App.Settings.Prop.PerGamePreferredDatacenters ??= new Dictionary<long, string>();
                    string key = value?.Key ?? "";

                    if (string.IsNullOrEmpty(key))
                        perGame.Remove(PlaceId);
                    else
                        perGame[PlaceId] = key;

                    App.Settings.SaveDeferred();
                }
                catch { }
            }
        }

        public void RefreshDetails()
        {
            string name = Name;
            if (_shownName != name)
            {
                _shownName = name;
                OnPropertyChanged(nameof(Name));
            }
            string creator = CreatorName;
            if (_shownCreator != creator)
            {
                _shownCreator = creator;
                OnPropertyChanged(nameof(CreatorName));
            }
            string? thumbnail = ThumbnailUrl;
            if (_shownThumbnail != thumbnail)
            {
                _shownThumbnail = thumbnail;
                OnPropertyChanged(nameof(ThumbnailUrl));
                OnPropertyChanged(nameof(HasThumbnail));
            }
            long? price = Price;
            if (_shownPrice != price)
            {
                _shownPrice = price;
                OnPropertyChanged(nameof(Price));
                OnPropertyChanged(nameof(PriceDisplay));
                OnPropertyChanged(nameof(PriceVisibility));
            }
            string priceAmount = PriceAmountDisplay;
            if (_shownPriceAmount != priceAmount)
            {
                _shownPriceAmount = priceAmount;
                OnPropertyChanged(nameof(PriceAmountDisplay));
            }
            string priceBadge = PriceBadgeText;
            if (_shownPriceBadge != priceBadge)
            {
                _shownPriceBadge = priceBadge;
                OnPropertyChanged(nameof(PriceBadgeText));
            }
            string priceTooltip = PriceTooltip;
            if (_shownPriceTooltip != priceTooltip)
            {
                _shownPriceTooltip = priceTooltip;
                OnPropertyChanged(nameof(PriceTooltip));
            }
            Visibility robuxIcon = RobuxIconVisibility;
            if (_shownRobuxIcon != robuxIcon)
            {
                _shownRobuxIcon = robuxIcon;
                OnPropertyChanged(nameof(RobuxIconVisibility));
            }
            Visibility purchasedIcon = PurchasedIconVisibility;
            if (_shownPurchasedIcon != purchasedIcon)
            {
                _shownPurchasedIcon = purchasedIcon;
                OnPropertyChanged(nameof(PurchasedIconVisibility));
            }
            Visibility priceVisibility = PriceVisibility;
            if (_shownPriceVisibility != priceVisibility)
            {
                _shownPriceVisibility = priceVisibility;
                OnPropertyChanged(nameof(PriceVisibility));
            }
        }
    }

    internal sealed class NewsCardEntry
    {
        public long Id { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
        public string Tag { get; init; } = string.Empty;
        public string? ImageUrl { get; init; }
        public DateTime Created { get; init; }
        public string Blurb { get; init; } = string.Empty;
        public bool IsRiShadeRelease { get; init; }

        public Visibility DateVisibility => IsRiShadeRelease ? Visibility.Collapsed : Visibility.Visible;

        public Visibility BlurbVisibility => string.IsNullOrEmpty(Blurb) ? Visibility.Collapsed : Visibility.Visible;

        public bool HasImage => !string.IsNullOrEmpty(ImageUrl);

        public Visibility TagVisibility => string.IsNullOrEmpty(Tag) ? Visibility.Collapsed : Visibility.Visible;

        public string CardTitle
        {
            get
            {
                string value = Title.Trim();
                if (value.Length <= 44)
                    return value;
                int cut = value.LastIndexOf(' ', 43);
                if (cut < 24)
                    cut = 43;
                return value[..cut].TrimEnd(' ', ',', ':', ';');
            }
        }

        public string DateLabel
        {
            get
            {
                if (Created == DateTime.MinValue)
                    return "roblox announcement";
                DateTime local = Created.ToLocalTime();
                double days = Math.Floor((DateTime.Now.Date - local.Date).TotalDays);
                if (days <= 0)
                    return "today";
                if (days == 1)
                    return "yesterday";
                if (days < 7)
                    return $"{days:0} days ago";
                return local.ToString("MMMM d, yyyy").ToLowerInvariant();
            }
        }
    }

    internal sealed class CatalogItemEntry
    {
        public long Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Creator { get; init; } = string.Empty;
        public string TypeName { get; init; } = string.Empty;
        public bool Limited { get; init; }
        public string? ImageUrl { get; init; }
        public bool HasImage => !string.IsNullOrEmpty(ImageUrl);

        public int? Price { get; init; }

        public string PriceDisplay
        {
            get
            {
                if (Price is null or <= 0)
                    return "Free";
                return $"R$ {Price:N0}";
            }
        }

        public string CatalogUrl => "https://www.roblox.com/catalog/" + Id;
    }

    internal sealed partial class HomePageViewModel : NotifyPropertyChangedViewModel
    {
        private static readonly string _historyFilePath = Paths.ServerHistory;
        private const int MaxHistoryEntries = 50;
        private const int FirstPaintHistoryCards = 9;
        private const int HistoryCardBatch = 9;
        private int _historyGeneration;
        private int _loading;
        private static int _activeLoads;
        private int _reloadPending;

        private readonly ObservableCollection<HistoryGameEntry> _gameHistory = new();
        private GenericTriState _loadState = GenericTriState.Unknown;
        private string _error = string.Empty;
        private readonly ObservableCollection<CatalogItemEntry> _newCatalogItems = new();
        private GenericTriState _catalogLoadState = GenericTriState.Unknown;
        private string _catalogError = string.Empty;
        private static List<CatalogItemEntry>? _cachedCatalog;
        private List<CatalogItemEntry>? _appliedCatalog;
        private readonly ObservableCollection<NewsCardEntry> _latestNews = new();
        private static List<NewsCardEntry>? _cachedNews;
        private List<NewsCardEntry>? _appliedNews;

        public ObservableCollection<DatacenterOption> DatacenterOptions { get; } = new();

        public ObservableCollection<HistoryGameEntry> GameHistory => _gameHistory;

        public void RefreshFavorites(long placeId)
        {
            foreach (HistoryGameEntry entry in _gameHistory)
            {
                if (entry.PlaceId == placeId)
                    entry.NotifyFavoriteChanged();
            }
            if (FeaturedGame?.PlaceId == placeId)
                FeaturedGame.IsFavorite = Integrations.FavoriteGames.Contains(placeId);
            foreach (DiscoverGameEntry game in Recommended)
            {
                if (game.PlaceId == placeId)
                    game.IsFavorite = Integrations.FavoriteGames.Contains(placeId);
            }
        }

        public bool IsEmpty => _gameHistory.Count == 0;

        public bool IsFilteredEmpty => _gameHistory.Count > 0 && !FilteredHistory.Cast<object>().Any();

        private ICollectionView? _filteredHistory;
        public ICollectionView FilteredHistory
        {
            get
            {
                if (_filteredHistory is null)
                {
                    _filteredHistory = CollectionViewSource.GetDefaultView(_gameHistory);
                    _filteredHistory.SortDescriptions.Add(
                        new SortDescription(nameof(HistoryGameEntry.IsFavorite), ListSortDirection.Descending)
                    );
                    _filteredHistory.SortDescriptions.Add(
                        new SortDescription(nameof(HistoryGameEntry.TimeJoined), ListSortDirection.Descending)
                    );
                    _filteredHistory.Filter = obj =>
                    {
                        if (string.IsNullOrWhiteSpace(_searchText))
                            return true;
                        if (obj is not HistoryGameEntry entry)
                            return false;
                        string q = _searchText.Trim();
                        return entry.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || entry.CreatorName.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || entry.PlaceId.ToString().Contains(q, StringComparison.OrdinalIgnoreCase);
                    };
                }
                return _filteredHistory;
            }
        }

        private void OnFavoriteChanged(HistoryGameEntry entry)
        {
            try
            {
                FilteredHistory.Refresh();
            }
            catch { }
        }

        public ObservableCollection<DatacenterOption> GlobalDatacenterOptions { get; } = new();

        public void RefreshMatchmakerState()
        {
            OnPropertyChanged(nameof(GlobalDatacenterToolTip));
            OnPropertyChanged(nameof(GlobalDatacenter));
            foreach (HistoryGameEntry entry in _gameHistory)
            {
                entry.ResolveDatacenter();
                entry.RefreshMatchmaker();
            }
        }

        public string GlobalDatacenterToolTip => "The server every game joins unless you pick a different one on its card";

        public DatacenterOption? GlobalDatacenter
        {
            get
            {
                string key = App.Settings.Prop.VoidstrapMatchmakerPreferredDatacenter ?? "";
                return GlobalDatacenterOptions.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))
                    ?? GlobalDatacenterOptions.FirstOrDefault();
            }
            set
            {
                if (value == null || HistoryGameEntry.RebuildingDatacenterOptions)
                    return;
                if (
                    string.Equals(
                        App.Settings.Prop.VoidstrapMatchmakerPreferredDatacenter ?? "",
                        value.Key,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    return;
                App.Settings.Prop.VoidstrapMatchmakerPreferredDatacenter = value.Key;
                App.Settings.SaveDeferred();
                OnPropertyChanged(nameof(GlobalDatacenter));
            }
        }

        public ICommand UseGlobalForAllCommand => new RelayCommand(UseGlobalForAll);

        private void UseGlobalForAll()
        {
            if (App.Settings.Prop.PerGamePreferredDatacenters is { Count: > 0 } perGame)
            {
                perGame.Clear();
                App.Settings.SaveDeferred();
            }
            foreach (HistoryGameEntry entry in _gameHistory)
                entry.ResolveDatacenter();
        }

        private string _searchText = "";
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value)
                    return;
                _searchText = value ?? "";
                OnPropertyChanged(nameof(SearchText));
                try
                {
                    FilteredHistory.Refresh();
                }
                catch { }
                OnPropertyChanged(nameof(IsFilteredEmpty));
            }
        }

        public GenericTriState LoadState
        {
            get => _loadState;
            private set
            {
                _loadState = value;
                OnPropertyChanged(nameof(LoadState));
            }
        }

        public string Error
        {
            get => _error;
            private set
            {
                _error = value;
                OnPropertyChanged(nameof(Error));
            }
        }

        public ObservableCollection<CatalogItemEntry> NewCatalogItems => _newCatalogItems;

        public ObservableCollection<NewsCardEntry> LatestNews => _latestNews;

        public bool HasLatestNews => _latestNews.Count > 0;

        public NewsCardEntry RiShadeRelease =>
            new()
            {
                Title = Voidstrap.Resources.Strings.Ui_Home_RiShadeRelease_Title,
                Blurb = Voidstrap.Resources.Strings.Ui_Home_RiShadeRelease_Blurb,
                Tag = Voidstrap.Resources.Strings.Ui_Home_RiShadeRelease_Tag,
                IsRiShadeRelease = true,
                ImageUrl = "pack://application:,,,/Resources/RiShadeV2Banner.jpg",
                Created = new DateTime(2026, 10, 21, 12, 0, 0, DateTimeKind.Utc),
            };

        public string NewsHeaderCount
        {
            get
            {
                int recent = _latestNews.Count(entry =>
                    entry.Created != DateTime.MinValue && DateTime.UtcNow - entry.Created < TimeSpan.FromDays(7)
                );
                return recent > 0 ? $"({recent} new)" : string.Empty;
            }
        }

        public bool HasCatalogItems => _newCatalogItems.Count > 0;

        public bool IsCatalogLoading => _catalogLoadState == GenericTriState.Unknown;

        public bool IsCatalogEmpty => _catalogLoadState != GenericTriState.Unknown && _newCatalogItems.Count == 0;

        public string CatalogError
        {
            get => _catalogError;
            private set
            {
                _catalogError = value;
                OnPropertyChanged(nameof(CatalogError));
            }
        }

        public ICommand RefreshCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand LaunchCommand { get; }
        public ICommand CopyLinkCommand { get; }
        public ICommand OpenCatalogItemCommand { get; }
        public ICommand OpenNewsCardCommand { get; }

        public HomePageViewModel()
        {
            EnsureDiscoverCacheLoaded();
            RestoreDiscover();
            RefreshCommand = new AsyncRelayCommand(() => LoadAsync(force: true));
            ClearCommand = new RelayCommand(ClearHistory);
            LaunchCommand = new RelayCommand<HistoryGameEntry>(LaunchGame);
            CopyLinkCommand = new RelayCommand<HistoryGameEntry>(CopyDeeplink);
            OpenCatalogItemCommand = new RelayCommand<CatalogItemEntry>(OpenCatalogItem);
            OpenNewsCardCommand = new RelayCommand<NewsCardEntry>(OpenNewsCard);
            OpenStudioProjectCommand = new RelayCommand<StudioProject>(p =>
            {
                if (p != null)
                    StudioProjects.Open(p);
            });
            ToggleStudioFavoriteCommand = new RelayCommand<StudioProject>(ToggleStudioFavorite);
            LaunchStudioCommand = new RelayCommand(StudioProjects.LaunchStudio);
            RefreshStudioCommand = new AsyncRelayCommand(LoadStudioAsync);
        }

        private bool _isStudioTab;
        private bool _studioLoaded;
        private bool _isStudioLoading;
        private string _studioStatus = string.Empty;

        public ObservableCollection<StudioProject> StudioFavorites { get; } = new();
        public ObservableCollection<StudioProject> StudioRecent { get; } = new();
        public ObservableCollection<StudioProject> StudioOwned { get; } = new();
        public ObservableCollection<StudioProject> StudioLocalFiles { get; } = new();
        public ObservableCollection<StudioProject> StudioTemplates { get; } = new();

        public ICommand OpenStudioProjectCommand { get; }
        public ICommand ToggleStudioFavoriteCommand { get; }
        public ICommand LaunchStudioCommand { get; }
        public ICommand RefreshStudioCommand { get; }

        private int _studioColumns = 5;

        public int StudioColumns
        {
            get => _studioColumns;
            set
            {
                if (_studioColumns == value)
                    return;
                _studioColumns = value;
                OnPropertyChanged(nameof(StudioColumns));
            }
        }

        public bool IsStudioTab
        {
            get => _isStudioTab;
            set
            {
                if (_isStudioTab == value)
                    return;
                _isStudioTab = value;
                OnPropertyChanged(nameof(IsStudioTab));
                OnPropertyChanged(nameof(RobloxTabVisibility));
                OnPropertyChanged(nameof(StudioTabVisibility));
                if (value && !_studioLoaded)
                    _ = LoadStudioAsync();
            }
        }

        public Visibility RobloxTabVisibility => _isStudioTab ? Visibility.Collapsed : Visibility.Visible;
        public Visibility StudioTabVisibility => _isStudioTab ? Visibility.Visible : Visibility.Collapsed;

        private bool _isLayoutEditMode;

        public bool IsLayoutEditMode
        {
            get => _isLayoutEditMode;
            set
            {
                if (_isLayoutEditMode == value)
                    return;
                _isLayoutEditMode = value;
                OnPropertyChanged(nameof(IsLayoutEditMode));
            }
        }

        public bool IsStudioLoading
        {
            get => _isStudioLoading;
            private set
            {
                _isStudioLoading = value;
                OnPropertyChanged(nameof(IsStudioLoading));
            }
        }

        public string StudioStatus
        {
            get => _studioStatus;
            private set
            {
                _studioStatus = value;
                OnPropertyChanged(nameof(StudioStatus));
            }
        }

        public Visibility StudioFavoritesVisibility => StudioFavorites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StudioRecentVisibility => StudioRecent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StudioOwnedVisibility => StudioOwned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StudioLocalFilesVisibility => StudioLocalFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StudioTemplatesVisibility => StudioTemplates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private async Task LoadStudioAsync()
        {
            if (IsStudioLoading)
                return;
            _studioLoaded = true;
            IsStudioLoading = true;
            StudioStatus = "Loading your Studio experiences...";
            try
            {
                var recentTask = StudioProjects.GetRecentAsync(CancellationToken.None);
                var ownedTask = StudioProjects.GetOwnedAsync(CancellationToken.None);
                var templatesTask = StudioProjects.GetTemplatesAsync(CancellationToken.None);
                var localTask = Task.Run(StudioProjects.GetLocalFiles);
                await Task.WhenAll(recentTask, ownedTask, templatesTask, localTask).ConfigureAwait(true);

                Fill(StudioRecent, recentTask.Result);
                Fill(StudioOwned, ownedTask.Result);
                Fill(StudioLocalFiles, localTask.Result);
                Fill(StudioTemplates, templatesTask.Result);
                RebuildStudioFavorites();

                StudioStatus =
                    StudioRecent.Count == 0 && StudioOwned.Count == 0 && !RobloxCookie.Exists
                        ? "Sign in to Roblox to see your experiences here."
                        : string.Empty;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::LoadStudioAsync", ex);
                StudioStatus = "Could not load your Studio experiences.";
            }
            finally
            {
                IsStudioLoading = false;
                OnPropertyChanged(nameof(StudioRecentVisibility));
                OnPropertyChanged(nameof(StudioOwnedVisibility));
                OnPropertyChanged(nameof(StudioLocalFilesVisibility));
                OnPropertyChanged(nameof(StudioTemplatesVisibility));
            }

            static void Fill(ObservableCollection<StudioProject> target, List<StudioProject> source)
            {
                target.Clear();
                foreach (StudioProject p in source)
                    target.Add(p);
            }
        }

        private void ToggleStudioFavorite(StudioProject? project)
        {
            if (project == null || project.UniverseId <= 0)
                return;
            List<long> favorites = App.Settings.Prop.FavoriteStudioUniverseIds ??= new List<long>();
            if (!favorites.Remove(project.UniverseId))
                favorites.Add(project.UniverseId);
            App.Settings.SaveDeferred();
            RebuildStudioFavorites();
        }

        private void RebuildStudioFavorites()
        {
            HashSet<long> favorites = new(App.Settings.Prop.FavoriteStudioUniverseIds ?? new List<long>());
            List<StudioProject> picked = new();
            HashSet<long> seen = new();
            foreach (StudioProject project in StudioRecent.Concat(StudioOwned))
            {
                project.IsFavorite = favorites.Contains(project.UniverseId);
                if (project.IsFavorite && seen.Add(project.UniverseId))
                    picked.Add(project);
            }
            StudioFavorites.Clear();
            foreach (StudioProject project in picked)
                StudioFavorites.Add(project);
            OnPropertyChanged(nameof(StudioFavoritesVisibility));
        }

        private void RebuildGlobalDatacenterOptions(List<DatacenterOption> built)
        {
            List<DatacenterOption> global =
            [
                new DatacenterOption { Key = "", Display = "Closest server (Auto)" },
                .. built.Where(o => o.Key.Length > 0),
            ];
            string saved = (App.Settings.Prop.VoidstrapMatchmakerPreferredDatacenter ?? "").Trim();
            if (saved.Length > 0 && !global.Any(o => string.Equals(o.Key, saved, StringComparison.OrdinalIgnoreCase)))
                global.Add(new DatacenterOption { Key = saved, Display = saved.Replace("|", ", ") });
            if (GlobalDatacenterOptions.Select(o => o.Key).SequenceEqual(global.Select(o => o.Key), StringComparer.OrdinalIgnoreCase))
                return;
            HistoryGameEntry.RebuildingDatacenterOptions = true;
            try
            {
                GlobalDatacenterOptions.Clear();
                foreach (DatacenterOption option in global)
                    GlobalDatacenterOptions.Add(option);
            }
            finally
            {
                HistoryGameEntry.RebuildingDatacenterOptions = false;
            }
            OnPropertyChanged(nameof(GlobalDatacenter));
            OnPropertyChanged(nameof(GlobalDatacenterToolTip));
        }

        private async Task LoadDatacenterOptionsAsync()
        {
            try
            {
                var built = await Task.Run(() =>
                {
                    var list = new List<DatacenterOption>
                    {
                        new DatacenterOption { Key = "", Display = "Same as every game" },
                    };

                    var bestByKey = new Dictionary<string, LearnedServerEntry>(StringComparer.OrdinalIgnoreCase);
                    IEnumerable<LearnedServerEntry> learned = ServerFetchStore.AllEntries();
                    IEnumerable<LearnedServerEntry> seeds = RobloxDatacenterMap
                        .AllSeedEntries()
                        .Select(seed => new LearnedServerEntry
                        {
                            Cidr = seed.Cidr,
                            City = seed.City,
                            Region = seed.Region,
                            Country = seed.Country,
                            Lat = seed.Lat,
                            Lon = seed.Lon,
                        });
                    foreach (var entry in learned.Concat(seeds))
                    {
                        if (string.IsNullOrWhiteSpace(entry.City))
                            continue;
                        if (entry.Lat == 0 && entry.Lon == 0)
                            continue;
                        string key = VoidstrapMatchmaker.BlockKey(entry.City, entry.Country);
                        if (!bestByKey.TryGetValue(key, out var existing) || entry.SeenCount > existing.SeenCount)
                            bestByKey[key] = entry;
                    }

                    foreach (
                        var e in bestByKey
                            .Values.OrderBy(x => x.Country, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(x => x.City, StringComparer.OrdinalIgnoreCase)
                    )
                    {
                        list.Add(new DatacenterOption { Key = $"{e.City}|{e.Country}", Display = $"{e.City}, {e.Country}" });
                    }
                    return list;
                });

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    RebuildGlobalDatacenterOptions(built);
                    if (DatacenterOptions.Select(o => o.Key).SequenceEqual(built.Select(o => o.Key), StringComparer.OrdinalIgnoreCase))
                        return;
                    HistoryGameEntry.RebuildingDatacenterOptions = true;
                    try
                    {
                        DatacenterOptions.Clear();
                        foreach (var o in built)
                            DatacenterOptions.Add(o);
                    }
                    finally
                    {
                        HistoryGameEntry.RebuildingDatacenterOptions = false;
                    }
                    foreach (var entry in _gameHistory)
                        entry.ResolveDatacenter();
                });
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::LoadDatacenterOptions", ex);
            }
        }

        private static DateTime _lastNetworkLoadUtc = DateTime.MinValue;

        private static Dictionary<long, string>? _cachedLikes;

        private static readonly object LikesLock = new();

        private static readonly TimeSpan NetworkLoadFreshWindow = TimeSpan.FromSeconds(90.0);

        internal static bool HasRecentNetworkData =>
            Volatile.Read(ref _activeLoads) > 0
            || (
                _lastNetworkLoadUtc != DateTime.MinValue
                && DateTime.UtcNow - _lastNetworkLoadUtc < NetworkLoadFreshWindow
            );

        public Task LoadAsync() => LoadAsync(force: false);

        public async Task LoadAsync(bool force)
        {
            const string LOG_IDENT = "HomePageViewModel::Load";
            if (Interlocked.CompareExchange(ref _loading, 1, 0) != 0)
            {
                if (force)
                    Interlocked.Exchange(ref _reloadPending, 1);
                return;
            }
            long started = Environment.TickCount64;
            Interlocked.Increment(ref _activeLoads);
            try
            {
                Error = string.Empty;

                List<ActivityData> entries;
                try
                {
                    entries = await RenderHistoryFromDiskAsync();
                    LoadState = GenericTriState.Successful;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("HomePageViewModel::LoadAsync", ex);
                    Error = $"Failed to load history: {ex.Message}";
                    LoadState = GenericTriState.Failed;
                    entries = new List<ActivityData>();
                }

                ApplyCachedHistoryDetails();
                ApplyCachedCatalog();
                ApplyCachedNews();
                PrefetchVisibleThumbnails();

                bool fresh =
                    !force && _lastNetworkLoadUtc != DateTime.MinValue && DateTime.UtcNow - _lastNetworkLoadUtc < NetworkLoadFreshWindow;

                App.Logger.WriteLine(
                    LOG_IDENT,
                    "Cached homepage content shown in "
                        + (Environment.TickCount64 - started)
                        + " ms for "
                        + entries.Count
                        + " history entries"
                );

                if (fresh)
                {
                    await SafeAsync(LoadDatacenterOptionsAsync, "Datacenters").ConfigureAwait(true);
                    return;
                }

                await Application.Current.Dispatcher.InvokeAsync(
                    () => { },
                    System.Windows.Threading.DispatcherPriority.Background
                );

                Task discoverTask = SafeAsync(LoadDiscoverAsync, "Discover");
                Task datacenterTask = SafeAsync(LoadDatacenterOptionsAsync, "Datacenters");
                Task enrichTask = SafeAsync(() => EnrichHistoryAsync(entries), "Enrich");

                await enrichTask.ConfigureAwait(true);
                _lastNetworkLoadUtc = DateTime.UtcNow;
                await Task.WhenAll(datacenterTask, discoverTask).ConfigureAwait(true);
            }
            finally
            {
                Volatile.Write(ref _loading, 0);
                Interlocked.Decrement(ref _activeLoads);
                if (Interlocked.Exchange(ref _reloadPending, 0) != 0)
                    _ = LoadAsync(true);
            }
        }

        private void ApplyCachedHistoryDetails()
        {
            Dictionary<long, string>? likes = _cachedLikes;
            foreach (var entry in _gameHistory)
            {
                if (entry.Data.UniverseDetails == null)
                {
                    entry.Data.UniverseDetails = UniverseDetails.LoadFromCache(entry.UniverseId);
                    if (entry.Data.UniverseDetails != null)
                        entry.RefreshDetails();
                }
                if (likes != null && likes.TryGetValue(entry.UniverseId, out var like))
                    entry.LikePercent = like;
                long playing = entry.Data.UniverseDetails?.Data?.Playing ?? 0;
                if (playing > 0)
                    entry.PlayerCount = FormatCount(playing);
                if (entry.Price.HasValue && GameLiveData.TryGetPurchased(entry.UniverseId, out bool cachedOwned))
                    entry.IsPurchased = cachedOwned;
            }
        }

        private static async Task SafeAsync(Func<Task> work, string stage)
        {
            const string LOG_IDENT = "HomePageViewModel::Load";
            long started = Environment.TickCount64;
            try
            {
                await work().ConfigureAwait(false);
                App.Logger.WriteLine(
                    LOG_IDENT,
                    stage + " stage finished in " + (Environment.TickCount64 - started) + " ms"
                );
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, stage + " stage failed: " + ex.Message);
            }
        }

        private string _renderedHistoryStamp = "";

        private List<ActivityData> _renderedHistory = new List<ActivityData>();

        private string HistoryStamp()
        {
            try
            {
                FileInfo info = new FileInfo(_historyFilePath);
                return info.Exists ? info.Length + "|" + info.LastWriteTimeUtc.Ticks : "missing";
            }
            catch
            {
                return "";
            }
        }

        private async Task<List<ActivityData>> RenderHistoryFromDiskAsync()
        {
            string stamp = HistoryStamp();
            if (stamp.Length > 0 && stamp == _renderedHistoryStamp && _gameHistory.Count == _renderedHistory.Count)
                return _renderedHistory.ToList();
            var entries = await Task.Run(() => ReadFromFile());

            System.Windows.Threading.Dispatcher dispatcher = Application.Current.Dispatcher;
            int generation = await dispatcher.InvokeAsync(() =>
            {
                int current = ++_historyGeneration;
                _gameHistory.Clear();
                foreach (var entry in entries.Take(FirstPaintHistoryCards))
                    _gameHistory.Add(new HistoryGameEntry(entry, DatacenterOptions, OnFavoriteChanged));

                NotifyCollectionsChanged();
                return current;
            });
            for (int start = FirstPaintHistoryCards; start < entries.Count; start += HistoryCardBatch)
            {
                int batchStart = start;
                bool current = await dispatcher.InvokeAsync(
                    () =>
                    {
                        if (generation != _historyGeneration)
                            return false;
                        foreach (var entry in entries.Skip(batchStart).Take(HistoryCardBatch))
                            _gameHistory.Add(new HistoryGameEntry(entry, DatacenterOptions, OnFavoriteChanged));
                        return true;
                    },
                    System.Windows.Threading.DispatcherPriority.Background
                );
                if (!current)
                    return entries.ToList();
            }
            if (entries.Count > FirstPaintHistoryCards)
            {
                bool current = await dispatcher.InvokeAsync(
                    () =>
                    {
                        if (generation != _historyGeneration)
                            return false;
                        NotifyCollectionsChanged();
                        return true;
                    },
                    System.Windows.Threading.DispatcherPriority.Background
                );
                if (!current)
                    return entries.ToList();
            }
            _renderedHistoryStamp = stamp;
            _renderedHistory = entries;

            return entries.ToList();
        }

        private async Task EnrichHistoryAsync(List<ActivityData> entries)
        {
            try
            {
                await UniverseDetails.FetchForEntriesAsync(entries);

                List<long> paidIds = new();
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var entry in _gameHistory)
                    {
                        if (entry.Data.UniverseDetails == null)
                            entry.Data.UniverseDetails = UniverseDetails.LoadFromCache(entry.UniverseId);
                        entry.RefreshDetails();
                        if (entry.Price.HasValue)
                            paidIds.Add(entry.UniverseId);
                    }

                    NotifyCollectionsChanged();
                });

                if (paidIds.Count > 0)
                {
                    Dictionary<long, bool> owned = await GameLiveData.FetchPurchasedAsync(paidIds, CancellationToken.None).ConfigureAwait(false);
                    if (owned.Count > 0)
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            foreach (var entry in _gameHistory)
                            {
                                if (owned.TryGetValue(entry.UniverseId, out bool isOwned))
                                    entry.IsPurchased = isOwned;
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::FetchForEntries", ex);
            }

            await FetchVotesAndPlayingAsync();
        }

        private void PrefetchVisibleThumbnails()
        {
            try
            {
                PrefetchEntries(_gameHistory.Take(FirstPaintHistoryCards).Select(entry => entry.Data).ToList());
                if (!string.IsNullOrEmpty(FeaturedGame?.ThumbnailUrl))
                    DynamicRenderSystem.Prefetch(FeaturedGame!.ThumbnailUrl!, 1024);
                foreach (DiscoverGameEntry game in Recommended)
                {
                    if (!string.IsNullOrEmpty(game.ThumbnailUrl))
                        DynamicRenderSystem.Prefetch(game.ThumbnailUrl!, 512);
                }
            }
            catch { }
        }

        internal static void PrefetchEntries(IReadOnlyList<ActivityData> entries)
        {
            int queued = 0;
            foreach (ActivityData entry in entries)
            {
                if (queued >= 12)
                    break;
                string? url = entry.UniverseDetails?.Thumbnail?.ImageUrl;
                if (string.IsNullOrEmpty(url))
                    continue;
                DynamicRenderSystem.Prefetch(url, 512);
                queued++;
            }
        }

        private void NotifyCollectionsChanged()
        {
            OnPropertyChanged(nameof(GameHistory));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsFilteredEmpty));
            try
            {
                FilteredHistory.Refresh();
            }
            catch { }
        }

        private async Task FetchVotesAndPlayingAsync()
        {
            List<HistoryGameEntry> snapshot;
            try
            {
                snapshot = Application.Current.Dispatcher.Invoke(() => _gameHistory.ToList());
            }
            catch
            {
                return;
            }

            var ids = snapshot.Where(x => x.UniverseId != 0).Select(x => x.UniverseId).Distinct().ToList();

            if (ids.Count == 0)
                return;

            Dictionary<long, string> likeById = await FetchLikesAsync(ids, CancellationToken.None).ConfigureAwait(false);

            if (likeById.Count > 0)
                MergeCachedLikes(likeById);
            try
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var entry in _gameHistory)
                    {
                        if (likeById.TryGetValue(entry.UniverseId, out var like))
                            entry.LikePercent = like;

                        long playing = entry.Data.UniverseDetails?.Data?.Playing ?? 0;
                        entry.PlayerCount = playing > 0 ? FormatCount(playing) : "--";
                    }
                });
            }
            catch { }
        }

        internal static async Task<Dictionary<long, string>> FetchLikesAsync(IReadOnlyCollection<long> ids, CancellationToken token)
        {
            Dictionary<long, string> likes = new();
            if (ids.Count == 0)
                return likes;
            try
            {
                string url = $"https://games.roblox.com/v1/games/votes?universeIds={string.Join(",", ids)}";
                string json = await Voidstrap.Utility.Http.GetString(url, token).ConfigureAwait(false);

                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in data.EnumerateArray())
                    {
                        if (!el.TryGetProperty("id", out var idEl))
                            continue;
                        long id = idEl.GetInt64();
                        long up = el.TryGetProperty("upVotes", out var upEl) ? upEl.GetInt64() : 0;
                        long down = el.TryGetProperty("downVotes", out var downEl) ? downEl.GetInt64() : 0;
                        long total = up + down;
                        likes[id] = total > 0 ? $"{Math.Round(up * 100.0 / total):0}%" : "--";
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::FetchLikes", ex);
            }
            return likes;
        }

        internal static void MergeCachedLikes(Dictionary<long, string> likes)
        {
            lock (LikesLock)
            {
                Dictionary<long, string> merged =
                    _cachedLikes != null ? new Dictionary<long, string>(_cachedLikes) : new Dictionary<long, string>();
                foreach (var pair in likes)
                    merged[pair.Key] = pair.Value;
                _cachedLikes = merged;
            }
        }

        internal static string FormatCount(long count)
        {
            if (count >= 1_000_000)
                return $"{count / 1_000_000.0:0.#}M";
            if (count >= 1_000)
                return $"{count / 1_000.0:0.#}K";
            return count.ToString();
        }

        internal static List<ActivityData> ReadFromFile()
        {
            try
            {
                if (!File.Exists(_historyFilePath))
                {
                    App.Logger.WriteLine("HomePageViewModel::ReadFromFile", "File does not exist");
                    return new List<ActivityData>();
                }

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

                var data = JsonFile.Deserialize<List<ActivityData>>(_historyFilePath, options, 16777216);
                var entries = (data ?? new List<ActivityData>())
                    .Where(HistoryPersister.IsWithinDesktopRetention)
                    .OrderByDescending(x => x.TimeJoined)
                    .GroupBy(x => x.UniverseId != 0 ? x.UniverseId : -Math.Abs(x.PlaceId))
                    .Select(g => g.First())
                    .Take(MaxHistoryEntries)
                    .ToList();

                foreach (var entry in entries)
                    entry.ComputeDisplayTimes();

                return entries;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::ReadFromFile", ex);
                return new List<ActivityData>();
            }
        }

        private void ApplyCachedNews()
        {
            List<NewsCardEntry>? news = _cachedNews;
            if (news == null || ReferenceEquals(news, _appliedNews))
                return;
            _appliedNews = news;
            PublishNews(news);
        }

        private async Task FetchRobloxNewsAsync()
        {
            try
            {
                if (_cachedNews == null)
                {
                    List<NewsCardEntry> saved = ToNewsCards(
                        await RobloxNews.GetLatestSavedAsync(2, CancellationToken.None).ConfigureAwait(false)
                    );
                    if (saved.Count > 0 && _cachedNews == null)
                    {
                        _cachedNews = saved;
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            _appliedNews = saved;
                            PublishNews(saved);
                        });
                    }
                }
                List<NewsCardEntry> items = ToNewsCards(await RobloxNews.GetLatestAsync(2, CancellationToken.None).ConfigureAwait(false));
                if (items.Count == 0)
                    return;
                if (_cachedNews != null && _cachedNews.Select(card => card.Id).SequenceEqual(items.Select(card => card.Id)))
                    return;
                _cachedNews = items;
                Application.Current.Dispatcher.Invoke(() =>
                {
                    _appliedNews = items;
                    PublishNews(items);
                });
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::FetchRobloxNews", ex);
            }
        }

        private static List<NewsCardEntry> ToNewsCards(List<RobloxNews.NewsPost> source)
        {
            return source
                .Select(post => new NewsCardEntry
                {
                    Id = post.Id,
                    Title = post.Title,
                    Summary = post.Summary,
                    Url = post.Url,
                    Tag = post.Tag,
                    ImageUrl = string.IsNullOrEmpty(post.ImageUrl) ? null : RobloxNews.Image(post.ImageUrl, 760),
                    Created = post.Created,
                })
                .ToList();
        }

        private void PublishNews(List<NewsCardEntry> items)
        {
            _latestNews.Clear();
            foreach (NewsCardEntry item in items)
                _latestNews.Add(item);
            OnPropertyChanged(nameof(LatestNews));
            OnPropertyChanged(nameof(HasLatestNews));
            OnPropertyChanged(nameof(NewsHeaderCount));
        }

        public event EventHandler? RiShadeReleaseRequested;

        private void OpenNewsCard(NewsCardEntry? entry)
        {
            if (entry?.IsRiShadeRelease == true)
            {
                RiShadeReleaseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (entry == null || string.IsNullOrWhiteSpace(entry.Url))
                return;
            try
            {
                Utilities.OpenWebLink(entry.Url);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::OpenNewsCard", ex);
            }
        }

        private void ApplyCachedCatalog()
        {
            List<CatalogItemEntry>? catalog = _cachedCatalog;
            if (catalog == null || ReferenceEquals(catalog, _appliedCatalog))
                return;
            _appliedCatalog = catalog;
            _newCatalogItems.Clear();
            foreach (CatalogItemEntry item in catalog)
                _newCatalogItems.Add(item);
            _catalogLoadState = GenericTriState.Successful;
            NotifyCatalogChanged();
        }

        private async Task FetchNewCatalogItemsAsync()
        {
            try
            {
                if (_cachedCatalog == null)
                {
                    List<CatalogItemEntry> saved = ToCatalogEntries(
                        await RobloxCatalog.GetNewestSavedAsync(CancellationToken.None).ConfigureAwait(false)
                    );
                    if (saved.Count > 0 && _cachedCatalog == null)
                    {
                        _cachedCatalog = saved;
                        Application.Current.Dispatcher.Invoke(() => PublishCatalog(saved));
                    }
                }
                List<CatalogItemEntry> items = ToCatalogEntries(
                    await RobloxCatalog.GetNewestAsync(CancellationToken.None).ConfigureAwait(false)
                );
                if (
                    _cachedCatalog != null
                    && _cachedCatalog.Count > 0
                    && _cachedCatalog.Select(item => item.Id).SequenceEqual(items.Select(item => item.Id))
                )
                    return;
                _cachedCatalog = items;
                Application.Current.Dispatcher.Invoke(() => PublishCatalog(items));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::FetchNewCatalogItems", ex);
                CatalogError = string.Empty;
                if (_cachedCatalog != null && _cachedCatalog.Count > 0)
                    return;
                _catalogLoadState = GenericTriState.Failed;
                Application.Current.Dispatcher.Invoke(NotifyCatalogChanged);
            }
        }

        private void PublishCatalog(List<CatalogItemEntry> items)
        {
            _appliedCatalog = items;
            _newCatalogItems.Clear();
            foreach (CatalogItemEntry item in items)
                _newCatalogItems.Add(item);
            _catalogLoadState = GenericTriState.Successful;
            NotifyCatalogChanged();
        }

        private static List<CatalogItemEntry> ToCatalogEntries(List<RobloxCatalog.NewItem> source)
        {
            return source
                .Select(item => new CatalogItemEntry
                {
                    Id = item.Id,
                    Name = item.Name,
                    Creator = item.Creator,
                    TypeName = item.TypeName,
                    Limited = item.Limited,
                    Price = item.Price,
                    ImageUrl = string.IsNullOrEmpty(item.Image) ? null : Voidstrap.Utility.DiskImageCache.Resolve(item.Image, "Catalog"),
                })
                .ToList();
        }

        private void NotifyCatalogChanged()
        {
            OnPropertyChanged(nameof(NewCatalogItems));
            OnPropertyChanged(nameof(HasCatalogItems));
            OnPropertyChanged(nameof(IsCatalogLoading));
            OnPropertyChanged(nameof(IsCatalogEmpty));
        }

        private static void OpenCatalogItem(CatalogItemEntry? entry)
        {
            if (entry == null)
                return;
            try
            {
                Utilities.OpenWebLink(entry.CatalogUrl);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::OpenCatalogItem", ex);
            }
        }

        private void ClearHistory()
        {
            try
            {
                if (File.Exists(_historyFilePath))
                    File.Delete(_historyFilePath);

                _historyGeneration++;
                _gameHistory.Clear();
                NotifyCollectionsChanged();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::ClearHistory", ex);
            }
        }

        private void LaunchGame(HistoryGameEntry? entry)
        {
            if (entry is null || entry.PlaceId == 0)
                return;
            LaunchPlace(entry.PlaceId);
        }

        internal static void LaunchPlace(long placeId, string? jobId = null)
        {
            if (placeId <= 0)
                return;
            try
            {
                bool server = Guid.TryParse(jobId, out Guid job);
                string uri = server
                    ? $"roblox://experiences/start?placeId={placeId}&gameInstanceId={job:D}"
                    : $"roblox://experiences/start?placeId={placeId}";
                App.Settings.FlushDeferred();
                App.State.FlushDeferred();
                App.FastFlags.FlushDeferred();

                string voidstrapPath = Paths.LaunchExecutable;
                Process? child = Process.Start(
                    new ProcessStartInfo
                    {
                        FileName = voidstrapPath,
                        Arguments = server ? $"-player \"{uri}\"" : $"-player \"{uri}\" -homematchmaker",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = Path.GetDirectoryName(voidstrapPath) ?? "",
                    }
                );
                if (child == null)
                    throw new InvalidOperationException("The launch process did not start");
                _ = ConfirmLaunchStartedAsync(child);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::LaunchGame", ex);
                Frontend.ShowMessageBox(string.Format(Strings.Ui_Shortcuts_LaunchFailed, ex.Message), MessageBoxImage.Error);
            }
        }

        private static async Task ConfirmLaunchStartedAsync(Process child)
        {
            const string LOG_IDENT = "HomePageViewModel::ConfirmLaunchStartedAsync";
            using (child)
            {
                bool exited;
                try
                {
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
                    await child.WaitForExitAsync(timeout.Token);
                    exited = true;
                }
                catch (OperationCanceledException)
                {
                    exited = false;
                }
                if (exited && child.ExitCode != 0)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"The launch process stopped right away with exit code {child.ExitCode}");
                    Frontend.ShowMessageBox(string.Format(Strings.Ui_Shortcuts_LaunchFailed, child.ExitCode), MessageBoxImage.Error);
                    return;
                }
            }
            if (!LaunchHandler.ShouldKeepCurrentSettingsWindow())
                Application.Current?.Shutdown();
        }

        private void CopyDeeplink(HistoryGameEntry? entry)
        {
            if (entry is null)
                return;
            try
            {
                Voidstrap.Utility.ClipboardService.SetText(App.GameInviteLink(entry.PlaceId));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("HomePageViewModel::CopyDeeplink", ex);
            }
        }
    }
}
