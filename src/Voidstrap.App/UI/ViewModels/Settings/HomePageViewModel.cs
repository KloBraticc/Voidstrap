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

        internal const string UnknownNumber = "--";

        private readonly ObservableCollection<DatacenterOption> _datacenterOptions;
        private readonly SavedGame? _saved;
        private DatacenterOption? _selectedDatacenter;
        private string _likePercent;
        private string _playerCount;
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
            Action<HistoryGameEntry>? favoriteChanged = null,
            SavedGame? saved = null
        )
        {
            Data = data;
            _datacenterOptions = datacenterOptions;
            _favoriteChanged = favoriteChanged;
            _saved = saved;
            _likePercent = saved is { LikePercent.Length: > 0 } ? saved.LikePercent : UnknownNumber;
            _playerCount = saved is { PlayerCount.Length: > 0 } ? saved.PlayerCount : UnknownNumber;
            _isPurchased = saved is { Purchased: true };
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

        private string? KnownName => Data.UniverseDetails?.Data?.Name ?? _saved?.Name;

        private string? KnownCreator => Data.UniverseDetails?.Data?.Creator?.Name ?? _saved?.Creator;

        public string Name => KnownName ?? (Data.PlaceId != 0 ? $"Place {Data.PlaceId}" : "Unknown");

        public string CreatorName => string.IsNullOrEmpty(KnownCreator) ? "" : $"by {KnownCreator}";

        public string? ThumbnailUrl => Data.UniverseDetails?.Thumbnail?.ImageUrl ?? _saved?.ThumbnailUrl;

        public bool HasThumbnail => !string.IsNullOrEmpty(ThumbnailUrl);

        public long? Price => (Data.UniverseDetails?.Data is { } details ? details.Price : _saved?.Price) is > 0 and long price ? price : null;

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

        internal void Adopt(ActivityData latest)
        {
            if (Data.UniverseId <= 0)
                Data.UniverseId = latest.UniverseId;
            Data.UniverseDetails ??= latest.UniverseDetails;
            RefreshDetails();
        }

        internal SavedGame? ToSaved() =>
            UniverseId > 0 && !string.IsNullOrEmpty(KnownName)
                ? new SavedGame(
                    UniverseId,
                    PlaceId,
                    KnownName,
                    PlayerCount == UnknownNumber ? string.Empty : PlayerCount,
                    LikePercent == UnknownNumber ? string.Empty : LikePercent,
                    ThumbnailUrl,
                    Price,
                    KnownCreator,
                    IsPurchased
                )
                : null;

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

        public string DateLabel => Created == DateTime.MinValue ? Strings.Ui_Misc2_RobloxNews : RobloxNews.DateLabel(Created);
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
        private const int HistoryCardBatch = 3;
        private List<ActivityData>? _history;
        private string _historyStamp = "";
        private int _historyGeneration;
        private int _loading;
        private static int _activeLoads;
        private int _reloadPending;
        private string? _loadingLogin;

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
                if (entry.PlaceId != placeId)
                    continue;
                entry.NotifyFavoriteChanged();
                MoveToItsPlace(entry);
            }
            if (FeaturedGame?.PlaceId == placeId)
                FeaturedGame.IsFavorite = Integrations.FavoriteGames.Contains(placeId);
            foreach (DiscoverGameEntry game in Recommended)
            {
                if (game.PlaceId == placeId)
                    game.IsFavorite = Integrations.FavoriteGames.Contains(placeId);
            }
        }

        public bool IsEmpty => _history is { Count: 0 };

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

        private void MoveToItsPlace(HistoryGameEntry entry)
        {
            if (FilteredHistory is not IEditableCollectionView view)
                return;
            view.EditItem(entry);
            view.CommitEdit();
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
            ShowSavedContent();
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
                UpdateOptions(GlobalDatacenterOptions, global);
            }
            finally
            {
                HistoryGameEntry.RebuildingDatacenterOptions = false;
            }
            OnPropertyChanged(nameof(GlobalDatacenter));
            OnPropertyChanged(nameof(GlobalDatacenterToolTip));
        }

        private static void UpdateOptions(ObservableCollection<DatacenterOption> shown, List<DatacenterOption> wanted)
        {
            HashSet<string> keys = wanted.Select(static option => option.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int index = shown.Count - 1; index >= 0; index--)
            {
                if (!keys.Contains(shown[index].Key))
                    shown.RemoveAt(index);
            }
            for (int index = 0; index < wanted.Count; index++)
            {
                int current = index;
                while (current < shown.Count && !string.Equals(shown[current].Key, wanted[index].Key, StringComparison.OrdinalIgnoreCase))
                    current++;
                if (current == shown.Count)
                    shown.Insert(index, wanted[index]);
                else if (current != index)
                    shown.Move(current, index);
            }
        }

        private static List<DatacenterOption> ReadDatacenterOptions()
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
        }

        private static async Task LoadDatacenterOptionsAsync(WeakReference<HomePageViewModel> home)
        {
            List<DatacenterOption> options = await Task.Run(ReadDatacenterOptions);
            if (home.TryGetTarget(out HomePageViewModel? page))
                page.ShowDatacenterOptions(options);
        }

        private void ShowDatacenterOptions(List<DatacenterOption> built)
        {
            if (built.Count == 0)
                return;
            RebuildGlobalDatacenterOptions(built);
            if (DatacenterOptions.Select(o => o.Key).SequenceEqual(built.Select(o => o.Key), StringComparer.OrdinalIgnoreCase))
                return;
            HistoryGameEntry.RebuildingDatacenterOptions = true;
            try
            {
                UpdateOptions(DatacenterOptions, built);
            }
            finally
            {
                HistoryGameEntry.RebuildingDatacenterOptions = false;
            }
            foreach (var entry in _gameHistory)
                entry.ResolveDatacenter();
        }

        private static DateTime _lastNetworkLoadUtc = DateTime.MinValue;

        private static Dictionary<long, string>? _cachedLikes;

        private static readonly object LikesLock = new();

        private static readonly TimeSpan NetworkLoadFreshWindow = TimeSpan.FromSeconds(90.0);

        private static bool IsNetworkDataFresh => DateTime.UtcNow - _lastNetworkLoadUtc < NetworkLoadFreshWindow;

        private static bool HasRecentNetworkData => Volatile.Read(ref _activeLoads) > 0 || IsNetworkDataFresh;

        public Task LoadAsync() => LoadAsync(force: false);

        public Task LoadAsync(bool force)
        {
            if (Interlocked.CompareExchange(ref _loading, 1, 0) == 0)
                return LoadAsync(new WeakReference<HomePageViewModel>(this), force);
            if (force || _loadingLogin != HomePageCache.Login)
                Interlocked.Exchange(ref _reloadPending, 1);
            return Task.CompletedTask;
        }

        private static async Task LoadAsync(WeakReference<HomePageViewModel> home, bool force)
        {
            Interlocked.Increment(ref _activeLoads);
            try
            {
                if (home.TryGetTarget(out HomePageViewModel? opened))
                    await opened.ShowSavedPageAsync();
                if (!force && IsNetworkDataFresh && HomePageCache.Current is { Recommended.Count: > 0 })
                {
                    await SafeAsync(() => LoadDatacenterOptionsAsync(home), "Datacenters");
                    return;
                }
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                Task discoverTask = SafeAsync(() => LoadDiscoverAsync(home, force), "Discover");
                Task datacenterTask = SafeAsync(() => LoadDatacenterOptionsAsync(home), "Datacenters");
                await SafeAsync(() => EnrichHistoryAsync(home, HomePageCache.Login), "Enrich");
                _lastNetworkLoadUtc = DateTime.UtcNow;
                await Task.WhenAll(datacenterTask, discoverTask);
            }
            finally
            {
                Interlocked.Decrement(ref _activeLoads);
                if (home.TryGetTarget(out HomePageViewModel? loaded))
                    loaded.FinishLoading();
            }
        }

        private void FinishLoading()
        {
            Volatile.Write(ref _loading, 0);
            if (Interlocked.Exchange(ref _reloadPending, 0) != 0)
                _ = LoadAsync(force: true);
        }

        private async Task ShowSavedPageAsync()
        {
            const string LOG_IDENT = "HomePageViewModel::ShowSavedPageAsync";
            long started = Environment.TickCount64;
            Error = string.Empty;
            try
            {
                await ShowHistoryAsync();
                LoadState = GenericTriState.Successful;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                LoadState = GenericTriState.Failed;
                if (_history == null)
                    Error = $"Failed to load history: {ex.Message}";
            }
            ApplyCachedCatalog();
            ApplyCachedNews();
            App.Logger.WriteLine(
                LOG_IDENT,
                "Saved homepage content shown in "
                    + (Environment.TickCount64 - started)
                    + " ms for "
                    + _gameHistory.Count
                    + " history entries"
            );
        }

        private static async Task SafeAsync(Func<Task> work, string stage)
        {
            const string LOG_IDENT = "HomePageViewModel::SafeAsync";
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
                App.Logger.WriteWarning(LOG_IDENT, stage + " stage failed: " + ex.Message);
            }
        }

        private static string ReadHistoryStamp()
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

        private static (long PlaceId, DateTime TimeJoined) CardKey(ActivityData session) => (session.PlaceId, session.TimeJoined);

        private async Task ShowHistoryAsync()
        {
            await FinishSavedContentAsync();
            string stamp = await Task.Run(static () =>
            {
                HomePageCache.Load();
                return ReadHistoryStamp();
            });
            ShowSavedPicks();
            _loadingLogin = HomePageCache.Login;
            if (_history == null || stamp.Length == 0 || stamp != _historyStamp)
            {
                List<ActivityData> read = await Task.Run(ReadHistoryAsync);
                _history = read;
                _historyStamp = stamp;
            }
            await ShowHistoryCardsAsync(_history);
        }

        private async Task ShowHistoryCardsAsync(List<ActivityData> games)
        {
            int generation = ++_historyGeneration;
            bool changed = false;
            HashSet<(long, DateTime)> wanted = games.Select(CardKey).ToHashSet();
            for (int index = _gameHistory.Count - 1; index >= 0; index--)
            {
                if (wanted.Contains(CardKey(_gameHistory[index].Data)))
                    continue;
                _gameHistory.RemoveAt(index);
                changed = true;
            }
            int created = 0;
            for (int index = 0; index < games.Count; index++)
            {
                if (index < _gameHistory.Count && CardKey(_gameHistory[index].Data) == CardKey(games[index]))
                {
                    _gameHistory[index].Adopt(games[index]);
                    continue;
                }
                if (created++ % HistoryCardBatch == 0)
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    if (generation != _historyGeneration)
                        return;
                }
                _gameHistory.Insert(index, CreateHistoryCard(games[index]));
                changed = true;
            }
            while (_gameHistory.Count > games.Count)
                _gameHistory.RemoveAt(_gameHistory.Count - 1);
            if (changed)
                NotifyHistoryChanged();
        }

        internal void ShowFirstHistoryCards()
        {
            if (_gameHistory.Count > 0 || _history is not { Count: > 0 } games)
                return;
            foreach (ActivityData session in games.Take(FirstPaintHistoryCards))
                _gameHistory.Add(CreateHistoryCard(session));
        }

        private HistoryGameEntry CreateHistoryCard(ActivityData session)
        {
            session.UniverseDetails ??= UniverseDetails.LoadFromCache(session.UniverseId);
            HistoryGameEntry card = new(session, DatacenterOptions, MoveToItsPlace, FindSavedGame(session.UniverseId));
            ShowKnownNumbers(card);
            HomePageCache.KeepHistoryPicture(card.ThumbnailUrl);
            return card;
        }

        private static SavedGame? FindSavedGame(long universeId) =>
            universeId > 0 ? HomePageCache.Current?.History?.Find(game => game.UniverseId == universeId) : null;

        private static void ShowKnownNumbers(HistoryGameEntry card)
        {
            if (_cachedLikes?.GetValueOrDefault(card.UniverseId) is { } like)
                card.LikePercent = like;
            if (card.PlayerCount == HistoryGameEntry.UnknownNumber && card.Data.UniverseDetails?.Data?.Playing is > 0 and long playing)
                card.PlayerCount = FormatCount(playing);
        }

        private static IReadOnlyCollection<HistoryGameEntry> CardsOf(WeakReference<HomePageViewModel> home) =>
            home.TryGetTarget(out HomePageViewModel? page) ? page._gameHistory : [];

        private static async Task EnrichHistoryAsync(WeakReference<HomePageViewModel> home, string? login)
        {
            const string LOG_IDENT = "HomePageViewModel::EnrichHistoryAsync";
            List<ActivityData> games = CardsOf(home).Select(static card => card.Data).ToList();
            if (games.Count == 0)
                return;
            try
            {
                await Task.Run(() => UniverseDetails.FetchForEntriesAsync(games));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
            foreach (HistoryGameEntry card in CardsOf(home))
            {
                card.Data.UniverseDetails ??= UniverseDetails.LoadFromCache(card.UniverseId);
                card.RefreshDetails();
                HomePageCache.KeepHistoryPicture(card.ThumbnailUrl);
            }

            List<long> paid = CardsOf(home).Where(static card => card.Price.HasValue).Select(static card => card.UniverseId).ToList();
            if (paid.Count > 0)
            {
                Dictionary<long, bool> owned = await Task.Run(() => GameLiveData.FetchPurchasedAsync(paid, CancellationToken.None));
                foreach (HistoryGameEntry card in CardsOf(home))
                {
                    if (owned.TryGetValue(card.UniverseId, out bool isOwned))
                        card.IsPurchased = isOwned;
                }
            }

            List<long> ids = games.Select(static game => game.UniverseId).Where(static id => id != 0).Distinct().ToList();
            Task<Dictionary<long, long>> playing = Task.Run(() => FetchPlayingAsync(ids));
            MergeCachedLikes(await Task.Run(() => FetchLikesAsync(ids, CancellationToken.None)));
            foreach (HistoryGameEntry card in CardsOf(home))
                ShowKnownNumbers(card);
            Dictionary<long, long> players = await playing;
            foreach (HistoryGameEntry card in CardsOf(home))
            {
                if (players.TryGetValue(card.UniverseId, out long count))
                    card.PlayerCount = FormatCount(count);
            }

            List<SavedGame> saved = CardsOf(home).Select(static card => card.ToSaved()).OfType<SavedGame>().ToList();
            if (saved.Count > 0)
                await Task.Run(() => HomePageCache.SaveHistory(login, saved));
        }

        private void NotifyHistoryChanged()
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsFilteredEmpty));
        }

        private static async Task<Dictionary<long, long>> FetchPlayingAsync(List<long> ids)
        {
            const string LOG_IDENT = "HomePageViewModel::FetchPlayingAsync";
            try
            {
                Dictionary<long, GameDetailResponse> games = await RobloxGamesApi.GetManyAsync(ids, CancellationToken.None).ConfigureAwait(false);
                return games.ToDictionary(static pair => pair.Key, static pair => pair.Value.Playing);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The player numbers could not be loaded: " + ex.Message);
                return [];
            }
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

        private static async Task<List<ActivityData>> ReadHistoryAsync()
        {
            List<ActivityData> sessions = await HistoryPersister.ReadStoredAsync().ConfigureAwait(false);
            ShareKnownDetails(sessions);
            List<ActivityData> games = sessions
                .DistinctBy(static session => session.UniverseId != 0 ? session.UniverseId : -Math.Abs(session.PlaceId))
                .Take(MaxHistoryEntries)
                .ToList();
            foreach (ActivityData session in games)
                session.ComputeDisplayTimes();
            return games;
        }

        private static void ShareKnownDetails(List<ActivityData> sessions)
        {
            Dictionary<long, long> universes = new();
            Dictionary<long, UniverseDetails> details = new();
            foreach (ActivityData session in sessions)
            {
                if (session.UniverseDetails is { Data: null })
                    session.UniverseDetails = null;
                if (session.UniverseId <= 0)
                    continue;
                universes.TryAdd(session.PlaceId, session.UniverseId);
                if (session.UniverseDetails != null)
                    details.TryAdd(session.UniverseId, session.UniverseDetails);
            }
            foreach (ActivityData session in sessions)
            {
                if (session.UniverseId == 0 && universes.TryGetValue(session.PlaceId, out long universeId))
                    session.UniverseId = universeId;
                session.UniverseDetails ??= details.GetValueOrDefault(session.UniverseId);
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
                if (File.Exists(_historyFilePath + ".bak"))
                    File.Delete(_historyFilePath + ".bak");

                _historyGeneration++;
                _history = [];
                _historyStamp = ReadHistoryStamp();
                _gameHistory.Clear();
                NotifyHistoryChanged();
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
                App.Logger.WriteException("HomePageViewModel::LaunchPlace", ex);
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
                    App.Logger.WriteWarning(LOG_IDENT, $"The launch process stopped right away with exit code {child.ExitCode}");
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
