using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations.CommunityMods;
using Voidstrap.UI.Elements.Settings.Pages;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Settings;

public class CommunityModsViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private const string LogIdent = "CommunityModsViewModel";

    private const int SearchDebounceMs = 600;

    private const int MaxEmptyPageSkips = 4;

    private const int HoldMilliseconds = 6000;

    private const int FirstRows = 10;

    private const int RowsPerStep = 2;

    private static readonly TimeSpan OpenedPageLifetime = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan ClosedPageLifetime = TimeSpan.FromHours(12);

    private readonly Dictionary<string, CommunityModFirstPage> _firstPages = new Dictionary<string, CommunityModFirstPage>();

    private readonly DispatcherTimer _searchDebounce;

    private CancellationTokenSource? _loadCancellation;

    private CancellationTokenSource? _detailCancellation;

    private static CancellationTokenSource? _installCancellation;

    private bool _isDetailBusy;

    private bool _suppressRefresh;

    private string _searchText = "";

    private string _selectedSort = GameBananaCatalog.SortOptions[0];

    private string _selectedSource = GameBananaCatalog.SourceName;

    private readonly List<CommunityModCategory> _selectedCategories = new List<CommunityModCategory>();

    private CommunityModEntry? _selectedMod;

    private CommunityModFile? _selectedFile;

    private bool _isBusy;

    private bool _hasLoaded;

    private bool _isOpened;

    private bool _fillingRows;

    private readonly List<CommunityModEntry> _listed = new List<CommunityModEntry>();

    private bool _disposed;

    private string _statusText = "";

    private int _page;

    private bool _hasMore;

    private Task<CommunityModPage>? _prefetch;

    private string _prefetchKey = "";

    private CancellationTokenSource? _prefetchCancellation;

    public static CommunityModsViewModel Shared { get; } = new CommunityModsViewModel();

    public CommunityModsViewModel()
    {
        _searchDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(SearchDebounceMs) };
        _searchDebounce.Tick += OnSearchDebounceTick;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync);
        ClearCategoryCommand = new RelayCommand(ClearCategory);
        OpenModPageCommand = new RelayCommand(OpenModPage);
        BackCommand = new RelayCommand(CloseDetail);
        InstallCommand = new AsyncRelayCommand(InstallManagedAsync);
        InstallFleasionCommand = new AsyncRelayCommand(InstallFleasionAsync);
    }

    public ObservableCollection<CommunityModEntry> Mods { get; } = new ObservableCollection<CommunityModEntry>();

    public ObservableCollection<CommunityModCategory> Categories { get; } = new ObservableCollection<CommunityModCategory>();

    public ObservableCollection<string> DetailParagraphs { get; } = new ObservableCollection<string>();

    public ObservableCollection<CommunityModImage> DetailImages { get; } = new ObservableCollection<CommunityModImage>();

    public ObservableCollection<CommunityModFile> DetailFiles { get; } = new ObservableCollection<CommunityModFile>();

    public IReadOnlyList<string> SortOptions => IsMarketplace ? MarketplaceCatalog.SortOptions : GameBananaCatalog.SortOptions;

    public bool IsMarketplace => _selectedSource == MarketplaceCatalog.SourceName;

    public string SourceName => _selectedSource;

    public string SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (string.IsNullOrEmpty(value) || _selectedSource == value)
            {
                return;
            }
            _selectedSource = value;
            foreach (CommunityModCategory selectedCategory in _selectedCategories)
                selectedCategory.IsSelected = false;
            _selectedCategories.Clear();
            _searchText = "";
            _selectedSort = SortOptions[0];
            _suppressRefresh = true;
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(SelectedSource));
            OnPropertyChanged(nameof(SourceName));
            OnPropertyChanged(nameof(IsMarketplace));
            OnPropertyChanged(nameof(SortOptions));
            OnPropertyChanged(nameof(SelectedSort));
            OnPropertyChanged(nameof(CategoryHeader));
            OnPropertyChanged(nameof(CategoryVisibility));
            OnPropertyChanged(nameof(SortVisibility));
            _searchDebounce.Stop();
            CloseDetail();
            _suppressRefresh = false;
            _ = ShowViewAsync();
        }
    }

    private int _modColumns = 3;

    public int ModColumns
    {
        get => _modColumns;
        set
        {
            if (_modColumns == value)
            {
                return;
            }
            _modColumns = value;
            OnPropertyChanged(nameof(ModColumns));
        }
    }

    public Visibility CategoryVisibility => IsMarketplace ? Visibility.Collapsed : Visibility.Visible;

    public Visibility SortVisibility => !IsMarketplace && _selectedCategories.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    public ICommand RefreshCommand { get; }

    public ICommand LoadMoreCommand { get; }

    public ICommand ClearCategoryCommand { get; }

    public ICommand OpenModPageCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand InstallCommand { get; }

    public ICommand InstallFleasionCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (_searchText == value)
            {
                return;
            }
            _searchText = value ?? "";
            OnPropertyChanged(nameof(SearchText));
            _searchDebounce.Stop();
            if (!_suppressRefresh)
            {
                _searchDebounce.Start();
            }
        }
    }

    public string SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (string.IsNullOrEmpty(value) || _selectedSort == value)
            {
                return;
            }
            _selectedSort = value;
            OnPropertyChanged(nameof(SelectedSort));
            if (!_suppressRefresh)
            {
                _ = ShowViewAsync();
            }
        }
    }

    public bool IsCategorySelected(CommunityModCategory category) => _selectedCategories.Contains(category);

    public void SetCategorySelected(CommunityModCategory category, bool selected)
    {
        if (selected == _selectedCategories.Contains(category))
        {
            return;
        }
        category.IsSelected = selected;
        if (selected)
        {
            _selectedCategories.Add(category);
        }
        else
        {
            _selectedCategories.Remove(category);
        }
        CategoriesChanged();
    }

    private void CategoriesChanged()
    {
        OnPropertyChanged(nameof(CategoryHeader));
        OnPropertyChanged(nameof(SortVisibility));
        if (!_suppressRefresh)
        {
            CloseDetail();
            _ = ShowViewAsync();
        }
    }

    private Task<CommunityModPage> BrowsePageAsync(int page, CancellationToken token) =>
        IsMarketplace ? MarketplaceCatalog.BrowseAsync(_selectedSort, _searchText, token) : BrowseSelectedAsync(page, token);

    private async Task<CommunityModPage> BrowseSelectedAsync(int page, CancellationToken token)
    {
        if (_selectedCategories.Count <= 1)
        {
            return await GameBananaCatalog.BrowseAsync(page, _selectedSort, _selectedCategories.FirstOrDefault(), _searchText, token).ConfigureAwait(false);
        }
        CommunityModPage[] pages = await Task.WhenAll(
                _selectedCategories.ToList().Select(category => GameBananaCatalog.BrowseAsync(page, _selectedSort, category, _searchText, token))
            )
            .ConfigureAwait(false);
        CommunityModPage merged = new CommunityModPage { PageNumber = page, PageSize = 1, ReturnedCount = pages.Any(static result => result.HasMore) ? 1 : 0 };
        merged.Entries.AddRange(pages.SelectMany(static result => result.Entries).DistinctBy(static entry => entry.Id));
        return merged;
    }

    public CommunityModEntry? SelectedMod
    {
        get => _selectedMod;
        private set
        {
            _selectedMod = value;
            OnPropertyChanged(nameof(SelectedMod));
            OnPropertyChanged(nameof(DetailVisibility));
            OnPropertyChanged(nameof(BrowseVisibility));
            OnPropertyChanged(nameof(GalleryVisibility));
            OnPropertyChanged(nameof(GameBananaDetailVisibility));
            OnPropertyChanged(nameof(CreatorVisibility));
            OnPropertyChanged(nameof(ManagedInstallVisibility));
            OnPropertyChanged(nameof(ReplacementInstallVisibility));
            OnPropertyChanged(nameof(FleasionInstallVisibility));
        }
    }

    public CommunityModFile? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (ReferenceEquals(_selectedFile, value))
            {
                return;
            }
            _selectedFile = value;
            OnPropertyChanged(nameof(SelectedFile));
            OnPropertyChanged(nameof(CanInstall));
            OnPropertyChanged(nameof(ManagedInstallVisibility));
            OnPropertyChanged(nameof(ReplacementInstallVisibility));
            OnPropertyChanged(nameof(FleasionInstallVisibility));
            OnPropertyChanged(nameof(InstallTargetHint));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value)
            {
                return;
            }
            _isBusy = value;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(BusyVisibility));
            OnPropertyChanged(nameof(EmptyVisibility));
        }
    }

    public bool IsDetailBusy
    {
        get => _isDetailBusy;
        private set
        {
            if (_isDetailBusy == value)
            {
                return;
            }
            _isDetailBusy = value;
            OnPropertyChanged(nameof(IsDetailBusy));
            OnPropertyChanged(nameof(BusyVisibility));
        }
    }

    public bool IsInstalling => Volatile.Read(ref _installCancellation) != null;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public string CategoryHeader =>
        _selectedCategories.Count switch
        {
            0 => Strings.Ui_Mods_AllCategories,
            1 => _selectedCategories[0].Name,
            _ => _selectedCategories[0].Name + " +" + (_selectedCategories.Count - 1),
        };

    public bool CanInstall => !IsInstalling && SelectedFile != null;

    public bool HasMore => _hasMore;

    public Visibility BusyVisibility => IsBusy || IsDetailBusy ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyVisibility => !IsBusy && _listed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DetailVisibility => SelectedMod == null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility BrowseVisibility => SelectedMod == null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility GalleryVisibility => DetailImages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility CreatorVisibility =>
        string.IsNullOrWhiteSpace(SelectedMod?.Submitter?.Name) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GameBananaDetailVisibility =>
        SelectedMod?.SourceName == GameBananaCatalog.SourceName ? Visibility.Visible : Visibility.Collapsed;

    public static bool IsReplacementConfig(CommunityModFile? file)
    {
        return file != null && string.Equals(Path.GetExtension(file.FileName), ".json", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsReplacementPackage(CommunityModEntry? entry, CommunityModFile? file)
    {
        if (file == null)
        {
            return false;
        }
        if (IsReplacementConfig(file))
        {
            return true;
        }
        if (entry == null)
        {
            return false;
        }
        string baseName = Path.GetFileNameWithoutExtension(file.FileName);
        if (baseName.Length == 0)
        {
            return false;
        }
        return entry.Files.Any(candidate =>
            IsReplacementConfig(candidate)
            && string.Equals(Path.GetFileNameWithoutExtension(candidate.FileName), baseName, StringComparison.OrdinalIgnoreCase)
        );
    }

    public static (bool MyMods, bool Replacement) InstallButtonsFor(CommunityModEntry? mod, CommunityModFile? file)
    {
        if (mod == null || file == null)
        {
            return (false, false);
        }
        if (IsReplacementPackage(mod, file))
        {
            return (false, true);
        }
        if (!file.ListingKnown)
        {
            return (true, mod.RequiresFleasion);
        }
        bool myMods = file.ListingHasRobloxContent || file.ListingHasCacheEntries;
        bool replacement = file.ListingHasConfig || (mod.RequiresFleasion && file.ListingHasAssets && !myMods);
        return (myMods || !replacement, replacement);
    }

    public Visibility ManagedInstallVisibility =>
        InstallButtonsFor(SelectedMod, SelectedFile).MyMods ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ReplacementInstallVisibility =>
        InstallButtonsFor(SelectedMod, SelectedFile).Replacement ? Visibility.Visible : Visibility.Collapsed;

    public Visibility FleasionInstallVisibility => ReplacementInstallVisibility;

    public string InstallTargetHint =>
        IsReplacementPackage(SelectedMod, SelectedFile) ? "Replacement config for Fleasion"
        : InstallButtonsFor(SelectedMod, SelectedFile) is (false, true) ? "This file is a replacement config, it applies through Fleasion"
        : "Verified before install, the target is detected from the package";

    private Task? _initializeTask;

    public async Task InitializeAsync()
    {
        if (_disposed)
        {
            return;
        }
        InstallingChanged -= OnInstallingChanged;
        InstallingChanged += OnInstallingChanged;
        InstallCompleted -= OnInstallCompleted;
        InstallCompleted += OnInstallCompleted;
        RaiseInstallingChanged();
        _isOpened = true;
        FillRows();
        await WarmAsync().ConfigureAwait(true);
        StartPrefetch();
    }

    public void Close()
    {
        _isOpened = false;
        TrimRows();
    }

    public Task WarmAsync()
    {
        if (_initializeTask is { IsCompleted: false } running)
            return running;
        _initializeTask = WarmCoreAsync();
        return _initializeTask;
    }

    private async Task WarmCoreAsync()
    {
        if (_disposed)
        {
            return;
        }
        if (_hasLoaded && _listed.Count > 0)
        {
            RefreshStaleFirstPage();
            return;
        }
        if (!_hasLoaded)
        {
            await LoadSavedAsync().ConfigureAwait(true);
        }
        _hasLoaded = true;
        await Task.WhenAll(Categories.Count == 0 ? LoadCategoriesAsync() : Task.CompletedTask, ShowViewAsync()).ConfigureAwait(true);
    }

    private async Task LoadSavedAsync()
    {
        string[] sources = [GameBananaCatalog.SourceName, MarketplaceCatalog.SourceName];
        (List<CommunityModCategory> categories, CommunityModFirstPage?[] pages) = await Task.Run(() =>
                (CommunityModPageStore.LoadCategories(), Array.ConvertAll(sources, CommunityModPageStore.LoadPage))
            )
            .ConfigureAwait(true);
        for (int index = 0; index < sources.Length; index++)
        {
            if (pages[index] is { } page)
            {
                _firstPages.TryAdd(sources[index], page);
            }
        }
        if (Categories.Count == 0)
        {
            ShowCategories(categories);
        }
    }

    private async Task LoadCategoriesAsync()
    {
        try
        {
            IReadOnlyList<CommunityModCategory> categories = await GameBananaCatalog
                .GetCategoriesAsync(CancellationToken.None)
                .ConfigureAwait(true);
            if (_disposed || categories.Count == 0)
            {
                return;
            }
            if (_selectedCategories.Count == 0)
            {
                ShowCategories(categories);
            }
            await Task.Run(() => CommunityModPageStore.SaveCategories(categories)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The categories could not be loaded: " + ex.Message);
        }
    }

    private void ShowCategories(IReadOnlyList<CommunityModCategory> categories)
    {
        if (Categories.Select(static category => (category.Id, category.Name)).SequenceEqual(categories.Select(static category => (category.Id, category.Name))))
        {
            return;
        }
        Categories.Clear();
        foreach (CommunityModCategory category in categories)
        {
            Categories.Add(category);
        }
    }

    private bool IsFirstPageView => _selectedCategories.Count == 0 && _searchText.Trim().Length == 0 && _selectedSort == SortOptions[0];

    private Task ShowViewAsync()
    {
        if (!IsFirstPageView || !_firstPages.TryGetValue(_selectedSource, out CommunityModFirstPage? saved))
        {
            return RefreshAsync();
        }
        Cancel(Interlocked.Exchange(ref _loadCancellation, null));
        DropPrefetch();
        TrimRows();
        ShowFirstPage(saved);
        IsBusy = false;
        OnPropertyChanged(nameof(EmptyVisibility));
        RefreshStaleFirstPage();
        StartPrefetch();
        return Task.CompletedTask;
    }

    private void ShowFirstPage(CommunityModFirstPage page)
    {
        _listed.Clear();
        _listed.AddRange(page.Entries);
        int rows = Math.Min(Mods.Count, _listed.Count);
        for (int index = 0; index < rows; index++)
        {
            CommunityModEntry entry = _listed[index];
            int shown = index;
            while (shown < Mods.Count && Mods[shown].Id != entry.Id)
            {
                shown++;
            }
            if (shown == Mods.Count)
            {
                Mods.Insert(index, entry);
                continue;
            }
            if (shown != index)
            {
                Mods.Move(shown, index);
            }
            if (!Mods[index].LooksLike(entry))
            {
                Mods[index] = entry;
            }
        }
        while (Mods.Count > rows)
        {
            Mods.RemoveAt(Mods.Count - 1);
        }
        _page = 1;
        _hasMore = page.HasMore;
        StatusText = _listed.Count + " Roblox mods shown";
        OnPropertyChanged(nameof(HasMore));
        FillRows();
    }

    private int RowTarget => _isOpened ? _listed.Count : Math.Min(_listed.Count, FirstRows);

    private void FillRows()
    {
        if (_isOpened && Mods.Count == 0)
        {
            AddRows(FirstRows);
        }
        if (!_fillingRows)
        {
            _ = FillRowsAsync();
        }
    }

    private async Task FillRowsAsync()
    {
        _fillingRows = true;
        try
        {
            while (Mods.Count < RowTarget)
            {
                await Dispatcher.Yield(_isOpened ? DispatcherPriority.Background : DispatcherPriority.ApplicationIdle);
                AddRows(RowsPerStep);
            }
        }
        finally
        {
            _fillingRows = false;
        }
    }

    private void AddRows(int count)
    {
        for (; count > 0 && Mods.Count < RowTarget; count--)
        {
            Mods.Add(_listed[Mods.Count]);
        }
    }

    private void TrimRows()
    {
        while (Mods.Count > FirstRows)
        {
            Mods.RemoveAt(Mods.Count - 1);
        }
    }

    private void RefreshStaleFirstPage()
    {
        if (
            _page == 1
            && Volatile.Read(ref _loadCancellation) == null
            && IsFirstPageView
            && _firstPages.TryGetValue(_selectedSource, out CommunityModFirstPage? saved)
            && NeedsRefresh(saved)
        )
        {
            _ = RefreshFirstPageAsync();
        }
    }

    private bool NeedsRefresh(CommunityModFirstPage page)
    {
        TimeSpan age = DateTime.UtcNow - page.SavedUtc;
        return _isOpened ? age > OpenedPageLifetime || !page.Entries[0].IsSafetyChecked : age > ClosedPageLifetime;
    }

    private async Task RefreshFirstPageAsync()
    {
        CancellationTokenSource cancellation = new CancellationTokenSource();
        Cancel(Interlocked.Exchange(ref _loadCancellation, cancellation));
        try
        {
            if (!IsMarketplace)
            {
                _ = LoadCategoriesAsync();
            }
            CommunityModPage page = await BrowsePageAsync(1, cancellation.Token).ConfigureAwait(true);
            if (
                !cancellation.Token.IsCancellationRequested
                && ReferenceEquals(Volatile.Read(ref _loadCancellation), cancellation)
                && KeepFirstPage(page) is { } kept
            )
            {
                DropPrefetch();
                ShowFirstPage(kept);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The saved mod list stays because a newer one could not be loaded: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _loadCancellation, null, cancellation), cancellation))
            {
                StartPrefetch();
            }
            cancellation.Dispose();
        }
    }

    private CommunityModFirstPage? KeepFirstPage(CommunityModPage page)
    {
        if (page.Entries.Count == 0)
        {
            return null;
        }
        CommunityModFirstPage kept = new CommunityModFirstPage
        {
            SavedUtc = DateTime.UtcNow,
            HasMore = page.HasMore,
            Entries = page.Entries,
        };
        string source = _selectedSource;
        _firstPages[source] = kept;
        _ = Task.Run(() => CommunityModPageStore.SavePage(source, kept));
        return kept;
    }

    public void PrepareIcons()
    {
        foreach (CommunityModEntry entry in _listed.Take(FirstRows))
        {
            DynamicRenderSystem.Prefetch(entry.IconUrl, DynamicRenderSystem.FallbackDecodeWidth);
            DynamicRenderSystem.Prefetch(entry.AuthorAvatar, DynamicRenderSystem.FallbackDecodeWidth);
        }
    }

    private async Task RefreshAsync()
    {
        _page = 0;
        _hasMore = false;
        DropPrefetch();
        _listed.Clear();
        Mods.Clear();
        OnPropertyChanged(nameof(HasMore));
        await LoadMoreAsync().ConfigureAwait(true);
    }

    private async Task LoadMoreAsync()
    {
        if (_disposed)
        {
            return;
        }
        CancellationTokenSource cancellation = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _loadCancellation, cancellation);
        Cancel(previous);

        bool current = true;
        IsBusy = true;
        StatusText = string.Format(Strings.Ui_LoadingModsFrom, SourceName);
        try
        {
            int next = _page;
            int added = 0;
            for (int attempt = 0; attempt < MaxEmptyPageSkips && added == 0; attempt++)
            {
                next++;
                CommunityModPage page =
                    await TakePrefetchAsync(next, cancellation.Token).ConfigureAwait(true)
                    ?? await BrowsePageAsync(next, cancellation.Token).ConfigureAwait(true);
                current =
                    !cancellation.Token.IsCancellationRequested && ReferenceEquals(Volatile.Read(ref _loadCancellation), cancellation);
                if (!current)
                {
                    return;
                }
                _page = next;
                _hasMore = page.HasMore;
                if (next == 1 && IsFirstPageView)
                {
                    KeepFirstPage(page);
                }
                HashSet<long> known = new HashSet<long>(_listed.Select(mod => mod.Id));
                foreach (CommunityModEntry entry in page.Entries)
                {
                    if (known.Add(entry.Id))
                    {
                        _listed.Add(entry);
                        added++;
                    }
                }
                FillRows();
                if (!_hasMore)
                {
                    break;
                }
            }
            string hint =
                !IsMarketplace && _searchText.Trim().Length == 1
                    ? "   Type at least " + GameBananaCatalog.MinSearchLength + " characters to search."
                    : "";
            StatusText = (_listed.Count == 0 ? "No Roblox mods matched." : _listed.Count + " Roblox mods shown") + hint;
        }
        catch (OperationCanceledException)
        {
            current = false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The catalog could not be loaded: " + ex.Message);
            current = ReferenceEquals(Volatile.Read(ref _loadCancellation), cancellation);
            if (current)
            {
                StatusText = Strings.Ui_CatalogUnreachable;
            }
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _loadCancellation, null, cancellation), cancellation))
            {
                IsBusy = false;
            }
            if (current)
            {
                OnPropertyChanged(nameof(HasMore));
                OnPropertyChanged(nameof(EmptyVisibility));
                StartPrefetch();
            }
            cancellation.Dispose();
        }
    }

    private string BrowseKey(int page)
    {
        return _selectedSource + "|" + _selectedSort + "|" + string.Join(",", _selectedCategories.Select(static category => category.Id)) + "|" + _searchText.Trim() + "|" + page;
    }

    private void StartPrefetch()
    {
        if (_disposed || !_isOpened || IsMarketplace || !_hasMore || Volatile.Read(ref _loadCancellation) != null)
        {
            return;
        }
        string key = BrowseKey(_page + 1);
        if (_prefetch != null && _prefetchKey == key)
        {
            return;
        }
        DropPrefetch();
        CancellationTokenSource cancellation = new CancellationTokenSource();
        Task<CommunityModPage> prefetch = BrowseSelectedAsync(_page + 1, cancellation.Token);
        _prefetchCancellation = cancellation;
        _prefetchKey = key;
        _prefetch = prefetch;
        _ = ObservePrefetchAsync(prefetch);
    }

    private static async Task ObservePrefetchAsync(Task<CommunityModPage> prefetch)
    {
        try
        {
            await prefetch.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The next page could not be prepared: " + ex.Message);
        }
    }

    private async Task<CommunityModPage?> TakePrefetchAsync(int page, CancellationToken token)
    {
        Task<CommunityModPage>? prefetch = _prefetch;
        bool matches = prefetch != null && _prefetchKey == BrowseKey(page);
        CancellationTokenSource? owner = _prefetchCancellation;
        _prefetch = null;
        _prefetchKey = "";
        _prefetchCancellation = null;
        if (!matches || prefetch == null || owner == null)
        {
            Cancel(owner);
            owner?.Dispose();
            return null;
        }
        try
        {
            using CancellationTokenRegistration link = token.Register(CancelPrefetchOwner, owner);
            return await prefetch.WaitAsync(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            owner.Dispose();
        }
    }

    private static void CancelPrefetchOwner(object? state)
    {
        Cancel(state as CancellationTokenSource);
    }

    private void DropPrefetch()
    {
        CancellationTokenSource? owner = _prefetchCancellation;
        _prefetch = null;
        _prefetchKey = "";
        _prefetchCancellation = null;
        Cancel(owner);
        owner?.Dispose();
    }

    public async Task OpenPackAsync(ModPackInfo pack)
    {
        string source = string.Equals(pack.Source, MarketplaceCatalog.SourceName, StringComparison.OrdinalIgnoreCase)
            ? MarketplaceCatalog.SourceName
            : GameBananaCatalog.SourceName;
        if (!string.Equals(_selectedSource, source, StringComparison.Ordinal))
        {
            SelectedSource = source;
        }
        CommunityModEntry? entry = IsMarketplace
            ? await MarketplaceCatalog.FindAsync(pack.Slug, CancellationToken.None).ConfigureAwait(true)
            : new CommunityModEntry
            {
                Id = pack.Id,
                Name = pack.Name,
                Author = pack.Author,
                IconUrl = pack.IconUrl,
                ProfileUrl = pack.ProfileUrl,
                SourceName = GameBananaCatalog.SourceName,
            };
        if (entry == null)
        {
            OpenExternal(pack.ProfileUrl);
            return;
        }
        await OpenDetailAsync(entry).ConfigureAwait(true);
    }

    public async Task OpenDetailAsync(CommunityModEntry entry)
    {
        if (entry == null || _disposed || IsDetailBusy)
        {
            return;
        }
        CancellationTokenSource cancellation = new CancellationTokenSource();
        Cancel(Interlocked.Exchange(ref _detailCancellation, cancellation));
        IsDetailBusy = true;
        try
        {
            CommunityModEntry? listing = await FindListingAsync(entry, cancellation.Token).ConfigureAwait(true);
            CommunityModEntry? detail =
                listing == null ? null
                : IsMarketplace ? await MarketplaceCatalog.GetDetailAsync(listing, cancellation.Token).ConfigureAwait(true)
                : await GameBananaCatalog.GetDetailAsync(listing, cancellation.Token).ConfigureAwait(true);
            if (cancellation.Token.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _detailCancellation), cancellation))
            {
                return;
            }
            if (detail == null)
            {
                _listed.RemoveAll(listed => listed.Id == entry.Id);
                Mods.Remove(entry);
                StatusText = Strings.Ui_ModHiddenSafety;
                OnPropertyChanged(nameof(EmptyVisibility));
                return;
            }
            DetailParagraphs.Clear();
            IEnumerable<string> lines =
                detail.DetailLines.Count > 0 ? detail.DetailLines : GameBananaCatalog.ToParagraphs(detail.DescriptionHtml);
            foreach (string paragraph in lines)
            {
                DetailParagraphs.Add(paragraph);
            }
            DetailImages.Clear();
            foreach (CommunityModImage image in detail.Images)
            {
                DetailImages.Add(image);
            }
            DetailFiles.Clear();
            foreach (CommunityModFile file in detail.Files)
            {
                if (CommunityModGuard.IsInstallableFile(file))
                {
                    DetailFiles.Add(file);
                }
            }
            SelectedFile = DetailFiles.Count > 0 ? DetailFiles[0] : null;
            SelectedMod = detail;
            OnPropertyChanged(nameof(GalleryVisibility));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The mod page could not be opened: " + ex.Message);
            StatusText = Strings.Ui_ModOpenFailed;
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _detailCancellation, null, cancellation), cancellation))
            {
                IsDetailBusy = false;
            }
            cancellation.Dispose();
        }
    }

    private async Task<CommunityModEntry?> FindListingAsync(CommunityModEntry entry, CancellationToken token)
    {
        if (entry.IsSafetyChecked)
        {
            return entry;
        }
        CommunityModEntry? current = _firstPages.GetValueOrDefault(_selectedSource)?.Entries.Find(candidate => candidate.Id == entry.Id);
        if (current is { IsSafetyChecked: true })
        {
            return current;
        }
        return IsMarketplace ? await MarketplaceCatalog.FindAsync(entry.Slug, token).ConfigureAwait(true) : entry;
    }

    private Task InstallManagedAsync()
    {
        return InstallAsync(CommunityModInstallTarget.ManagedMods);
    }

    private Task InstallFleasionAsync()
    {
        return InstallAsync(CommunityModInstallTarget.Fleasion);
    }

    private Task InstallAsync(CommunityModInstallTarget target)
    {
        CommunityModEntry? entry = SelectedMod;
        CommunityModFile? file = SelectedFile;
        if (entry == null || file == null || IsInstalling)
        {
            return Task.CompletedTask;
        }
        CommunityModVerdict verdict = CommunityModGuard.InspectFile(file);
        if (!verdict.Allowed)
        {
            Report("Blocked: " + verdict.Reason, 1.0, HoldMilliseconds);
            return Task.CompletedTask;
        }
        CancellationTokenSource cancellation = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _installCancellation, cancellation, null) != null)
        {
            cancellation.Dispose();
            return Task.CompletedTask;
        }
        ExtensionViewModel.RegisterCancelAction(CancelActiveInstall);
        RaiseInstallingChanged();
        _ = RunInstallAsync(entry, file, target, cancellation);
        return Task.CompletedTask;
    }

    private static async Task RunInstallAsync(
        CommunityModEntry entry,
        CommunityModFile file,
        CommunityModInstallTarget target,
        CancellationTokenSource cancellation
    )
    {
        Progress<string> progress = new Progress<string>(message => Report(message, -1.0, 0));
        try
        {
            CancellationToken token = cancellation.Token;
            string result = await Task.Run(
                    () =>
                        MarketplaceCatalog.IsMarketplaceUrl(file.DownloadUrl)
                            ? MarketplaceCatalog.InstallAsync(entry, file, progress, token)
                            : GameBananaCatalog.InstallAsync(entry, file, progress, token, target),
                    token
                )
                .ConfigureAwait(true);
            string message;
            if (result.StartsWith(FleasionModInstaller.ResultPrefix, StringComparison.Ordinal))
            {
                message = FleasionModInstaller.IsInstalled
                    ? entry.Name + " was installed and enabled in Fleasion. Restart Fleasion if it is already open."
                    : entry.Name + " was installed and enabled in Fleasion. Turn on Fleasion in Extensions before launching Roblox.";
            }
            else
            {
                message = entry.Name + " was verified, placed into the Roblox layout and enabled in My Mods. Relaunch Roblox to see it.";
            }
            List<string> conflicts = result.StartsWith(FleasionModInstaller.ResultPrefix, StringComparison.Ordinal)
                ? []
                : [.. ManagedModStore.DescribeConflicts(result)];
            if (conflicts.Count > 0)
            {
                Voidstrap.Utility.AppNotifications.RecordInfo(
                    "mods:conflicts",
                    entry.Name + " may overwrite other mods",
                    "It replaces files that these enabled mods also replace: "
                        + string.Join(", ", conflicts)
                        + ". Overlapping mods can make Roblox look or behave oddly, but this cannot crash Voidstrap."
                );
            }
            Report(message, 1.0, HoldMilliseconds);
            InstallCompleted?.Invoke(null, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            Report("The install was cancelled.", 1.0, HoldMilliseconds);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "Install failed for " + entry.Id + ": " + ex.Message);
            Report(
                ex is System.Net.Http.HttpRequestException or TimeoutException or IOException
                    ? "The download failed. Check your connection and try again."
                    : "Blocked: " + ex.Message,
                1.0,
                HoldMilliseconds
            );
        }
        finally
        {
            if (ReferenceEquals(Volatile.Read(ref _installCancellation), cancellation))
            {
                Interlocked.Exchange(ref _installCancellation, null);
            }
            ExtensionViewModel.UnregisterCancelAction(CancelActiveInstall);
            cancellation.Dispose();
            InstallingChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    public static void CancelActiveInstall()
    {
        Cancel(Volatile.Read(ref _installCancellation));
    }

    private static void Report(string message, double fraction, int holdMilliseconds)
    {
        ExtensionViewModel.ReportProgress(message, fraction, true);
        if (holdMilliseconds <= 0)
        {
            return;
        }
        _ = HideAfterAsync(holdMilliseconds);
    }

    private static async Task HideAfterAsync(int holdMilliseconds)
    {
        await Task.Delay(holdMilliseconds).ConfigureAwait(true);
        if (Volatile.Read(ref _installCancellation) == null)
        {
            ExtensionViewModel.ReportProgress("", -1.0, false);
        }
    }

    private void RaiseInstallingChanged()
    {
        OnPropertyChanged(nameof(IsInstalling));
        OnPropertyChanged(nameof(CanInstall));
    }

    private void OnInstallingChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        RaiseInstallingChanged();
    }

    private void OnInstallCompleted(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        ManagedModsChanged?.Invoke(this, EventArgs.Empty);
    }

    public static event EventHandler? InstallingChanged;

    public static event EventHandler? InstallCompleted;

    public event EventHandler? ManagedModsChanged;

    private void CloseDetail()
    {
        Cancel(Interlocked.Exchange(ref _detailCancellation, null));
        IsDetailBusy = false;
        SelectedMod = null;
        SelectedFile = null;
        DetailFiles.Clear();
        DetailImages.Clear();
        DetailParagraphs.Clear();
    }

    private void ClearCategory()
    {
        if (_selectedCategories.Count == 0)
        {
            return;
        }
        foreach (CommunityModCategory selectedCategory in _selectedCategories)
            selectedCategory.IsSelected = false;
        _selectedCategories.Clear();
        CategoriesChanged();
    }

    public static void OpenEntryPage(CommunityModEntry entry)
    {
        OpenExternal(entry.ProfileUrl);
    }

    private void OpenModPage()
    {
        OpenExternal(SelectedMod?.ProfileUrl);
    }

    private static void OpenExternal(string? url)
    {
        if (!CommunityModGuard.IsTrustedUrl(url))
        {
            return;
        }
        if (!Voidstrap.Utility.PlatformShell.TryOpenUrl(url))
        {
            App.Logger.WriteWarning(LogIdent, "The link could not be opened: " + url);
        }
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounce.Stop();
        if (_disposed)
        {
            return;
        }
        _ = ShowViewAsync();
    }

    private static void Cancel(CancellationTokenSource? source)
    {
        if (source == null)
        {
            return;
        }
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    public void CancelTransientOperations()
    {
        InstallingChanged -= OnInstallingChanged;
        InstallCompleted -= OnInstallCompleted;
        _searchDebounce.Stop();
        CancellationTokenSource? interruptedLoad = Interlocked.Exchange(ref _loadCancellation, null);
        if (interruptedLoad != null)
        {
            _hasLoaded = false;
            StatusText = string.Empty;
        }
        Cancel(interruptedLoad);
        Cancel(Interlocked.Exchange(ref _detailCancellation, null));
        DropPrefetch();
        IsBusy = false;
        IsDetailBusy = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _searchDebounce.Stop();
        _searchDebounce.Tick -= OnSearchDebounceTick;
        InstallingChanged -= OnInstallingChanged;
        InstallCompleted -= OnInstallCompleted;
        Cancel(Interlocked.Exchange(ref _loadCancellation, null));
        Cancel(Interlocked.Exchange(ref _detailCancellation, null));
        DropPrefetch();
        GC.SuppressFinalize(this);
    }
}
