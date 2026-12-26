using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Integrations;
using Voidstrap.Models;
using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.ViewModels.Pages;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class FriendsPage : UiPage
{
    private List<FriendEntry> _friends = new();
    private CancellationTokenSource? _cts;
    private SessionChatWindow? _chat;
    private FriendEntry? _nicknameTarget;
    private bool _busy;
    private bool _loadingFriends;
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

    private void FriendTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != FriendTabs)
            return;
        if (FriendTabs.SelectedItem == ChatTab)
            EnsureChat();
        else if (FriendTabs.SelectedItem == RequestsTab)
            _ = LoadRequestsAsync();
    }

    public void ShowRequests() => FriendTabs.SelectedItem = RequestsTab;

    private CancellationToken Token()
    {
        _cts ??= new CancellationTokenSource();
        return _cts.Token;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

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
        FriendsLoading.Visibility = Visibility.Visible;
        try
        {
            RobloxChatResult<long> self = await Task.Run(() => RobloxChat.GetSelfAsync(token), token);
            if (self.Status != RobloxChatStatus.Ready)
            {
                SetFriends(new(), Describe(self.Status));
                return;
            }
            RobloxChatResult<List<RobloxChatUser>> friends = await Task.Run(() => RobloxChat.GetFriendsAsync(self.Value, token), token);
            if (friends.Status != RobloxChatStatus.Ready || friends.Value == null)
            {
                SetFriends(new(), Describe(friends.Status));
                return;
            }
            List<RobloxChatUser> users = friends.Value;
            List<long> ids = users.Select(static user => user.Id).ToList();
            Dictionary<long, string> heads = _friends.Where(static f => f.AvatarUrl.Length > 0).ToDictionary(static f => f.UserId, static f => f.AvatarUrl);
            Dictionary<long, FriendPresenceInfo> presence = _friends.ToDictionary(static f => f.UserId, static f => f.Presence);
            Dictionary<long, DateTimeOffset> lastOnline = new();
            Dictionary<long, string> nicknames = _friends.Where(static f => f.Nickname.Length > 0).ToDictionary(static f => f.UserId, static f => f.Nickname);
            Dictionary<long, string> games = new();
            void Publish() => SetFriends(Build(users, heads, presence, lastOnline, nicknames, games), null);
            Publish();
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
                    heads = headsTask.Result;
                else if (done == presenceTask)
                {
                    presence = presenceTask.Result;
                    List<long> universes = presence.Values.Select(static p => p.UniverseId).ToList();
                    gamesTask = Task.Run(() => RobloxFriends.GetGameThumbnailsAsync(universes, token), token);
                    pending.Add(gamesTask);
                }
                else if (done == lastTask)
                    lastOnline = lastTask.Result;
                else if (done == nickTask)
                    nicknames = nickTask.Result;
                else if (done == gamesTask)
                    games = gamesTask.Result;
                Publish();
            }
            _loadedAt = DateTime.UtcNow;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            SetFriends(new(), Strings.Ui_Friends_Failed);
        }
        finally
        {
            _loadingFriends = false;
            FriendsLoading.Visibility = Visibility.Collapsed;
        }
    }

    private static List<FriendEntry> Build(
        List<RobloxChatUser> users,
        Dictionary<long, string> heads,
        Dictionary<long, FriendPresenceInfo> presence,
        Dictionary<long, DateTimeOffset> lastOnline,
        Dictionary<long, string> nicknames,
        Dictionary<long, string> games
    )
    {
        return users
            .Select(user =>
            {
                FriendPresenceInfo info = presence.GetValueOrDefault(user.Id) ?? new FriendPresenceInfo();
                return new FriendEntry
                {
                    UserId = user.Id,
                    Name = user.Name,
                    DisplayName = user.DisplayName,
                    Nickname = nicknames.GetValueOrDefault(user.Id) ?? string.Empty,
                    AvatarUrl = heads.GetValueOrDefault(user.Id) ?? string.Empty,
                    Presence = info,
                    LastOnline = lastOnline.TryGetValue(user.Id, out DateTimeOffset when) ? when : null,
                    GameImage = info.Kind == FriendPresenceKind.InGame ? games.GetValueOrDefault(info.UniverseId) : null,
                };
            })
            .OrderByDescending(static entry => entry.Presence.Kind == FriendPresenceKind.InGame ? 3 : entry.IsOnline ? 2 : 0)
            .ThenByDescending(static entry => entry.LastOnline ?? DateTimeOffset.MinValue)
            .ToList();
    }

    public Task PreloadAsync() => RefreshAsync();

    private void SetFriends(List<FriendEntry> entries, string? error)
    {
        _friends = entries;
        ShowStatus(error);
        FriendsHeader.Text = string.Format(Strings.Ui_Friends_Header, entries.Count(static entry => entry.IsOnline));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text.Trim();
        List<FriendEntry> shown = query.Length == 0
            ? _friends
            : _friends
                .Where(entry =>
                    entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || entry.Nickname.Contains(query, StringComparison.OrdinalIgnoreCase)
                )
                .ToList();
        FriendList.ItemsSource = shown;
        FriendsEmpty.Text = Strings.Ui_Friends_NoFriends;
        FriendsEmpty.Visibility = shown.Count == 0 && StatusText.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async Task LoadRequestsAsync()
    {
        const string LOG_IDENT = "FriendsPage::LoadRequestsAsync";
        CancellationToken token = Token();
        RequestsLoading.Visibility = Visibility.Visible;
        try
        {
            RobloxChatResult<List<FriendRequestInfo>> result = await Task.Run(() => RobloxFriends.GetRequestsAsync(token), token);
            List<FriendRequestInfo> requests = result.Value ?? new();
            Dictionary<long, string> heads = requests.Count == 0
                ? new()
                : await Task.Run(() => RobloxChat.GetHeadshotUrlsAsync(requests.Select(static request => request.UserId).ToList(), token), token);
            List<FriendEntry> entries = requests
                .Select(request => new FriendEntry
                {
                    UserId = request.UserId,
                    Name = request.Name,
                    DisplayName = request.DisplayName,
                    AvatarUrl = heads.GetValueOrDefault(request.UserId) ?? string.Empty,
                    RequestedUtc = request.SentUtc,
                })
                .ToList();
            SetRequests(entries);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            RequestsLoading.Visibility = Visibility.Collapsed;
        }
    }

    private void SetRequests(List<FriendEntry> entries)
    {
        RequestList.ItemsSource = entries;
        RequestsEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeclineAllButton.IsEnabled = entries.Count > 0;
        RequestsTitle.Text = Strings.Ui_Friends_Requests + " (" + entries.Count.ToString(CultureInfo.CurrentCulture) + ")";
        RequestsHeader.Text = entries.Count > 0 ? Strings.Ui_Friends_Requests + " (" + entries.Count.ToString(CultureInfo.CurrentCulture) + ")" : Strings.Ui_Friends_Requests;
        RequestCountChanged?.Invoke(this, entries.Count);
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
