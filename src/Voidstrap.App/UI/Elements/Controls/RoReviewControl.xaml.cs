using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

public partial class RoReviewControl : UserControl
{
    public static readonly DependencyProperty PlaceIdProperty = DependencyProperty.Register(
        nameof(PlaceId),
        typeof(long),
        typeof(RoReviewControl),
        new PropertyMetadata(0L, OnPlaceIdChanged)
    );

    public static readonly DependencyProperty UniverseIdProperty = DependencyProperty.Register(
        nameof(UniverseId),
        typeof(long),
        typeof(RoReviewControl),
        new PropertyMetadata(0L, OnUniverseIdChanged)
    );

    public static readonly DependencyProperty GameNameProperty = DependencyProperty.Register(
        nameof(GameName),
        typeof(string),
        typeof(RoReviewControl),
        new PropertyMetadata(string.Empty, OnGameNameChanged)
    );

    private static readonly TimeSpan ReloadFreshWindow = TimeSpan.FromSeconds(30);

    private readonly ObservableCollection<RoReviewService.ReviewEntry> _reviews = new();
    private readonly Dictionary<string, long> _reviewMutationVersions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? Vote, int Up, int Down)> _reviewVoteBaselines = new(StringComparer.Ordinal);
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _lifetimeCts;
    private long _activePlaceId;
    private DateTime _lastLoadedAtUtc;
    private string? _userVote;
    private int _upCount;
    private int _downCount;
    private int _reviewCount;
    private bool _hasData;
    private bool _loadFailed;
    private bool _reloadQueued;
    private bool _submitting;
    private bool _subscribed;
    private bool _isUnloaded;
    private bool _signInBusy;
    private bool _profileVotePending;
    private string? _profileVoteBaseline;
    private int _profileUpBaseline;
    private int _profileDownBaseline;
    private long _profileVoteVersion;
    private long _reviewMutationSequence;
    private long _observedSessionUserId = RoReviewService.SessionUserId;
    private long _submitGeneration;
    private RoReviewService.ReviewEntry? _pendingSubmitEntry;

    public RoReviewControl()
    {
        InitializeComponent();
        ReviewList.ItemsSource = _reviews;
        Loaded += OnControlLoaded;
        Unloaded += OnControlUnloaded;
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

    public string GameName
    {
        get => (string)GetValue(GameNameProperty);
        set => SetValue(GameNameProperty, value);
    }

    private static void OnPlaceIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RoReviewControl control && (long)e.NewValue > 0)
            control.QueueReload();
    }

    private static void OnUniverseIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RoReviewControl control && (long)e.NewValue > 0 && control.PlaceId <= 0)
            control.QueueReload();
    }

    private static void OnGameNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RoReviewControl control)
            return;
        if (e.NewValue is string { Length: > 0 } name)
            control.GameNameText.Text = name;
    }

    public void SetGame(long universeId, long placeId, string? gameName = null)
    {
        if (!string.IsNullOrWhiteSpace(gameName))
        {
            GameNameText.Text = gameName;
            HeaderPanel.Visibility = Visibility.Visible;
        }
        if (universeId > 0)
            UniverseId = universeId;
        if (placeId > 0)
            PlaceId = placeId;
        QueueReload();
    }

    private void QueueReload()
    {
        if (_reloadQueued || !IsLoaded || _isUnloaded)
            return;
        _reloadQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, RunQueuedReload);
    }

    private void RunQueuedReload()
    {
        _reloadQueued = false;
        _ = ReloadAsync();
    }

    private void OnControlLoaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = false;
        if (_lifetimeCts == null)
        {
            _lifetimeCts = new CancellationTokenSource();
            _ = RunLivePollingLoopAsync(_lifetimeCts.Token);
        }
        if (!_subscribed)
        {
            RoReviewService.AuthenticationChanged += OnAuthChanged;
            RoReviewService.AuthStateChanged += OnAuthStateChanged;
            RoReviewService.ReviewsUpdated += OnReviewsUpdated;
            _subscribed = true;
        }
        if (_observedSessionUserId != RoReviewService.SessionUserId)
            ApplyAuthChange();
        RefreshAuthStatus();
        _ = RoReviewService.TrySilentSignInAsync();
        _ = ReloadAsync();
    }

    private void OnControlUnloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        if (_subscribed)
        {
            RoReviewService.AuthenticationChanged -= OnAuthChanged;
            RoReviewService.AuthStateChanged -= OnAuthStateChanged;
            RoReviewService.ReviewsUpdated -= OnReviewsUpdated;
            _subscribed = false;
        }
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
    }

    private void OnReviewsUpdated(long placeId, RoReviewService.ReviewData data)
    {
        if (placeId != _activePlaceId)
            return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_isUnloaded && placeId == _activePlaceId)
                ApplyReviewData(data);
        });
    }

    private void OnAuthStateChanged()
    {
        _ = Dispatcher.BeginInvoke(RefreshAuthStatus);
    }

    private void RefreshAuthStatus()
    {
        bool signingIn = _signInBusy || RoReviewService.IsAuthenticating;
        bool signedIn = RoReviewService.IsAuthenticated;
        AuthStatus.Text = signingIn ? Strings.Ui_Session_SigningIn : string.Empty;
        AuthStatus.Visibility = signingIn ? Visibility.Visible : Visibility.Collapsed;
        SignInButton.Visibility = !signingIn && !signedIn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMessage(string message)
    {
        MessageText.Text = message;
        MessageText.Visibility = Visibility.Visible;
    }

    private void ClearMessage()
    {
        MessageText.Text = string.Empty;
        MessageText.Visibility = Visibility.Collapsed;
    }

    private void UpdateEmptyState()
    {
        bool empty = _reviews.Count == 0;
        LoadingRing.Visibility = empty && _activePlaceId > 0 && !_hasData && !_loadFailed ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = empty && (_hasData || _loadFailed) ? Visibility.Visible : Visibility.Collapsed;
        NoReviewsText.Visibility = _loadFailed ? Visibility.Collapsed : Visibility.Visible;
        LoadFailedText.Visibility = _loadFailed ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsMine(RoReviewService.ReviewEntry entry, long myId) => myId > 0 && entry.AuthorId == myId;

    private void ApplyReviewData(RoReviewService.ReviewData data)
    {
        if (data.SessionGeneration != RoReviewService.SessionGeneration)
            return;

        _hasData = true;
        _loadFailed = false;
        _lastLoadedAtUtc = DateTime.UtcNow;
        if (!_profileVotePending)
        {
            _userVote = data.UserVote;
            _upCount = data.UpCount;
            _downCount = data.DownCount;
        }
        _reviewCount = data.ReviewCount + (_pendingSubmitEntry != null && _reviews.Contains(_pendingSubmitEntry) ? 1 : 0);
        UpdateRatingDisplay();

        long myId = data.SessionUserId;
        Dictionary<string, RoReviewService.ReviewEntry> incoming = new(StringComparer.Ordinal);
        foreach (RoReviewService.ReviewEntry r in data.Reviews)
            incoming[r.Id] = r;

        for (int i = _reviews.Count - 1; i >= 0; i--)
        {
            RoReviewService.ReviewEntry existing = _reviews[i];
            if (ReferenceEquals(existing, _pendingSubmitEntry))
                continue;
            if (!incoming.TryGetValue(existing.Id, out RoReviewService.ReviewEntry? updated))
            {
                if (!_reviewMutationVersions.ContainsKey(existing.Id))
                    _reviews.RemoveAt(i);
                continue;
            }
            if (!_reviewMutationVersions.ContainsKey(existing.Id))
            {
                existing.UpCount = updated.UpCount;
                existing.DownCount = updated.DownCount;
                existing.UserVote = updated.UserVote;
            }
            existing.AuthorId = updated.AuthorId;
            existing.AuthorName = updated.AuthorName;
            existing.Content = updated.Content;
            existing.CreatedAt = updated.CreatedAt;
            existing.UnixTime = updated.UnixTime;
            if (!string.IsNullOrEmpty(updated.AvatarUrl))
                existing.AvatarUrl = updated.AvatarUrl;
            existing.CanDelete = IsMine(existing, myId);
            existing.RefreshRating();
        }

        HashSet<string> shown = new(_reviews.Select(static r => r.Id), StringComparer.Ordinal);
        for (int i = 0; i < data.Reviews.Count && i < 50; i++)
        {
            RoReviewService.ReviewEntry item = data.Reviews[i];
            if (shown.Contains(item.Id) || _reviewMutationVersions.ContainsKey(item.Id))
                continue;
            RoReviewService.ReviewEntry copy = item.Clone();
            copy.CanDelete = IsMine(copy, myId);
            _reviews.Insert(Math.Min(i, _reviews.Count), copy);
            shown.Add(copy.Id);
        }

        UpdateEmptyState();
    }

    private void OnAuthChanged()
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_isUnloaded)
                return;
            ApplyAuthChange();
            RefreshAuthStatus();
            if (!RoReviewService.IsAuthenticated)
                _ = RoReviewService.TrySilentSignInAsync();
            long placeId = _activePlaceId;
            if (placeId > 0)
                _ = RoReviewService.FetchReviewsAsync(placeId, _lifetimeCts?.Token ?? CancellationToken.None);
        });
    }

    private void ApplyAuthChange()
    {
        long myId = RoReviewService.SessionUserId;
        bool sessionAdded = _observedSessionUserId == 0 && myId > 0;
        bool sessionChanged = _observedSessionUserId > 0 && myId != _observedSessionUserId;
        _observedSessionUserId = myId;

        if (sessionChanged)
        {
            _profileVoteVersion++;
            if (_profileVotePending)
            {
                _upCount = _profileUpBaseline;
                _downCount = _profileDownBaseline;
            }
            _profileVotePending = false;
            _profileVoteBaseline = null;
            _reviewMutationSequence++;
            foreach (RoReviewService.ReviewEntry review in _reviews)
            {
                if (_reviewVoteBaselines.TryGetValue(review.Id, out (string? Vote, int Up, int Down) baseline))
                {
                    review.UpCount = baseline.Up;
                    review.DownCount = baseline.Down;
                }
                review.UserVote = null;
                review.RefreshRating();
            }
            _reviewMutationVersions.Clear();
            _reviewVoteBaselines.Clear();
            _userVote = null;
        }

        string? myName = RoReviewService.SessionUsername;
        foreach (RoReviewService.ReviewEntry review in _reviews)
        {
            if (sessionAdded && ReferenceEquals(_pendingSubmitEntry, review))
            {
                review.AuthorId = myId;
                review.AuthorName = string.IsNullOrWhiteSpace(myName) ? Strings.Ui_Session_You : myName;
            }
            review.CanDelete = RoReviewService.IsServerReviewId(review.Id) && IsMine(review, myId);
        }
        UpdateRatingDisplay();
    }

    private async Task ReloadAsync(bool force = false)
    {
        if (_isUnloaded)
            return;

        long targetPlaceId = PlaceId;
        if (targetPlaceId <= 0 && UniverseId > 0)
            targetPlaceId = await ResolveRootPlaceAsync(UniverseId);
        if (_isUnloaded)
            return;

        if (targetPlaceId <= 0)
        {
            if (_activePlaceId != 0)
            {
                _activePlaceId = 0;
                ResetPanelState();
            }
            return;
        }

        bool samePlace = targetPlaceId == _activePlaceId;
        bool fresh = _hasData && DateTime.UtcNow - _lastLoadedAtUtc < ReloadFreshWindow;
        if (!force && samePlace && (_loadCts != null || fresh))
            return;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts?.Token ?? CancellationToken.None);
        _loadCts = cts;
        if (!samePlace)
        {
            _activePlaceId = targetPlaceId;
            ResetPanelState();
        }
        await LoadReviewsAsync(targetPlaceId, cts);
    }

    private static async Task<long> ResolveRootPlaceAsync(long universeId)
    {
        const string LOG_IDENT = "RoReviewControl::ResolveRootPlaceAsync";

        UniverseDetails? cached = UniverseDetails.LoadFromCache(universeId);
        if (cached?.Data != null && cached.Data.RootPlaceId > 0)
            return cached.Data.RootPlaceId;
        try
        {
            string json = await Voidstrap.Utility.Http.GetString("https://games.roblox.com/v1/games?universeIds=" + universeId.ToString(CultureInfo.InvariantCulture));
            using JsonDocument doc = JsonDocument.Parse(json);
            if (
                doc.RootElement.TryGetProperty("data", out JsonElement arr)
                && arr.ValueKind == JsonValueKind.Array
                && arr.GetArrayLength() > 0
                && arr[0].TryGetProperty("rootPlaceId", out JsonElement rootPlaceEl)
                && rootPlaceEl.TryGetInt64(out long rootPlace)
            )
                return rootPlace;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "Could not resolve the start place: " + ex.Message);
        }
        return 0;
    }

    private void ResetPanelState()
    {
        _profileVoteVersion++;
        _profileVotePending = false;
        _reviewMutationSequence++;
        _reviewMutationVersions.Clear();
        _reviewVoteBaselines.Clear();
        _submitGeneration++;
        _submitting = false;
        SubmitButton.IsEnabled = true;
        if (_pendingSubmitEntry != null && string.IsNullOrEmpty(ReviewInput.Text))
            ReviewInput.Text = _pendingSubmitEntry.Content;
        _pendingSubmitEntry = null;
        _reviews.Clear();
        _userVote = null;
        _upCount = 0;
        _downCount = 0;
        _reviewCount = 0;
        _hasData = false;
        _loadFailed = false;
        _lastLoadedAtUtc = default;
        ClearMessage();
        UpdateRatingDisplay();
        UpdateEmptyState();
    }

    private async Task RunLivePollingLoopAsync(CancellationToken ct)
    {
        const string LOG_IDENT = "RoReviewControl::RunLivePollingLoopAsync";

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(8), ct);
                long placeId = _activePlaceId;
                if (placeId > 0 && _loadCts == null)
                    await RoReviewService.FetchReviewsAsync(placeId, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Live poll error: " + ex.Message);
            }
        }
    }

    private async Task LoadReviewsAsync(long placeId, CancellationTokenSource cts)
    {
        const string LOG_IDENT = "RoReviewControl::LoadReviewsAsync";

        CancellationToken ct = cts.Token;
        _loadFailed = false;
        UpdateEmptyState();
        App.Logger.WriteLine(LOG_IDENT, "Loading place " + placeId.ToString(CultureInfo.InvariantCulture));

        RoReviewService.ReviewData? result = await RoReviewService.FetchReviewsAsync(placeId, ct);
        if (ReferenceEquals(_loadCts, cts))
        {
            _loadCts = null;
            cts.Dispose();
        }
        if (ct.IsCancellationRequested || _isUnloaded || placeId != _activePlaceId)
            return;

        if (result == null)
        {
            App.Logger.WriteLine(LOG_IDENT, "Reviews could not be loaded for place " + placeId.ToString(CultureInfo.InvariantCulture));
            if (!_hasData)
                _loadFailed = true;
            UpdateEmptyState();
            return;
        }

        App.Logger.WriteLine(LOG_IDENT, "Showing " + result.ReviewCount + " reviews for place " + placeId.ToString(CultureInfo.InvariantCulture));
        ApplyReviewData(result);
    }

    private async Task<bool> EnsureSignedInAsync(RoReviewService.MutationContext context)
    {
        if (RoReviewService.IsAuthenticated)
            return true;
        _signInBusy = true;
        RefreshAuthStatus();
        RoReviewSignIn result;
        try
        {
            result = await RoReviewService.EnsureSignedInAsync(context);
        }
        finally
        {
            _signInBusy = false;
            RefreshAuthStatus();
        }
        if (result == RoReviewSignIn.SignedIn)
            return true;
        ShowMessage(result == RoReviewSignIn.NoAccount ? Strings.Ui_Session_RoReviewNeedsAccount : Strings.Ui_Session_RoReviewFailed);
        return false;
    }

    private async Task<bool> SignInAndRefreshAsync(long placeId)
    {
        if (RoReviewService.IsAuthenticated)
            return true;
        if (!await EnsureSignedInAsync(RoReviewService.CaptureMutationContext()))
            return false;
        RoReviewService.ReviewData? fresh = await RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
        if (placeId != _activePlaceId)
            return false;
        if (fresh != null)
            ApplyReviewData(fresh);
        return true;
    }

    private void OnSignInClicked(object sender, RoutedEventArgs e)
    {
        _ = SignInClickedAsync();
    }

    private async Task SignInClickedAsync()
    {
        if (_signInBusy)
            return;
        ClearMessage();
        long placeId = _activePlaceId;
        if (await EnsureSignedInAsync(RoReviewService.CaptureMutationContext()) && placeId > 0)
            _ = RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
    }

    private void UpdateRatingDisplay()
    {
        UpCountText.Text = _upCount.ToString(Locale.CurrentCulture);
        DownCountText.Text = _downCount.ToString(Locale.CurrentCulture);
        ReviewCountText.Text =
            _reviewCount > 0
                ? _reviewCount.ToString(Locale.CurrentCulture) + " " + (_reviewCount == 1 ? Strings.Ui_Session_Review : Strings.Ui_Session_Reviews)
                : string.Empty;
        ApplyVoteHighlight();
    }

    private void ApplyVoteHighlight()
    {
        bool isUp = string.Equals(_userVote, "up", StringComparison.OrdinalIgnoreCase);
        bool isDown = string.Equals(_userVote, "down", StringComparison.OrdinalIgnoreCase);

        VoteUpButton.Appearance = isUp ? Wpf.Ui.Common.ControlAppearance.Secondary : Wpf.Ui.Common.ControlAppearance.Transparent;
        VoteDownButton.Appearance = isDown ? Wpf.Ui.Common.ControlAppearance.Secondary : Wpf.Ui.Common.ControlAppearance.Transparent;

        string upBrush = isUp ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush";
        string downBrush = isDown ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush";
        VoteUpIcon.SetResourceReference(TextBlock.ForegroundProperty, upBrush);
        UpCountText.SetResourceReference(TextBlock.ForegroundProperty, upBrush);
        VoteDownIcon.SetResourceReference(TextBlock.ForegroundProperty, downBrush);
        DownCountText.SetResourceReference(TextBlock.ForegroundProperty, downBrush);
    }

    private static (string? Vote, int Up, int Down) Toggle(string? current, int up, int down, string vote)
    {
        bool wantsUp = string.Equals(vote, "up", StringComparison.OrdinalIgnoreCase);
        bool isUp = string.Equals(current, "up", StringComparison.OrdinalIgnoreCase);
        bool isDown = string.Equals(current, "down", StringComparison.OrdinalIgnoreCase);
        if (wantsUp)
        {
            if (isUp)
                return (null, Math.Max(0, up - 1), down);
            return ("up", up + 1, isDown ? Math.Max(0, down - 1) : down);
        }
        if (isDown)
            return (null, up, Math.Max(0, down - 1));
        return ("down", isUp ? Math.Max(0, up - 1) : up, down + 1);
    }

    private void OnVoteUp(object sender, RoutedEventArgs e) => _ = VoteAsync("up");

    private void OnVoteDown(object sender, RoutedEventArgs e) => _ = VoteAsync("down");

    private async Task VoteAsync(string vote)
    {
        long placeId = _activePlaceId;
        if (_isUnloaded || placeId <= 0 || _signInBusy)
            return;
        ClearMessage();
        if (!await SignInAndRefreshAsync(placeId))
            return;

        RoReviewService.MutationContext mutationContext = RoReviewService.CaptureMutationContext();
        if (!_profileVotePending)
        {
            _profileVoteBaseline = _userVote;
            _profileUpBaseline = _upCount;
            _profileDownBaseline = _downCount;
        }
        _profileVotePending = true;
        long voteVersion = ++_profileVoteVersion;
        (_userVote, _upCount, _downCount) = Toggle(_userVote, _upCount, _downCount, vote);
        UpdateRatingDisplay();

        bool ok = await RoReviewService.VoteAsync(placeId, vote, mutationContext, CancellationToken.None);
        if (_activePlaceId != placeId || _profileVoteVersion != voteVersion)
            return;
        _profileVotePending = false;
        if (!ok)
        {
            _userVote = _profileVoteBaseline;
            _upCount = _profileUpBaseline;
            _downCount = _profileDownBaseline;
            UpdateRatingDisplay();
            ShowMessage(Strings.Ui_Session_RoReviewFailed);
            return;
        }
        _ = RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
    }

    private long NextReviewMutationVersion(string reviewId)
    {
        long version = ++_reviewMutationSequence;
        _reviewMutationVersions[reviewId] = version;
        return version;
    }

    private bool FinishReviewMutation(string reviewId, long version, long placeId)
    {
        if (_activePlaceId != placeId || !_reviewMutationVersions.TryGetValue(reviewId, out long current) || current != version)
            return false;
        _reviewMutationVersions.Remove(reviewId);
        _reviewVoteBaselines.Remove(reviewId);
        return true;
    }

    private void OnDeleteReview(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RoReviewService.ReviewEntry entry } && entry.CanDelete)
            _ = DeleteReviewAsync(entry);
    }

    private async Task DeleteReviewAsync(RoReviewService.ReviewEntry entry)
    {
        long placeId = _activePlaceId;
        if (_isUnloaded || placeId <= 0 || !RoReviewService.IsServerReviewId(entry.Id))
            return;
        if (Frontend.ShowMessageBox(Strings.Ui_Session_DeleteReviewConfirm, MessageBoxImage.Question, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        int index = _reviews.IndexOf(entry);
        if (index < 0 || placeId != _activePlaceId)
            return;

        ClearMessage();
        RoReviewService.MutationContext mutationContext = RoReviewService.CaptureMutationContext();
        long version = NextReviewMutationVersion(entry.Id);
        _reviews.RemoveAt(index);
        _reviewCount = Math.Max(0, _reviewCount - 1);
        UpdateRatingDisplay();
        UpdateEmptyState();

        bool ok = await RoReviewService.DeleteReviewAsync(placeId, entry.Id, mutationContext, CancellationToken.None);
        if (!FinishReviewMutation(entry.Id, version, placeId))
            return;
        if (ok)
        {
            _ = RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
            return;
        }
        if (!_reviews.Any(review => string.Equals(review.Id, entry.Id, StringComparison.Ordinal)))
        {
            _reviews.Insert(Math.Clamp(index, 0, _reviews.Count), entry);
            _reviewCount++;
        }
        UpdateRatingDisplay();
        UpdateEmptyState();
        ShowMessage(Strings.Ui_Session_RoReviewFailed);
    }

    private void OnReviewVoteUp(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RoReviewService.ReviewEntry entry })
            _ = RateReviewAsync(entry, "up");
    }

    private void OnReviewVoteDown(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RoReviewService.ReviewEntry entry })
            _ = RateReviewAsync(entry, "down");
    }

    private async Task RateReviewAsync(RoReviewService.ReviewEntry entry, string vote)
    {
        long placeId = _activePlaceId;
        if (_isUnloaded || placeId <= 0 || _signInBusy || !RoReviewService.IsServerReviewId(entry.Id))
            return;
        ClearMessage();
        if (!await SignInAndRefreshAsync(placeId))
            return;
        RoReviewService.ReviewEntry? target = _reviews.FirstOrDefault(r => string.Equals(r.Id, entry.Id, StringComparison.Ordinal));
        if (target == null)
            return;

        RoReviewService.MutationContext mutationContext = RoReviewService.CaptureMutationContext();
        if (!_reviewVoteBaselines.TryGetValue(target.Id, out (string? Vote, int Up, int Down) baseline))
        {
            baseline = (target.UserVote, target.UpCount, target.DownCount);
            _reviewVoteBaselines[target.Id] = baseline;
        }
        long version = NextReviewMutationVersion(target.Id);
        (string? newVote, int up, int down) = Toggle(target.UserVote, target.UpCount, target.DownCount, vote);
        target.UserVote = newVote;
        target.UpCount = up;
        target.DownCount = down;
        target.RefreshRating();

        bool ok = await RoReviewService.RateReviewAsync(placeId, target.Id, vote, mutationContext, CancellationToken.None);
        if (!FinishReviewMutation(target.Id, version, placeId))
            return;
        if (ok)
        {
            _ = RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
            return;
        }
        target.UserVote = baseline.Vote;
        target.UpCount = baseline.Up;
        target.DownCount = baseline.Down;
        target.RefreshRating();
        ShowMessage(Strings.Ui_Session_RoReviewFailed);
    }

    private void OnSubmitReview(object sender, RoutedEventArgs e) => _ = SubmitReviewAsync();

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SubmitReviewAsync();
        }
    }

    private async Task SubmitReviewAsync()
    {
        long placeId = _activePlaceId;
        if (_submitting || _isUnloaded || placeId <= 0)
            return;
        string content = RoReviewService.NormalizeReviewContent(ReviewInput.Text);
        if (content.Length == 0)
            return;
        ClearMessage();
        if (!RoReviewService.IsValidReviewContent(content))
        {
            ShowMessage(Strings.Ui_Session_RoReviewFailed);
            return;
        }

        _submitting = true;
        SubmitButton.IsEnabled = false;
        long generation = ++_submitGeneration;
        RoReviewService.ReviewEntry? entry = null;
        try
        {
            if (!await EnsureSignedInAsync(RoReviewService.CaptureMutationContext()) || generation != _submitGeneration)
                return;

            RoReviewService.MutationContext mutationContext = RoReviewService.CaptureMutationContext();
            long myId = RoReviewService.SessionUserId;
            string? myName = RoReviewService.SessionUsername;
            entry = new RoReviewService.ReviewEntry
            {
                Id = "temp_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
                AuthorId = myId,
                AuthorName = string.IsNullOrWhiteSpace(myName) ? Strings.Ui_Session_You : myName,
                AvatarUrl = myId > 0 ? RoReviewService.GetCachedAvatar(myId) : string.Empty,
                Content = content,
                CreatedAt = Strings.Ui_Session_JustNow,
                CanDelete = false,
            };
            entry.RefreshRating();
            _pendingSubmitEntry = entry;
            ReviewInput.Text = string.Empty;
            _reviews.Insert(0, entry);
            _reviewCount++;
            UpdateRatingDisplay();
            UpdateEmptyState();

            bool ok = await RoReviewService.SubmitReviewAsync(placeId, content, mutationContext, CancellationToken.None);
            if (generation != _submitGeneration || placeId != _activePlaceId)
                return;
            if (!ok)
            {
                RemovePendingSubmit(entry, true);
                ShowMessage(Strings.Ui_Session_RoReviewFailed);
                return;
            }

            RoReviewService.ReviewData? refreshed = await RoReviewService.FetchReviewsAsync(placeId, CancellationToken.None);
            if (generation != _submitGeneration || placeId != _activePlaceId)
                return;
            RemovePendingSubmit(entry, false);
            if (refreshed != null)
                ApplyReviewData(refreshed);
        }
        finally
        {
            if (generation == _submitGeneration)
            {
                _submitting = false;
                SubmitButton.IsEnabled = true;
            }
        }
    }

    private void RemovePendingSubmit(RoReviewService.ReviewEntry entry, bool restoreText)
    {
        if (_reviews.Remove(entry))
            _reviewCount = Math.Max(0, _reviewCount - 1);
        if (ReferenceEquals(_pendingSubmitEntry, entry))
            _pendingSubmitEntry = null;
        if (restoreText && string.IsNullOrEmpty(ReviewInput.Text))
        {
            ReviewInput.Text = entry.Content;
            ReviewInput.CaretIndex = entry.Content.Length;
        }
        UpdateRatingDisplay();
        UpdateEmptyState();
    }

    private void OnRoReviewLinkClicked(object sender, MouseButtonEventArgs e)
    {
        Utilities.OpenWebLink("https://github.com/Hermivore8151/RoReview");
    }

    private void OnReviewListPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroller)
            return;

        bool atTop = scroller.VerticalOffset <= 0;
        bool atBottom = scroller.VerticalOffset >= scroller.ScrollableHeight;

        if ((e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
        {
            e.Handled = true;
            UIElement? parent = scroller.Parent as UIElement ?? VisualTreeHelper.GetParent(scroller) as UIElement;
            parent?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        }
    }
}
