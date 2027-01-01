using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

[INotifyPropertyChanged]
public partial class RoReviewControl : UserControl
{
    public static readonly DependencyProperty PlaceIdProperty = DependencyProperty.Register(
        nameof(PlaceId),
        typeof(long),
        typeof(RoReviewControl),
        new PropertyMetadata(0L, OnGameChanged)
    );

    public static readonly DependencyProperty UniverseIdProperty = DependencyProperty.Register(
        nameof(UniverseId),
        typeof(long),
        typeof(RoReviewControl),
        new PropertyMetadata(0L, OnGameChanged)
    );

    private const int PageSize = 20;

    private const int FirstReviews = 5;

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(10);

    private List<RoReviewEntry> _reviews = new();
    private CancellationTokenSource? _refreshCts;
    private long _universeId;
    private long _placeId;
    private int _gameVersion;
    private int _pageLimit = PageSize;
    private bool _placeKnown;
    private bool _active;
    private bool _refreshQueued;

    [ObservableProperty]
    private RoReviewRating _rating = new(0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSummary), nameof(ShowMore), nameof(IsLoading), nameof(IsEmpty))]
    private bool _hasGame;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsEmpty))]
    private bool _hasData;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSummary), nameof(IsLoading), nameof(IsEmpty))]
    private bool _loadFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int _reviewCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMore))]
    private bool _hasMore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftLength))]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    private string _draft = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    private bool _isSubmitting;

    [ObservableProperty]
    private string _errorText = string.Empty;

    [ObservableProperty]
    private string _accountText = string.Empty;

    [ObservableProperty]
    private string? _avatarUrl;

    [ObservableProperty]
    private bool _canSignIn;

    public RoReviewControl()
    {
        InitializeComponent();
        Body.DataContext = this;
    }

    public long PlaceId
    {
        get => (long)GetValue(PlaceIdProperty);
        set => SetValue(PlaceIdProperty, value);
    }

    public long UniverseId
    {
        get => (long)GetValue(UniverseIdProperty);
        set => SetValue(UniverseIdProperty, value);
    }

    public ObservableCollection<RoReviewEntry> Reviews { get; } = new();

    public bool ShowSummary => HasGame && !LoadFailed;

    public bool ShowMore => HasGame && HasMore;

    public bool IsLoading => HasGame && !HasData && !LoadFailed;

    public bool IsEmpty => !IsLoading && !LoadFailed && ReviewCount == 0;

    public string DraftLength => Draft.Length == 0 ? string.Empty : RoReviewService.FormatLength(Draft);

    private bool CanSubmit => !IsSubmitting && _placeKnown && RoReviewService.IsValidReviewContent(Draft);

    private static string ViewerName => RoReviewService.SessionUsername is { Length: > 0 } name ? name : Strings.Ui_Session_You;

    public void SetGame(long universeId, long placeId)
    {
        UniverseId = universeId;
        PlaceId = placeId;
    }

    private static void OnGameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((RoReviewControl)d).QueueRefresh();

    private void OnLoaded(object sender, RoutedEventArgs e) => SetActive(IsVisible);

    private void OnUnloaded(object sender, RoutedEventArgs e) => SetActive(false);

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => SetActive(IsVisible);

    private void OnAuthenticationChanged() => Dispatcher.BeginInvoke(ApplyAuthentication);

    private void OnAuthStateChanged() => Dispatcher.BeginInvoke(RefreshAccount);

    private void OnReviewsUpdated(RoReviewData data) => Dispatcher.BeginInvoke(() => Apply(data));

    private void OnReviewChanged(RoReviewEntry review, string? content) => Dispatcher.BeginInvoke(() => ApplyChange(review, content));

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(RefreshTexts);

    private void SetActive(bool active)
    {
        if (_active == active)
            return;
        _active = active;
        if (active)
        {
            RoReviewService.AuthenticationChanged += OnAuthenticationChanged;
            RoReviewService.AuthStateChanged += OnAuthStateChanged;
            RoReviewService.ReviewsUpdated += OnReviewsUpdated;
            RoReviewService.ReviewChanged += OnReviewChanged;
            LocalizedStrings.Instance.PropertyChanged += OnLanguageChanged;
            ApplyViewer();
            RefreshTexts();
            QueueRefresh();
        }
        else
        {
            RoReviewService.AuthenticationChanged -= OnAuthenticationChanged;
            RoReviewService.AuthStateChanged -= OnAuthStateChanged;
            RoReviewService.ReviewsUpdated -= OnReviewsUpdated;
            RoReviewService.ReviewChanged -= OnReviewChanged;
            LocalizedStrings.Instance.PropertyChanged -= OnLanguageChanged;
            StopRefresh();
        }
    }

    private void QueueRefresh()
    {
        if (_refreshQueued)
            return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, Refresh);
    }

    private void Refresh()
    {
        _refreshQueued = false;
        StopRefresh();
        ApplyGame();
        if (!HasGame)
            return;
        _refreshCts = new CancellationTokenSource();
        if (!_active)
        {
            _ = PrefetchAsync(UniverseId, PlaceId, _refreshCts.Token);
            return;
        }
        _ = RoReviewService.TrySilentSignInAsync();
        _ = RefreshLoopAsync(_refreshCts.Token);
    }

    internal static async Task<IReadOnlyList<string>> PrefetchAsync(long universeId, long placeId, CancellationToken token)
    {
        try
        {
            (long startPlaceId, _) = await ResolvePlaceAsync(universeId, placeId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await RoReviewService.PrefetchAsync(startPlaceId).ConfigureAwait(false);
            return RoReviewService.GetRecent(startPlaceId)?.Reviews.Take(PageSize).Select(static review => review.AvatarUrl).OfType<string>().ToList() ?? [];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
    }

    private void StopRefresh()
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = null;
    }

    private void ApplyGame()
    {
        HasGame = PlaceId > 0 || UniverseId > 0;
        if (!HasGame)
            return;
        bool sameGame = UniverseId > 0 && _universeId > 0 ? UniverseId == _universeId : PlaceId > 0 && PlaceId == _placeId;
        if (!sameGame)
            ResetState();
        if (!sameGame || (_universeId <= 0 && UniverseId > 0))
        {
            _universeId = UniverseId;
            SetPlaceKnown(false);
        }
        _placeId = PlaceId;
    }

    private void ResetState()
    {
        _gameVersion++;
        ShowPlace(0);
        IsSubmitting = false;
        Draft = string.Empty;
        ErrorText = string.Empty;
    }

    private void ShowPlace(long placeId)
    {
        _pageLimit = PageSize;
        _reviews.Clear();
        ShowPage();
        HasData = false;
        LoadFailed = false;
        Rating = new RoReviewRating(placeId);
    }

    private void SetPlaceKnown(bool known)
    {
        _placeKnown = known;
        SubmitCommand.NotifyCanExecuteChanged();
    }

    private async Task RefreshLoopAsync(CancellationToken token)
    {
        const string LOG_IDENT = "RoReviewControl::RefreshLoopAsync";

        try
        {
            while (!token.IsCancellationRequested)
            {
                await LoadAsync(token);
                await Task.Delay(RefreshInterval, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Refreshing the reviews stopped: " + ex.Message);
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        const string LOG_IDENT = "RoReviewControl::LoadAsync";

        if (!_placeKnown)
        {
            (long placeId, bool known) = await ResolvePlaceAsync(_universeId, _placeId, token);
            token.ThrowIfCancellationRequested();
            if (placeId != Rating.PlaceId)
                ShowPlace(placeId);
            SetPlaceKnown(known && placeId > 0);
        }
        if (!HasData && RoReviewService.GetRecent(Rating.PlaceId) is { } recent)
        {
            Show(recent);
            ApplyViewer();
        }
        RoReviewData? data = await RoReviewService.FetchReviewsAsync(Rating.PlaceId, token);
        token.ThrowIfCancellationRequested();
        if (data != null)
        {
            Apply(data);
        }
        else if (!HasData && !LoadFailed)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not load the reviews of place " + Rating.PlaceId.ToString(CultureInfo.InvariantCulture));
            LoadFailed = true;
        }
    }

    private static async Task<(long PlaceId, bool Known)> ResolvePlaceAsync(long universeId, long placeId, CancellationToken token)
    {
        const string LOG_IDENT = "RoReviewControl::ResolvePlaceAsync";

        if (universeId <= 0)
            return (placeId, true);
        if (UniverseDetails.TryGetRootPlaceId(universeId, out long startPlaceId))
            return (startPlaceId, true);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(LookupTimeout);
        try
        {
            startPlaceId = await UniverseDetails.GetRootPlaceIdAsync(universeId, timeout.Token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            string reason = ex is OperationCanceledException ? "Roblox did not answer in time" : ex.Message;
            App.Logger.WriteWarning(LOG_IDENT, "Could not resolve the start place: " + reason);
            return (placeId, false);
        }
        return (startPlaceId > 0 ? startPlaceId : placeId, true);
    }

    private void Apply(RoReviewData data)
    {
        if (data.PlaceId != Rating.PlaceId || !RoReviewService.IsCurrent(data))
            return;
        Show(data);
    }

    private void Show(RoReviewData data)
    {
        Rating.Load(data.Rating);
        MergeReviews(data.Reviews);
        if (Reviews.Count == 0 && _reviews.Count > FirstReviews)
        {
            _pageLimit = FirstReviews;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, FillPage);
        }
        ShowPage();
        HasData = true;
        LoadFailed = false;
        RefreshAccount();
    }

    private void FillPage()
    {
        if (_pageLimit >= PageSize)
            return;
        _pageLimit = Math.Min(PageSize, _pageLimit + FirstReviews);
        ShowPage();
        if (HasMore)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, FillPage);
    }

    private void MergeReviews(List<RoReviewEntry> snapshot)
    {
        Dictionary<string, RoReviewEntry> known = _reviews.ToDictionary(entry => entry.Id);
        List<RoReviewEntry> merged = new();
        foreach (RoReviewEntry updated in snapshot.DistinctBy(entry => entry.Id))
        {
            if (known.Remove(updated.Id, out RoReviewEntry? review))
                review.Merge(updated);
            else
                review = updated.Clone();
            merged.Add(review);
        }
        merged.AddRange(known.Values.Where(IsUnfinished));
        _reviews = merged.OrderByDescending(entry => entry.UnixTime).ThenBy(entry => entry.Id, StringComparer.Ordinal).ToList();
    }

    private static bool IsUnfinished(RoReviewEntry review) => review.IsEditing || (review.IsConfirmingDelete && !review.IsBusy);

    private void ShowPage()
    {
        int lastShown = _reviews.FindLastIndex(Reviews.Contains);
        List<RoReviewEntry> page = _reviews.Take(Math.Max(_pageLimit, lastShown + 1)).ToList();
        foreach (RoReviewEntry gone in Reviews.Except(page).ToList())
            Reviews.Remove(gone);
        for (int index = 0; index < page.Count; index++)
        {
            int shownAt = Reviews.IndexOf(page[index]);
            if (shownAt < 0)
                Reviews.Insert(index, page[index]);
            else if (shownAt != index)
                Reviews.Move(shownAt, index);
        }
        ReviewCount = _reviews.Count;
        HasMore = _reviews.Count > page.Count;
    }

    private void ApplyChange(RoReviewEntry changed, string? content)
    {
        RoReviewEntry? review = _reviews.Find(entry => entry.Id == changed.Id);
        if (review == null)
            return;
        if (content != null)
        {
            review.ApplyEdit(content, changed.Mentions);
            return;
        }
        _reviews.Remove(review);
        ShowPage();
    }

    private void ApplyAuthentication()
    {
        ApplyViewer();
        if (RoReviewService.IsAuthenticated)
            ClearErrors();
        RefreshAccount();
        QueueRefresh();
    }

    private void ApplyViewer()
    {
        long viewerId = RoReviewService.SessionUserId;
        Rating.RefreshViewer();
        foreach (RoReviewEntry review in _reviews)
            review.SetViewer(viewerId);
    }

    private void ClearErrors()
    {
        ErrorText = string.Empty;
        Rating.ErrorText = string.Empty;
        foreach (RoReviewEntry review in _reviews)
            review.ClearErrors();
    }

    private void RefreshAccount()
    {
        bool signedIn = RoReviewService.IsAuthenticated;
        bool signingIn = !signedIn && RoReviewService.IsAuthenticating;
        CanSignIn = !signedIn && !signingIn;
        AccountText = signedIn ? ViewerName : signingIn ? Strings.Ui_Session_SigningIn : string.Empty;
        AvatarUrl = RoReviewService.GetCachedAvatar(RoReviewService.SessionUserId);
    }

    private void RefreshTexts()
    {
        foreach (RoReviewEntry review in _reviews)
            review.RefreshTime();
        OnPropertyChanged(nameof(DraftLength));
        RefreshAccount();
    }

    [RelayCommand(AllowConcurrentExecutions = true, CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync()
    {
        int version = _gameVersion;
        long placeId = Rating.PlaceId;
        string content = RoReviewService.NormalizeReviewContent(Draft);
        ErrorText = string.Empty;
        IsSubmitting = true;
        RoReviewResult result = await RoReviewService.SubmitReviewAsync(placeId, content);
        if (version != _gameVersion)
            return;
        IsSubmitting = false;
        if (!result.Ok)
        {
            ErrorText = result.Error;
            return;
        }
        Draft = string.Empty;
        RoReviewData? data = await RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
        if (placeId != Rating.PlaceId)
            return;
        if (data != null)
            Apply(data);
        else
            AddLocalReview(placeId, content);
    }

    private void AddLocalReview(long placeId, string content)
    {
        long viewerId = RoReviewService.SessionUserId;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        RoReviewEntry review = new(placeId, "temp_" + now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), viewerId)
        {
            AuthorName = ViewerName,
            AvatarUrl = RoReviewService.GetCachedAvatar(viewerId),
            Content = content,
            UnixTime = now.ToUnixTimeSeconds(),
        };
        review.SetViewer(viewerId);
        _reviews.Insert(0, review);
        ShowPage();
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        int version = _gameVersion;
        ErrorText = string.Empty;
        RoReviewResult result = await RoReviewService.EnsureSignedInAsync();
        if (version == _gameVersion)
            ErrorText = result.Error;
    }

    [RelayCommand]
    private void Retry()
    {
        LoadFailed = false;
        QueueRefresh();
    }

    [RelayCommand]
    private void LoadMore()
    {
        _pageLimit = Reviews.Count + PageSize;
        ShowPage();
    }

    private void DraftBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            return;
        e.Handled = true;
        if (SubmitCommand.CanExecute(null))
            SubmitCommand.Execute(null);
    }

    private void RoReviewLink_Click(object sender, RoutedEventArgs e) => Utilities.OpenWebLink("https://github.com/Hermivore8151/RoReview");
}
