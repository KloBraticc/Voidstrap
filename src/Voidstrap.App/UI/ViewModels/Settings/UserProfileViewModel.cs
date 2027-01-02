using System.Windows;
using System.Windows.Media;
using Voidstrap.Integrations;
using Wpf.Ui.Common;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class UserProfileViewModel : NotifyPropertyChangedViewModel
{
    private static readonly TimeSpan PresenceLifetime = TimeSpan.FromSeconds(45);

    private readonly Dictionary<ProfilePeopleKind, (RobloxChatStatus Status, List<ProfileTile> People, string? Cursor)> _people = new();

    private readonly Dictionary<ProfileSection, (Func<string?, CancellationToken, Task<ProfilePageResult?>> Load, string? Cursor)> _sources = new();

    private readonly HashSet<ProfileSection> _loadingMore = new();

    private CancellationTokenSource? _cts;

    private CancellationTokenSource? _peopleCts;

    private UserProfileInfo? _profile;

    private AvatarState? _avatar;

    private AvatarCost? _cost;

    private FriendEntry _person = new();

    private List<string> _previousNames = [];

    private ProfilePeopleKind _peopleKind;

    private ProfileFriendship _friendship;

    private RobloxChatStatus? _failedAction;

    private AvatarScene? _scene;

    private string? _headshotUrl;

    private string? _backgroundUrl;

    private string? _avatarUrl;

    private string? _playingImage;

    private DateTime _presenceAt;

    private bool _loaded;

    private bool _isLoading;

    private bool _sceneLoading;

    private bool _costLoading;

    private bool _costFailed;

    private bool _peopleLoading;

    private bool _busy;

    private bool _missing;

    private bool _unavailable;

    private bool _incomplete;

    private bool _signedOut;

    private bool _alertsOn;

    public UserProfileViewModel(long userId, string? name)
    {
        UserId = userId;
        InitialName = name?.Trim() ?? string.Empty;
        Wearing = new ProfileSection(132, 1, tiles => FillImages(tiles, "Asset"));
        People = new ProfileSection(104, 2, ShowPeople);
        Favorites = new ProfileSection(168, 1, tiles => FillImages(tiles, "GameIcon"));
        Creations = new ProfileSection(168, 1, tiles => FillImages(tiles, "GameIcon"));
        Communities = new ProfileSection(290, 2, tiles => FillImages(tiles, "GroupIcon"));
        Badges = new ProfileSection(116, 1, tiles => FillImages(tiles, "BadgeIcon"));
    }

    public long UserId { get; }

    private string InitialName { get; }

    public ProfileSection Wearing { get; }

    public ProfileSection People { get; }

    public ProfileSection Favorites { get; }

    public ProfileSection Creations { get; }

    public ProfileSection Communities { get; }

    public ProfileSection Badges { get; }

    private IEnumerable<ProfileSection> Sections => [Wearing, People, Favorites, Creations, Communities, Badges];

    public string Name => _profile?.Name ?? string.Empty;

    public string DisplayName => _profile is { DisplayName.Length: > 0 } ? _profile.DisplayName : InitialName.Length > 0 ? InitialName : Strings.Ui_Profile_Title;

    public string Handle => Name.Length > 0 ? "@" + Name : string.Empty;

    public Visibility VerifiedVisibility => Show(_profile?.Verified == true);

    public Visibility PremiumVisibility => Show(_profile?.Premium == true);

    public Visibility BannedVisibility => Show(_profile?.Banned == true);

    public string? HeadshotUrl
    {
        get => _headshotUrl;
        private set => SetProperty(ref _headshotUrl, value);
    }

    public string? BackgroundUrl
    {
        get => _backgroundUrl;
        private set
        {
            if (SetProperty(ref _backgroundUrl, value))
                OnPropertyChanged(nameof(BackgroundVisibility));
        }
    }

    public Visibility BackgroundVisibility => Show(!string.IsNullOrEmpty(_backgroundUrl));

    public string? AvatarUrl
    {
        get => _avatarUrl;
        private set => SetProperty(ref _avatarUrl, value);
    }

    public AvatarScene? Scene
    {
        get => _scene;
        private set => SetProperty(ref _scene, value);
    }

    public bool SceneLoading
    {
        get => _sceneLoading;
        private set => SetProperty(ref _sceneLoading, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(LoadingVisibility));
        }
    }

    public Visibility LoadingVisibility => Show(_isLoading);

    public Brush PresenceBrush => _person.PresenceBrush;

    public string PresenceText => _person.Status;

    public Visibility PresenceVisibility => Show(_presenceAt != default);

    public Visibility PlayingVisibility => Show(_person.CanViewGame);

    public string PlayingName => _person.Presence.LastLocation;

    public string? PlayingImage
    {
        get => _playingImage;
        private set => SetProperty(ref _playingImage, value);
    }

    public Visibility JoinVisibility => Show(_person.CanJoin && _friendship != ProfileFriendship.Self);

    public FriendPresenceInfo Presence => _person.Presence;

    public string FriendsCount => Count(_profile?.Friends);

    public string FollowersCount => Count(_profile?.Followers);

    public string FollowingCount => Count(_profile?.Following);

    public string MutualText => _profile is { MutualFriends: > 0 } ? string.Format(Strings.Ui_Profile_MutualFriends, Count(_profile.MutualFriends)) : string.Empty;

    public Visibility MutualVisibility => Show(MutualText.Length > 0);

    public string Description => _profile?.Description ?? string.Empty;

    public Visibility DescriptionVisibility => Show(Description.Length > 0);

    public Visibility AboutVisibility => Show(_profile != null);

    public string JoinedText => _profile?.Created is DateTimeOffset created ? created.LocalDateTime.ToString("Y", CultureInfo.CurrentCulture) : Strings.Common_NotAvailable;

    public string JoinedHint => _profile?.Created is DateTimeOffset created ? created.LocalDateTime.ToString("D", CultureInfo.CurrentCulture) : string.Empty;

    public string PreviousNamesText => string.Join(", ", _previousNames);

    public Visibility PreviousNamesVisibility => Show(_previousNames.Count > 0);

    public string UserIdText => UserId.ToString(CultureInfo.InvariantCulture);

    public string CostText => _cost?.Total.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty;

    public string CostNote => _cost is { NotForSale: > 0 } cost ? string.Format(Strings.Ui_Profile_AvatarCost_NotCounted, cost.NotForSale.ToString("N0", CultureInfo.CurrentCulture)) : string.Empty;

    public Visibility CostVisibility => Show(_costLoading || _cost != null);

    public Visibility CostValueVisibility => Show(_cost != null);

    public Visibility CostNoteVisibility => Show(CostNote.Length > 0);

    public Visibility CostLoadingVisibility => Show(_costLoading);

    public Visibility AddVisibility => Show(_friendship == ProfileFriendship.None && _profile?.Banned != true);

    public Visibility PendingVisibility => Show(_friendship == ProfileFriendship.RequestSent);

    public Visibility AcceptVisibility => Show(_friendship == ProfileFriendship.RequestReceived);

    public Visibility FriendVisibility => Show(_friendship == ProfileFriendship.Friends);

    public Visibility AlertsVisibility =>
        Show(_alertsOn || (_profile is { Banned: false } && !_signedOut && _friendship != ProfileFriendship.Self));

    public string AlertsText => _alertsOn ? Strings.Ui_JoinAlerts_TurnedOn : Strings.Ui_JoinAlerts_TurnOn;

    public SymbolRegular AlertsIcon => _alertsOn ? SymbolRegular.AlertOn24 : SymbolRegular.Alert24;

    public bool CanAct => !_busy;

    public ProfilePeopleKind PeopleKind => _peopleKind;

    public Visibility PeopleLoadingVisibility => Show(_peopleLoading);

    public Visibility PeopleSectionVisibility => Show(_profile != null);

    public string PeopleMessage =>
        _peopleLoading || !_people.TryGetValue(_peopleKind, out var shown) || shown.People.Count > 0
            ? string.Empty
            : shown.Status switch
            {
                RobloxChatStatus.Ready => Strings.Ui_Profile_NoPeople,
                RobloxChatStatus.NotSignedIn or RobloxChatStatus.SignInExpired => Strings.Ui_Profile_SignIn,
                _ => Strings.Ui_Friends_Failed,
            };

    public Visibility PeopleMessageVisibility => Show(PeopleMessage.Length > 0);

    public string Problem =>
        _missing ? Strings.Ui_Profile_NotFound
        : _unavailable ? Strings.Ui_Friends_Failed
        : string.Empty;

    public Visibility ProblemVisibility => Show(Problem.Length > 0);

    public Visibility RetryVisibility => Show(_unavailable);

    public Visibility ContentVisibility => Show(Problem.Length == 0);

    private bool AlertsSilent => _alertsOn && !App.Settings.Prop.VoidNotify;

    public Visibility NoticeRetryVisibility => Show(_failedAction != null || !AlertsSilent);

    public string Notice =>
        _failedAction is RobloxChatStatus failed
            ? failed is RobloxChatStatus.NotSignedIn or RobloxChatStatus.SignInExpired ? Strings.Ui_Profile_SignIn : Strings.Ui_Friends_Failed
            : AlertsSilent ? Strings.Ui_JoinAlerts_NotificationsOff
            : (_incomplete || _costFailed) && Problem.Length == 0 ? Strings.Ui_Profile_Incomplete
            : string.Empty;

    public Visibility NoticeVisibility => Show(Notice.Length > 0);

    public event EventHandler? NameChanged;

    public async Task LoadAsync(bool force)
    {
        const string LOG_IDENT = "UserProfileViewModel::LoadAsync";
        if (IsLoading && !force)
            return;
        if (_loaded && !force)
        {
            await ResumeAsync();
            return;
        }
        CancellationToken token = Restart();
        IsLoading = true;
        _incomplete = false;
        _failedAction = null;
        NotifyNotice();
        _ = LoadPreviousNamesAsync(token);
        try
        {
            await Task.WhenAll(
                LoadDetailsAsync(token),
                LoadHeadshotAsync(token),
                LoadAvatarAsync(token),
                LoadPresenceAsync(token),
                LoadSectionAsync(Favorites, (cursor, cancel) => RobloxUserProfile.GetGamesAsync(UserId, true, cursor, cancel), token),
                LoadSectionAsync(Creations, (cursor, cancel) => RobloxUserProfile.GetGamesAsync(UserId, false, cursor, cancel), token),
                LoadSectionAsync(Communities, (_, cancel) => RobloxUserProfile.GetCommunitiesAsync(UserId, cancel), token),
                LoadSectionAsync(Badges, (cursor, cancel) => RobloxUserProfile.GetBadgesAsync(UserId, cursor, cancel), token)
            );
            if (token.IsCancellationRequested)
                return;
            _loaded = _profile != null;
            App.Logger?.WriteLine(LOG_IDENT, "Profile loaded" + (_incomplete ? ", some parts did not answer" : string.Empty));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_cts?.Token == token)
            {
                IsLoading = false;
                NotifyNotice();
            }
        }
    }

    public void Suspend()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        CancelPeople();
        IsLoading = false;
        SceneLoading = false;
        Scene = null;
    }

    public void RefreshText()
    {
        foreach (ProfileSection section in Sections)
            section.RefreshText();
        OnPropertyChanged(string.Empty);
    }

    public async Task ShowPeopleAsync(ProfilePeopleKind kind)
    {
        if (_peopleKind == kind && (_peopleLoading || _people.ContainsKey(kind)))
            return;
        _peopleKind = kind;
        OnPropertyChanged(nameof(PeopleKind));
        if (_people.TryGetValue(kind, out var known) && known.Status == RobloxChatStatus.Ready)
        {
            CancelPeople();
            People.Set(known.People, known.Cursor != null);
            NotifyPeople();
            return;
        }
        _people.Remove(kind);
        People.Set([]);
        await LoadPeopleAsync(kind, null);
    }

    public async Task ShowMoreAsync(ProfileSection section)
    {
        bool people = ReferenceEquals(section, People);
        if (people && _peopleLoading)
            return;
        section.ShowMore();
        if (!section.NeedsNextPage)
            return;
        if (!people)
            await LoadNextPageAsync(section);
        else if (_people.TryGetValue(_peopleKind, out var known) && known.Cursor != null)
            await LoadPeopleAsync(_peopleKind, known.Cursor);
    }

    public Task AddFriendAsync() => ActAsync(token => RobloxFriends.SendRequestAsync(UserId, token), ProfileFriendship.RequestSent);

    public Task AcceptAsync() => ActAsync(token => RobloxFriends.AcceptAsync(UserId, token), ProfileFriendship.Friends);

    public Task UnfriendAsync() => ActAsync(token => RobloxFriends.UnfriendAsync(UserId, token), ProfileFriendship.None);

    public async Task ToggleAlertsAsync()
    {
        if (_busy)
            return;
        _busy = true;
        OnPropertyChanged(nameof(CanAct));
        bool turnOn = !_alertsOn;
        FriendPresenceInfo? current = _presenceAt == default ? null : _person.Presence;
        try
        {
            SetAlerts(await Task.Run(() => JoinAlerts.Set(UserId, DisplayName, turnOn, current)));
            _failedAction = _alertsOn == turnOn ? null : RobloxChatStatus.Unavailable;
        }
        finally
        {
            _busy = false;
            OnPropertyChanged(nameof(CanAct));
            NotifyNotice();
        }
    }

    private void SetAlerts(bool on)
    {
        _alertsOn = on;
        foreach (string name in new[] { nameof(AlertsVisibility), nameof(AlertsText), nameof(AlertsIcon) })
            OnPropertyChanged(name);
        NotifyNotice();
    }

    private void NotifyNotice()
    {
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(NoticeVisibility));
        OnPropertyChanged(nameof(NoticeRetryVisibility));
    }

    private async Task ActAsync(Func<CancellationToken, Task<RobloxChatStatus>> action, ProfileFriendship result)
    {
        const string LOG_IDENT = "UserProfileViewModel::ActAsync";
        if (_busy)
            return;
        _busy = true;
        OnPropertyChanged(nameof(CanAct));
        try
        {
            RobloxChatStatus status = await Task.Run(() => action(CancellationToken.None));
            _failedAction = status == RobloxChatStatus.Ready ? null : status;
            if (status == RobloxChatStatus.Ready)
                SetFriendship(result);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "Roblox did not answer: " + ex.Message);
            _failedAction = RobloxChatStatus.Unavailable;
        }
        finally
        {
            _busy = false;
            OnPropertyChanged(nameof(CanAct));
            NotifyNotice();
        }
    }

    private CancellationToken Restart()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private async Task ResumeAsync()
    {
        CancellationToken token = Restart();
        try
        {
            SetAlerts(await Task.Run(() => JoinAlerts.IsOn(UserId), token));
            Task presence = DateTime.UtcNow - _presenceAt > PresenceLifetime ? LoadPresenceAsync(token) : Task.CompletedTask;
            FillImages(Unfilled(Wearing), "Asset");
            FillImages(Unfilled(Favorites), "GameIcon");
            FillImages(Unfilled(Creations), "GameIcon");
            FillImages(Unfilled(Communities), "GroupIcon");
            FillImages(Unfilled(Badges), "BadgeIcon");
            ShowPeople(Unfilled(People));
            if (_avatar != null && _cost == null)
                _ = LoadCostAsync(_avatar, token);
            if (_profile != null && !_people.ContainsKey(_peopleKind))
                _ = LoadPeopleAsync(_peopleKind, null);
            await Task.WhenAll(presence, BuildSceneAsync(_avatar, token));
        }
        catch (OperationCanceledException) { }
    }

    private static List<ProfileTile> Unfilled(ProfileSection section) => section.Items.Where(static tile => tile.ImageUrl == null).ToList();

    private async Task LoadDetailsAsync(CancellationToken token)
    {
        (UserProfileState state, UserProfileInfo? profile) = await GuardAsync(
            () => RobloxUserProfile.GetAsync(UserId, token),
            (UserProfileState.Unavailable, null),
            token
        );
        token.ThrowIfCancellationRequested();
        _missing = state == UserProfileState.NotFound;
        _unavailable = state == UserProfileState.Unavailable && _profile == null;
        if (profile == null)
        {
            _incomplete |= state == UserProfileState.Unavailable;
            OnPropertyChanged(string.Empty);
            return;
        }
        _profile = profile;
        _friendship = profile.Friendship;
        _alertsOn = await Task.Run(() => JoinAlerts.IsOn(UserId), token);
        _signedOut = _friendship == ProfileFriendship.Unknown && string.IsNullOrEmpty(await Task.Run(RobloxCookie.Get, token));
        OnPropertyChanged(string.Empty);
        NameChanged?.Invoke(this, EventArgs.Empty);
        _people.Clear();
        if (_signedOut && _peopleKind != ProfilePeopleKind.Friends)
            _peopleKind = ProfilePeopleKind.Friends;
        People.Set([]);
        _ = LoadPeopleAsync(_peopleKind, null);
        BackgroundUrl = profile.BackgroundAssetId > 0
            ? await GuardAsync(() => RobloxUserProfile.GetBackgroundAsync(profile.BackgroundAssetId, token), null, token)
            : null;
    }

    private async Task LoadHeadshotAsync(CancellationToken token) =>
        HeadshotUrl = await GuardAsync(() => RobloxUserProfile.GetHeadshotAsync(UserId, token), null, token) ?? HeadshotUrl;

    private async Task LoadPreviousNamesAsync(CancellationToken token)
    {
        try
        {
            _previousNames = await GuardAsync(() => RobloxUserProfile.GetPreviousNamesAsync(UserId, token), _previousNames, token);
            OnPropertyChanged(nameof(PreviousNamesText));
            OnPropertyChanged(nameof(PreviousNamesVisibility));
        }
        catch (OperationCanceledException) { }
    }

    private async Task LoadPresenceAsync(CancellationToken token)
    {
        Dictionary<long, FriendPresenceInfo> found = await GuardAsync(
            async () => string.IsNullOrEmpty(RobloxCookie.Get()) ? [] : await RobloxFriends.GetPresenceAsync([UserId], token, null, false).ConfigureAwait(false),
            [],
            token
        );
        if (!found.TryGetValue(UserId, out FriendPresenceInfo? presence))
            return;
        long shownUniverse = _person.Presence.UniverseId;
        Dictionary<long, DateTimeOffset> seen = await Task.Run(() => RobloxFriends.GetLastOnline([UserId]), token);
        _person = new FriendEntry
        {
            UserId = UserId,
            Presence = presence,
            LastOnline = seen.TryGetValue(UserId, out DateTimeOffset when) ? when : null,
        };
        _presenceAt = DateTime.UtcNow;
        foreach (string name in new[] { nameof(PresenceBrush), nameof(PresenceText), nameof(PresenceVisibility), nameof(PlayingVisibility), nameof(PlayingName), nameof(JoinVisibility) })
            OnPropertyChanged(name);
        if (presence.UniverseId <= 0)
        {
            PlayingImage = null;
            return;
        }
        if (presence.UniverseId == shownUniverse && PlayingImage != null)
            return;
        Dictionary<long, string> images = await GuardAsync(() => RobloxFriends.GetGameThumbnailsAsync([presence.UniverseId], token), [], token);
        PlayingImage = images.GetValueOrDefault(presence.UniverseId);
    }

    private async Task LoadAvatarAsync(CancellationToken token)
    {
        Task<string?> picture = GuardAsync(() => RobloxAvatar.ThumbnailAsync("Avatar", UserId, token), null, token);
        AvatarState? avatar = await GuardAsync(() => RobloxAvatar.GetForUserAsync(UserId, token), null, token);
        token.ThrowIfCancellationRequested();
        if (avatar == null)
        {
            _incomplete |= !_missing;
            SetCost(_cost, false);
        }
        else
        {
            _avatar = avatar;
            Wearing.Set(avatar.Worn.DistinctBy(static asset => asset.Id).OrderBy(WearingRank).Select(static asset => new ProfileTile(asset.Id, asset.Name)));
            _ = LoadCostAsync(avatar, token);
        }
        Task scene = BuildSceneAsync(avatar, token);
        AvatarUrl = await picture ?? AvatarUrl;
        await scene;
    }

    private async Task LoadCostAsync(AvatarState avatar, CancellationToken token)
    {
        SetCost(null, true);
        try
        {
            AvatarCost? cost = await GuardAsync(() => RobloxAvatarCost.GetAsync(avatar.Worn, token), null, token);
            token.ThrowIfCancellationRequested();
            SetCost(cost, false);
            if (cost == null)
                return;
            foreach (ProfileTile tile in Wearing.All)
                tile.SetPrice(cost.Prices.GetValueOrDefault(tile.Id));
        }
        catch (OperationCanceledException) { }
    }

    private void SetCost(AvatarCost? cost, bool loading)
    {
        _cost = cost;
        _costLoading = loading;
        _costFailed = cost == null && !loading;
        foreach (string name in new[] { nameof(CostText), nameof(CostNote), nameof(CostVisibility), nameof(CostValueVisibility), nameof(CostNoteVisibility), nameof(CostLoadingVisibility) })
            OnPropertyChanged(name);
        NotifyNotice();
    }

    private static int WearingRank(AvatarAsset asset) =>
        RobloxAvatar.AccessoryTypes.Contains(asset.TypeName) ? 0
        : RobloxAvatar.ClothingTypes.Contains(asset.TypeName) ? 1
        : RobloxAvatar.BodyTypes.Contains(asset.TypeName) ? 3
        : RobloxAvatar.AnimationTypes.Contains(asset.TypeName) ? 4
        : 2;

    private async Task BuildSceneAsync(AvatarState? avatar, CancellationToken token)
    {
        if (avatar == null || Scene != null)
            return;
        SceneLoading = true;
        try
        {
            AvatarScene? scene = await GuardAsync(
                async () =>
                {
                    string? cookie = RobloxCookie.Get();
                    return await RobloxAvatar.BuildLiveSceneAsync(avatar, cookie, token, requireEveryItem: true).ConfigureAwait(false)
                        ?? await RobloxAvatar.LoadSceneAsync(UserId, cookie, token).ConfigureAwait(false);
                },
                null,
                token
            );
            token.ThrowIfCancellationRequested();
            Scene = scene;
        }
        finally
        {
            if (!token.IsCancellationRequested)
                SceneLoading = false;
        }
    }

    private async Task LoadSectionAsync(ProfileSection section, Func<string?, CancellationToken, Task<ProfilePageResult?>> load, CancellationToken token)
    {
        ProfilePageResult? page = await GuardAsync(() => load(null, token), null, token);
        token.ThrowIfCancellationRequested();
        if (page == null)
        {
            _incomplete |= !_missing;
            return;
        }
        _sources[section] = (load, page.Cursor);
        section.Set(page.Tiles, page.Cursor != null);
    }

    private async Task LoadNextPageAsync(ProfileSection section)
    {
        if (_cts is not { } cts || !_sources.TryGetValue(section, out var source) || source.Cursor == null || !_loadingMore.Add(section))
            return;
        CancellationToken token = cts.Token;
        try
        {
            ProfilePageResult? page = await GuardAsync(() => source.Load(source.Cursor, token), null, token);
            token.ThrowIfCancellationRequested();
            if (page == null)
                return;
            _sources[section] = (source.Load, page.Cursor);
            section.Append(page.Tiles, page.Cursor != null);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _loadingMore.Remove(section);
        }
    }

    private async Task LoadPeopleAsync(ProfilePeopleKind kind, string? cursor)
    {
        if (_cts == null)
            return;
        CancelPeople();
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _peopleCts = cts;
        CancellationToken token = cts.Token;
        _peopleLoading = true;
        NotifyPeople();
        try
        {
            (RobloxChatStatus status, List<ProfileTile> people, string? next) = await GuardAsync(
                () => RobloxUserProfile.GetPeopleAsync(UserId, kind, cursor, token),
                (RobloxChatStatus.Unavailable, [], null),
                token
            );
            token.ThrowIfCancellationRequested();
            if (cursor == null)
            {
                _people[kind] = (status, people, next);
                People.Set(people, next != null);
            }
            else if (status == RobloxChatStatus.Ready)
            {
                People.Append(people, next != null);
                _people[kind] = (status, People.All.ToList(), next);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_peopleCts, cts))
            {
                _peopleLoading = false;
                NotifyPeople();
            }
        }
    }

    private void CancelPeople()
    {
        _peopleCts?.Cancel();
        _peopleCts?.Dispose();
        _peopleCts = null;
        _peopleLoading = false;
    }

    private void NotifyPeople()
    {
        OnPropertyChanged(nameof(PeopleLoadingVisibility));
        OnPropertyChanged(nameof(PeopleMessage));
        OnPropertyChanged(nameof(PeopleMessageVisibility));
    }

    private void ShowPeople(IReadOnlyList<ProfileTile> people)
    {
        FillImages(people, "AvatarHeadShot");
        List<ProfileTile> unknown = people.Where(static person => person.PresenceBrush == null).ToList();
        if (_cts is { } cts && unknown.Count > 0)
            _ = RunQuietlyAsync(token => RobloxUserProfile.FillPresenceAsync(unknown, token), cts.Token);
    }

    private void FillImages(IReadOnlyList<ProfileTile> tiles, string type)
    {
        if (tiles.Count == 0 || _cts is not { } cts)
            return;
        _ = RunQuietlyAsync(token => RobloxUserProfile.FillImagesAsync(tiles, type, token), cts.Token);
    }

    private static async Task RunQuietlyAsync(Func<CancellationToken, Task> action, CancellationToken token)
    {
        try
        {
            await GuardAsync(
                async () =>
                {
                    await action(token).ConfigureAwait(false);
                    return true;
                },
                false,
                token
            );
        }
        catch (OperationCanceledException) { }
    }

    private static async Task<T> GuardAsync<T>(Func<Task<T>> load, T fallback, CancellationToken token)
    {
        const string LOG_IDENT = "UserProfileViewModel::GuardAsync";
        try
        {
            return await Task.Run(load, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "Part of the profile could not be loaded: " + ex.Message);
            return fallback;
        }
    }

    private void SetFriendship(ProfileFriendship friendship)
    {
        _friendship = friendship;
        foreach (string name in new[] { nameof(AddVisibility), nameof(PendingVisibility), nameof(AcceptVisibility), nameof(FriendVisibility), nameof(JoinVisibility) })
            OnPropertyChanged(name);
    }

    private static string Count(long? value) => value is long number ? LibraryViewModel.FormatCount(number) : string.Empty;

    private static Visibility Show(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
