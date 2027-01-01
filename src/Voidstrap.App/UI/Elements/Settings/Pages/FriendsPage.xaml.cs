using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.ViewModels.Pages;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class FriendsPage : UiPage
{
    private const int DrawnAheadRows = 12;
    private const double RowPictureWidth = 1000;
    private readonly CancellationTokenSource _lifetime = new();
    private List<FriendEntry> _friends = new();
    private long _friendsOwner;
    private CancellationTokenSource? _cts;
    private SessionChatWindow? _chat;
    private FriendEntry? _nicknameTarget;
    private bool _busy;
    private bool _loadingFriends;
    private bool _presenceKnown;
    private List<string> _shownStatuses = new();
    private List<FriendEntry>? _requests;
    private List<string> _requestStatuses = new();
    private long _requestsOwner;
    private int _requestRun;
    private bool _savedRead;
    private bool _released;
    private DateTime _loadedAt;

    public event EventHandler<int>? RequestCountChanged;

    public FriendsPage()
    {
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow - _loadedAt > TimeSpan.FromSeconds(30))
            _ = RefreshAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Release()
    {
        if (_released)
            return;
        _released = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        ReleaseChat();
    }

    private void ReleaseChat()
    {
        if (_chat == null)
            return;
        ChatHost.Content = null;
        _chat.ReleaseDetached();
        _chat = null;
    }

    private SessionChatWindow EnsureChat()
    {
        if (_chat == null)
        {
            _chat = new SessionChatWindow();
            ChatHost.Content = _chat.DetachContent();
        }
        return _chat;
    }

    private void ChatHost_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_released)
            return;
        if (!ChatHost.IsVisible)
        {
            _chat?.SetPanelVisible(false);
            return;
        }
        DropForeignChat();
        EnsureChat().SetPanelVisible(true);
    }

    private void DropForeignChat()
    {
        if (_chat is { SelfId: > 0 } chat && chat.SelfId != RobloxChat.KnownSelf())
            ReleaseChat();
    }

    private async Task PrepareChatAsync(Size size, double scale)
    {
        const string LOG_IDENT = "FriendsPage::PrepareChatAsync";
        CancellationToken token = _lifetime.Token;
        try
        {
            RobloxChatResult<long> self = await Task.Run(() => RobloxChat.GetSelfAsync(token), token);
            if (self.Status != RobloxChatStatus.Ready)
                return;
            IReadOnlyList<string> faces = await Task.Run(() => RobloxChatMemory.PrepareAsync(self.Value, token), token);
            if (!LowEndPc.Memory)
                await DynamicRenderSystem.PrefetchAllAsync(faces, 36, 36, scale);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (_released || _chat != null)
                return;
            EnsureChat().Preload();
            if (size.Width <= 0 || size.Height <= 0)
                return;
            ChatHost.Measure(size);
            ChatHost.Arrange(new Rect(size));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The chats could not be prepared: " + ex.Message);
        }
    }

    private void FriendTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != FriendTabs)
            return;
        if (FriendTabs.SelectedItem == RequestsTab)
            _ = LoadRequestsAsync();
    }

    public void ShowRequests() => FriendTabs.SelectedItem = RequestsTab;

    private CancellationToken Token()
    {
        _cts ??= new CancellationTokenSource();
        return _cts.Token;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        FriendsLoading.Visibility = Visibility.Visible;
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        await Task.WhenAll(LoadFriendsAsync(), LoadRequestsAsync());
    }

    private void ShowStatus(string? text)
    {
        StatusText.Text = text ?? string.Empty;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string? Describe(RobloxChatStatus status) =>
        status switch
        {
            RobloxChatStatus.Ready => null,
            RobloxChatStatus.NotSignedIn or RobloxChatStatus.SignInExpired => Strings.Ui_Friends_SignIn,
            _ => Strings.Ui_Friends_Failed,
        };

    private async Task LoadFriendsAsync()
    {
        const string LOG_IDENT = "FriendsPage::LoadFriendsAsync";
        if (_loadingFriends)
            return;
        _loadingFriends = true;
        CancellationToken token = Token();
        if (_friends.Count == 0)
            FriendsLoading.Visibility = Visibility.Visible;
        try
        {
            await ShowSavedAsync(token);
            RobloxChatResult<long> self = await Task.Run(() => RobloxChat.GetSelfAsync(token), token);
            if (self.Status != RobloxChatStatus.Ready)
            {
                ShowFailure(self.Status);
                return;
            }
            if (self.Value != _friendsOwner)
            {
                _friendsOwner = self.Value;
                if (_friends.Count > 0)
                    SetFriends(new(), null);
            }
            RobloxChatResult<List<RobloxChatUser>> friends = await Task.Run(() => RobloxChat.GetFriendsAsync(self.Value, token), token);
            if (friends.Status != RobloxChatStatus.Ready || friends.Value == null)
            {
                ShowFailure(friends.Status);
                return;
            }
            List<RobloxChatUser> users = friends.Value;
            List<long> ids = users.Select(static user => user.Id).ToList();
            Dictionary<long, string> heads = _friends.Where(static f => f.AvatarUrl.Length > 0).ToDictionary(static f => f.UserId, static f => f.AvatarUrl);
            Dictionary<long, FriendPresenceInfo> presence = _friends.ToDictionary(static f => f.UserId, static f => f.Presence);
            Dictionary<long, DateTimeOffset> lastOnline = _friends.Where(static f => f.LastOnline != null).ToDictionary(static f => f.UserId, static f => f.LastOnline!.Value);
            Dictionary<long, string> nicknames = _friends.Where(static f => f.Nickname.Length > 0).ToDictionary(static f => f.UserId, static f => f.Nickname);
            Dictionary<long, string> games = _friends
                .Where(static f => f.GameImage != null)
                .DistinctBy(static f => f.Presence.UniverseId)
                .ToDictionary(static f => f.Presence.UniverseId, static f => f.GameImage!);
            bool empty = _friends.Count == 0;
            void Publish() => SetFriends(Build(users, heads, presence, lastOnline, nicknames, games), null);
            bool answered = false;
            if (empty)
            {
                _presenceKnown = false;
                Publish();
            }
            Task<Dictionary<long, string>> headsTask = Task.Run(() => RobloxChat.GetHeadshotUrlsAsync(ids, token), token);
            Task<Dictionary<long, FriendPresenceInfo>> presenceTask = Task.Run(() => RobloxFriends.GetPresenceAsync(ids, token), token);
            Task<Dictionary<long, DateTimeOffset>> lastTask = Task.Run(() => RobloxFriends.GetLastOnline(ids), token);
            Task<Dictionary<long, string>> nickTask = Task.Run(() => RobloxFriends.GetNicknamesAsync(ids, token), token);
            Task<Dictionary<long, string>>? gamesTask = null;
            List<Task> pending = new() { headsTask, presenceTask, lastTask, nickTask };
            while (pending.Count > 0)
            {
                Task done = await Task.WhenAny(pending);
                pending.Remove(done);
                if (done == headsTask)
                {
                    foreach ((long id, string url) in headsTask.Result)
                        heads[id] = url;
                }
                else if (done == presenceTask)
                {
                    if (presenceTask.Result.Count > 0)
                    {
                        presence = presenceTask.Result;
                        _presenceKnown = true;
                        answered = true;
                    }
                    List<long> universes = presence.Values.Select(static p => p.UniverseId).ToList();
                    gamesTask = Task.Run(() => RobloxFriends.GetGameThumbnailsAsync(universes, token), token);
                    pending.Add(gamesTask);
                }
                else if (done == lastTask)
                    lastOnline = lastTask.Result;
                else if (done == nickTask)
                    nicknames = nickTask.Result;
                else if (done == gamesTask)
                {
                    foreach ((long id, string url) in gamesTask.Result)
                        games[id] = url;
                }
                if (empty || pending.Count == 0)
                    Publish();
            }
            _loadedAt = DateTime.UtcNow;
            if (!answered)
                return;
            long owner = self.Value;
            List<FriendEntry> loaded = _friends;
            _ = Task.Run(() => FriendsPageCache.Save(owner, loaded));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowFailure(RobloxChatStatus.Unavailable);
        }
        finally
        {
            _loadingFriends = false;
            FriendsLoading.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowFailure(RobloxChatStatus status)
    {
        bool signedOut = status is RobloxChatStatus.NotSignedIn or RobloxChatStatus.SignInExpired;
        SetFriends(signedOut ? new() : _friends, Describe(status));
    }

    private async Task ShowSavedAsync(CancellationToken token)
    {
        if (_savedRead)
            return;
        (long owner, FriendsPageCache.SavedList? saved) = await Task.Run(
            static () =>
            {
                long userId = SavedAccounts.KnownUserId;
                return (userId, userId > 0 ? FriendsPageCache.Find(userId) : null);
            },
            token
        );
        if (_savedRead || _released)
            return;
        _savedRead = true;
        if (saved == null)
            return;
        if (saved.Requests != null && _requests == null)
        {
            _requestsOwner = owner;
            RequestsLoading.Visibility = Visibility.Collapsed;
            ShowRequestList(saved.Requests);
        }
        if (saved.Friends.Count == 0 || _friends.Count > 0)
            return;
        _friendsOwner = owner;
        _presenceKnown = saved.PresenceIsRecent;
        FriendsLoading.Visibility = Visibility.Collapsed;
        SetFriends(saved.Friends, null);
    }

    private async Task DrawAheadAsync(Size size, double scale)
    {
        if (!LowEndPc.Memory)
        {
            List<FriendEntry> first = _friends.Take(DrawnAheadRows).ToList();
            List<string> games = first.Select(static entry => entry.GamePicture).OfType<string>().Distinct().ToList();
            IEnumerable<FriendEntry> people = first.Concat((_requests ?? new()).Take(DrawnAheadRows));
            await Task.WhenAll(
                DynamicRenderSystem.PrefetchAllAsync(people.Select(static entry => entry.AvatarPicture).Where(static url => url.Length > 0).Distinct(), 48, 48, scale),
                DynamicRenderSystem.PrefetchAllAsync(games, 0, 0, scale),
                DynamicRenderSystem.PrefetchAllAsync(games, RowPictureWidth, 0, scale)
            );
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (_released || size.Width <= 0 || size.Height <= 0)
            return;
        Rect place = new(size);
        if (!RequestsHost.IsLoaded)
        {
            RequestsHost.Measure(size);
            RequestsHost.Arrange(place);
        }
        if (IsLoaded)
            return;
        Measure(size);
        Arrange(place);
    }

    private List<FriendEntry> Build(
        List<RobloxChatUser> users,
        Dictionary<long, string> heads,
        Dictionary<long, FriendPresenceInfo> presence,
        Dictionary<long, DateTimeOffset> lastOnline,
        Dictionary<long, string> nicknames,
        Dictionary<long, string> games
    )
    {
        Dictionary<long, FriendEntry> shown = _friends.ToDictionary(static entry => entry.UserId);
        Dictionary<string, string> files = _friends
            .Where(static entry => entry is { GameImage: not null, GameFile: not null })
            .DistinctBy(static entry => entry.GameImage)
            .ToDictionary(static entry => entry.GameImage!, static entry => entry.GameFile!);
        return users
            .Select(user =>
            {
                FriendPresenceInfo info = presence.GetValueOrDefault(user.Id) ?? new FriendPresenceInfo();
                string avatar = heads.GetValueOrDefault(user.Id) ?? string.Empty;
                string? game = info.Kind == FriendPresenceKind.InGame ? games.GetValueOrDefault(info.UniverseId) : null;
                return new FriendEntry
                {
                    UserId = user.Id,
                    Name = user.Name,
                    DisplayName = user.DisplayName,
                    Nickname = nicknames.GetValueOrDefault(user.Id) ?? string.Empty,
                    AvatarUrl = avatar,
                    AvatarFile = shown.GetValueOrDefault(user.Id) is { } before && before.AvatarUrl == avatar ? before.AvatarFile : null,
                    Presence = info,
                    LastOnline = info.Kind == FriendPresenceKind.Offline && lastOnline.TryGetValue(user.Id, out DateTimeOffset when) ? when : null,
                    GameImage = game,
                    GameFile = game == null ? null : files.GetValueOrDefault(game),
                };
            })
            .OrderByDescending(static entry => entry.Presence.Kind == FriendPresenceKind.InGame ? 3 : entry.IsOnline ? 2 : 0)
            .ThenByDescending(static entry => entry.LastOnline ?? DateTimeOffset.MinValue)
            .ToList();
    }

    public async Task PreloadAsync(Size size, double scale)
    {
        Task chat = PrepareChatAsync(size, scale);
        try
        {
            await ShowSavedAsync(_lifetime.Token);
            Task refresh = RefreshAsync();
            await DrawAheadAsync(size, scale);
            await refresh;
            await DrawAheadAsync(size, scale);
        }
        catch (OperationCanceledException) { }
        await chat;
    }

    private void SetFriends(List<FriendEntry> entries, string? error)
    {
        List<string> statuses = entries.Select(static entry => entry.Status).ToList();
        bool unchanged = entries.Count > 0 && entries.SequenceEqual(_friends) && statuses.SequenceEqual(_shownStatuses);
        ShowStatus(error);
        FriendsHeader.Text = _presenceKnown || entries.Count == 0
            ? string.Format(Strings.Ui_Friends_Header, entries.Count(static entry => entry.IsOnline))
            : Strings.Ui_Friends_Title;
        if (unchanged)
            return;
        _friends = entries;
        _shownStatuses = statuses;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        IReadOnlyList<FriendEntry> shown = SearchFilter.Apply(_friends, SearchBox.Text, static entry => [entry.Name, entry.DisplayName, entry.Nickname]);
        FriendList.ItemsSource = shown;
        FriendsEmpty.Text = _friends.Count == 0 ? Strings.Ui_Friends_NoFriends : string.Format(Strings.Ui_Main_PaletteNoResults, SearchBox.Text.Trim());
        FriendsEmpty.Visibility = shown.Count == 0 && StatusText.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async Task LoadRequestsAsync()
    {
        const string LOG_IDENT = "FriendsPage::LoadRequestsAsync";
        int run = ++_requestRun;
        CancellationToken token = Token();
        try
        {
            await ShowSavedAsync(token);
            if (_requests == null)
                RequestsLoading.Visibility = Visibility.Visible;
            (RobloxChatResult<List<FriendRequestInfo>> result, long owner) = await Task.Run(
                async () => (await RobloxFriends.GetRequestsAsync(token), (await RobloxChat.GetSelfAsync(token)).Value),
                token
            );
            if (run != _requestRun)
                return;
            bool sameOwner = owner == _requestsOwner;
            if (result.Status is RobloxChatStatus.RateLimited or RobloxChatStatus.Unavailable && _requests != null && (sameOwner || owner <= 0))
                return;
            List<FriendRequestInfo> requests = result.Value ?? new();
            Dictionary<long, FriendEntry> shown = (sameOwner ? _requests : null)?.ToDictionary(static entry => entry.UserId) ?? new();
            Dictionary<long, string> heads = new();
            _requestsOwner = owner;
            if (_requests == null || !sameOwner)
                SetRequests(BuildRequests(requests, heads, shown));
            if (requests.Count > 0)
                heads = await Task.Run(() => RobloxChat.GetHeadshotUrlsAsync(requests.Select(static request => request.UserId).ToList(), token), token);
            if (run != _requestRun)
                return;
            List<FriendEntry> entries = BuildRequests(requests, heads, shown);
            SetRequests(entries);
            if (owner > 0 && result.Status == RobloxChatStatus.Ready)
                _ = Task.Run(() => FriendsPageCache.SaveRequests(owner, entries));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            if (run == _requestRun)
                RequestsLoading.Visibility = Visibility.Collapsed;
        }
    }

    private static List<FriendEntry> BuildRequests(List<FriendRequestInfo> requests, Dictionary<long, string> heads, Dictionary<long, FriendEntry> shown) =>
        requests
            .DistinctBy(static request => request.UserId)
            .Select(request =>
            {
                FriendEntry? before = shown.GetValueOrDefault(request.UserId);
                string avatar = heads.GetValueOrDefault(request.UserId) ?? before?.AvatarUrl ?? string.Empty;
                return new FriendEntry
                {
                    UserId = request.UserId,
                    Name = request.Name,
                    DisplayName = request.DisplayName,
                    AvatarUrl = avatar,
                    AvatarFile = before?.AvatarUrl == avatar ? before.AvatarFile : null,
                    RequestedUtc = request.SentUtc,
                };
            })
            .ToList();

    private void SetRequests(List<FriendEntry> entries)
    {
        ShowRequestList(entries);
        RequestCountChanged?.Invoke(this, entries.Count);
    }

    private void ShowRequestList(List<FriendEntry> entries)
    {
        List<string> statuses = entries.Select(static entry => entry.RequestStatus).ToList();
        if (_requests != null && entries.SequenceEqual(_requests) && statuses.SequenceEqual(_requestStatuses))
            return;
        _requests = entries;
        _requestStatuses = statuses;
        RequestList.ItemsSource = entries;
        RequestsEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeclineAllButton.IsEnabled = entries.Count > 0;
        RequestsTitle.Text = Strings.Ui_Friends_Requests + " (" + entries.Count.ToString(CultureInfo.CurrentCulture) + ")";
        RequestsHeader.Text = entries.Count > 0 ? RequestsTitle.Text : Strings.Ui_Friends_Requests;
    }

    private static FriendEntry? EntryOf(object sender) => (sender as FrameworkElement)?.Tag as FriendEntry;

    private async Task RunAsync(Func<CancellationToken, Task<RobloxChatStatus>> action, Func<Task> after)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            CancellationToken token = Token();
            RobloxChatStatus status = await Task.Run(() => action(token), token);
            ShowStatus(Describe(status));
            if (status == RobloxChatStatus.Ready)
                await after();
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
        }
    }

    private void Join_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is FriendEntry entry && entry.CanJoin)
            HomePageViewModel.LaunchPlace(entry.Presence.PlaceId, entry.Presence.GameId.Length > 0 ? entry.Presence.GameId : null);
    }

    private void ViewGame_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is FriendEntry { CanViewGame: true } entry && Window.GetWindow(this) is MainWindow window)
            window.ShowLibraryGame(entry.Presence.PlaceId, entry.Presence.UniverseId, entry.Presence.LastLocation);
    }

    private void Message_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is FriendEntry entry)
            OpenChat(entry.UserId);
    }

    internal void OpenChat(long userId)
    {
        FriendTabs.SelectedItem = ChatTab;
        DropForeignChat();
        _ = EnsureChat().OpenWithAsync(userId);
    }

    private void Person_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is FriendEntry entry && Window.GetWindow(this) is MainWindow window)
            window.ShowUserProfile(entry.UserId, entry.DisplayName.Length > 0 ? entry.DisplayName : entry.Name);
    }

    private void Nickname_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not FriendEntry entry)
            return;
        _nicknameTarget = entry;
        NicknameTarget.Text = Strings.Ui_Friends_Nickname + ": " + entry.Handle;
        NicknameBox.Text = entry.Nickname;
        NicknameEditor.Visibility = Visibility.Visible;
        NicknameBox.Focus();
    }

    private void NicknameCancel_Click(object sender, RoutedEventArgs e) => CloseNickname();

    private void CloseNickname()
    {
        _nicknameTarget = null;
        NicknameEditor.Visibility = Visibility.Collapsed;
    }

    private void NicknameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _ = SaveNicknameAsync();
        else if (e.Key == Key.Escape)
            CloseNickname();
    }

    private void NicknameSave_Click(object sender, RoutedEventArgs e) => _ = SaveNicknameAsync();

    private async Task SaveNicknameAsync()
    {
        if (_nicknameTarget is not FriendEntry entry)
            return;
        string nickname = NicknameBox.Text.Trim();
        await RunAsync(
            token => RobloxFriends.SetNicknameAsync(entry.UserId, nickname, token),
            () =>
            {
                CloseNickname();
                return LoadFriendsAsync();
            }
        );
    }

    private void Unfriend_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not FriendEntry entry)
            return;
        if (
            Frontend.ShowMessageBox(string.Format(Strings.Ui_Friends_UnfriendConfirm, entry.Title), MessageBoxImage.Warning, MessageBoxButton.YesNo)
            != System.Windows.MessageBoxResult.Yes
        )
            return;
        _ = RunAsync(token => RobloxFriends.UnfriendAsync(entry.UserId, token), LoadFriendsAsync);
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is FriendEntry entry)
            _ = RunAsync(token => RobloxFriends.AcceptAsync(entry.UserId, token), RefreshAsync);
    }

    private void Decline_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is FriendEntry entry)
            _ = RunAsync(token => RobloxFriends.DeclineAsync(entry.UserId, token), LoadRequestsAsync);
    }

    private void DeclineAll_Click(object sender, RoutedEventArgs e) =>
        _ = RunAsync(RobloxFriends.DeclineAllAsync, LoadRequestsAsync);

    private void AddBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _ = AddAsync();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => _ = AddAsync();

    private async Task AddAsync()
    {
        string name = AddBox.Text.Trim().TrimStart('@');
        if (name.Length == 0 || _busy)
            return;
        AddButton.IsEnabled = false;
        try
        {
            CancellationToken token = Token();
            long id = await Task.Run(() => RobloxFriends.FindUserIdAsync(name, token), token);
            if (id <= 0)
            {
                ShowStatus(string.Format(Strings.Ui_Friends_UserNotFound, name));
                return;
            }
            RobloxChatStatus status = await Task.Run(() => RobloxFriends.SendRequestAsync(id, token), token);
            if (status == RobloxChatStatus.Ready)
            {
                AddBox.Text = string.Empty;
                ShowStatus(string.Format(Strings.Ui_Friends_RequestSent, name));
            }
            else
            {
                ShowStatus(Describe(status));
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            AddButton.IsEnabled = true;
        }
    }
}
