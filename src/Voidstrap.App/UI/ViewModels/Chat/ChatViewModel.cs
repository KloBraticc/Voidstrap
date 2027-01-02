using System.Collections.ObjectModel;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Chat;

public sealed class ChatViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private const int MaxLines = 300;

    private const int ChatsLeftBeforeMore = 8;

    private const int PresenceBatch = 100;

    private static readonly TimeSpan LivelyPause = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan CalmPause = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan LimitedPause = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan LivelyFor = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan PeopleEvery = TimeSpan.FromSeconds(18);

    private static readonly TimeSpan PresenceEvery = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan TypingEvery = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan SameMessageWithin = TimeSpan.FromMinutes(2);

    private readonly CancellationTokenSource _lifetime = new();

    private readonly SemaphoreSlim _sending = new(1, 1);

    private readonly Dictionary<string, ChatRow> _chats = new(StringComparer.Ordinal);

    private readonly Dictionary<long, ChatRow> _friends = [];

    private readonly HashSet<string> _lineIds = new(StringComparer.Ordinal);

    private CancellationTokenSource? _watch;

    private readonly Dictionary<long, string> _gameIcons = [];

    private Dictionary<long, FriendPresenceInfo> _presence = [];

    private ObservableCollection<ChatLine> _lines = [];

    private ChatRow? _open;

    private FriendEntry? _partner;

    private long _selfId;

    private long _speakerId;

    private string _search = string.Empty;

    private string _peopleNotice = string.Empty;

    private string _talkNotice = string.Empty;

    private string? _peopleCursor;

    private string? _olderCursor;

    private bool _isLoading;

    private bool _isJoining;

    private bool _isAttentive = true;

    private bool _loadingPeople;

    private bool _loadingOlder;

    private bool _unseen;

    private string? _joinProblem;

    private bool _disposed;

    private DateTime _livelyUntil;

    private DateTime _limitedUntil;

    private DateTime _olderAfter;

    private DateTime _typedUtc;

    private readonly CancellationToken _token;

    public ChatViewModel()
    {
        _token = _lifetime.Token;
    }

    public event Action<long, ChatMood>? Spoke;

    public ObservableCollection<ChatRow> People { get; } = [];

    public ObservableCollection<ChatLine> Lines
    {
        get => _lines;
        private set => SetProperty(ref _lines, value);
    }

    public ChatRow? Open
    {
        get => _open;
        private set
        {
            if (!SetProperty(ref _open, value))
                return;
            OnPropertyChanged(nameof(HasOpen));
            OnPropertyChanged(nameof(CanWrite));
        }
    }

    public bool HasOpen => _open != null;

    public bool CanWrite => _open?.Chat != null;

    public FriendEntry? Partner
    {
        get => _partner;
        private set
        {
            _joinProblem = null;
            _partner = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PartnerStatus));
            OnPropertyChanged(nameof(HasGameIcon));
            OnPropertyChanged(nameof(HasPresenceDot));
            OnPropertyChanged(nameof(CanJoin));
        }
    }

    public bool HasGameIcon => _partner?.GameImage != null;

    public bool HasPresenceDot => _partner is { GameImage: null };

    public string? PartnerStatus => _joinProblem ?? _partner?.Status;

    public bool CanJoin => _partner?.CanJoin == true && !_isJoining;

    public long SelfId
    {
        get => _selfId;
        private set => SetProperty(ref _selfId, value);
    }

    public long SpeakerId
    {
        get => _speakerId;
        private set => SetProperty(ref _speakerId, value);
    }

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value))
                ArrangePeople();
        }
    }

    public string PeopleNotice
    {
        get => _peopleNotice;
        private set => SetProperty(ref _peopleNotice, value);
    }

    public string TalkNotice
    {
        get => _talkNotice;
        private set => SetProperty(ref _talkNotice, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool IsAttentive
    {
        get => _isAttentive;
        set
        {
            _isAttentive = value;
            if (value)
                MarkSeen();
        }
    }

    public bool IsPaused { get; set; }

    public bool IsAtEnd { get; set; } = true;

    internal static string NameOf(long userId) =>
        RobloxChat.GetCachedUser(userId)?.Label ?? (userId > 0 ? userId.ToString(CultureInfo.InvariantCulture) : "Roblox");

    public async Task ShowKnownAsync()
    {
        if (_disposed || _selfId > 0)
            return;
        RobloxChatResult<long> self = await RobloxChat.GetSelfAsync(_token);
        if (_disposed || _selfId > 0 || self.Status != RobloxChatStatus.Ready)
            return;
        SignIn(self.Value);
        if (_open == null && NewestChat() is { } newest && RobloxChatMemory.Messages(_selfId, newest.Chat!.Id) != null)
            Show(newest);
    }

    public async Task WatchAsync()
    {
        if (_disposed || _watch != null)
            return;
        using CancellationTokenSource watch = CancellationTokenSource.CreateLinkedTokenSource(_token);
        _watch = watch;
        try
        {
            LeaveOtherAccount();
            OpenNewest();
            await WatchAsync(watch.Token);
        }
        catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
        finally
        {
            if (_watch == watch)
                _watch = null;
        }
    }

    private void LeaveOtherAccount()
    {
        if (_selfId > 0 && RobloxChat.KnownSelf() != _selfId)
            SignOut();
    }

    public void StopWatching()
    {
        _watch?.Cancel();
        _watch = null;
    }

    private async Task WatchAsync(CancellationToken token)
    {
        DateTime peopleDue = DateTime.MinValue;
        DateTime presenceDue = DateTime.MinValue;
        while (true)
        {
            DateTime now = DateTime.UtcNow;
            if (now >= _limitedUntil && !IsPaused)
            {
                await TryAsync(RefreshLinesAsync, token);
                if (now >= peopleDue)
                {
                    await TryAsync(RefreshPeopleAsync, token);
                    peopleDue = now + PeopleEvery;
                }
                if (now >= presenceDue && _selfId > 0)
                {
                    await TryAsync(RefreshPresenceAsync, token);
                    presenceDue = now + PresenceEvery;
                }
            }
            await Task.Delay(_isAttentive && DateTime.UtcNow < _livelyUntil ? LivelyPause : CalmPause, token);
        }
    }

    private async Task TryAsync(Func<CancellationToken, Task> action, CancellationToken token)
    {
        const string LOG_IDENT = "ChatViewModel::TryAsync";
        try
        {
            await action(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A chat update failed: " + ex.Message);
            if (_disposed)
                return;
            IsLoading = false;
            ShowFailure(RobloxChatStatus.Unavailable);
        }
    }

    private void SignIn(long selfId)
    {
        SelfId = selfId;
        foreach (RobloxChatUser friend in RobloxChatMemory.Friends(selfId) ?? [])
            FriendRow(friend.Id).Show(friend);
        if (RobloxChatMemory.Conversations(selfId) is { } known)
            ShowChats(known);
    }

    private void SignOut()
    {
        _chats.Clear();
        _friends.Clear();
        _presence.Clear();
        _peopleCursor = null;
        People.Clear();
        ClearTalk();
        Open = null;
        Partner = null;
        SpeakerId = 0;
        SelfId = 0;
        TalkNotice = string.Empty;
    }

    private void ShowFailure(RobloxChatStatus status)
    {
        if (status == RobloxChatStatus.RateLimited)
            _limitedUntil = DateTime.UtcNow + LimitedPause;
        if (People.Count == 0 && _search.Length == 0)
            PeopleNotice = Describe(status);
        if (_open != null && Lines.Count == 0)
            TalkNotice = Describe(status);
    }

    private static string Describe(RobloxChatStatus status) =>
        status switch
        {
            RobloxChatStatus.NotSignedIn or RobloxChatStatus.SignInExpired => Strings.Ui_Friends_SignIn,
            RobloxChatStatus.RateLimited => Strings.Ui_Mods_StudioPlugins_RateLimited,
            _ => Strings.Ui_Friends_Failed,
        };

    private async Task RefreshPeopleAsync(CancellationToken token)
    {
        if (People.Count == 0 && _search.Length == 0 && PeopleNotice.Length == 0)
            PeopleNotice = Strings.Ui_Misc2_LoadingYourChats;
        RobloxChatResult<long> self = await RobloxChat.GetSelfAsync(token);
        if (self.Status != RobloxChatStatus.Ready)
        {
            if (_selfId > 0 && self.Status != RobloxChatStatus.Unavailable)
                SignOut();
            ShowFailure(self.Status);
            return;
        }
        if (_selfId > 0 && _selfId != self.Value)
            SignOut();
        if (_selfId == 0)
            SignIn(self.Value);
        OpenNewest();
        RobloxChatResult<List<RobloxConversation>> chats = await RobloxChat.GetConversationsAsync(null, token);
        if (chats.Status != RobloxChatStatus.Ready || chats.Value == null)
        {
            ShowFailure(chats.Status);
            return;
        }
        RobloxChatMemory.Remember(self.Value, chats.Value);
        ForgetGone(chats.Value, string.IsNullOrEmpty(chats.Cursor));
        if (_chats.Count <= chats.Value.Count || _peopleCursor == null)
            _peopleCursor = chats.Cursor ?? string.Empty;
        ShowChats(chats.Value);
        OpenNewest();
        await LoadAvatarsAsync(chats.Value.Select(chat => chat.PartnerOf(_selfId)), token);
        if (RobloxChatMemory.Friends(_selfId) == null)
            await LoadFriendsAsync(token);
        await LoadAvatarsAsync(_friends.Keys, token);
    }

    private async Task LoadFriendsAsync(CancellationToken token)
    {
        long selfId = _selfId;
        RobloxChatResult<List<RobloxChatUser>> friends = await RobloxChat.GetFriendsAsync(selfId, token);
        if (friends.Value == null || selfId != _selfId)
            return;
        RobloxChatMemory.Remember(selfId, friends.Value);
        foreach (RobloxChatUser friend in friends.Value)
            FriendRow(friend.Id).Show(friend);
        ArrangePeople();
    }

    private async Task LoadAvatarsAsync(IEnumerable<long> userIds, CancellationToken token)
    {
        await RobloxChatMemory.LoadAvatarsAsync(userIds, token);
        foreach (ChatRow row in _friends.Values.Concat(_chats.Values))
            row.ShowAvatar();
    }

    public async Task LoadMorePeopleAsync(int lastShown)
    {
        if (_loadingPeople || _disposed || string.IsNullOrEmpty(_peopleCursor) || _search.Length > 0 || lastShown < _chats.Count - ChatsLeftBeforeMore)
            return;
        _loadingPeople = true;
        try
        {
            string cursor = _peopleCursor;
            RobloxChatResult<List<RobloxConversation>> chats = await RobloxChat.GetConversationsAsync(cursor, _token);
            if (chats.Value == null || cursor != _peopleCursor)
                return;
            int before = _chats.Count;
            ShowChats(chats.Value);
            _peopleCursor = _chats.Count == before ? string.Empty : chats.Cursor ?? string.Empty;
            await LoadAvatarsAsync(chats.Value.Select(chat => chat.PartnerOf(_selfId)), _token);
        }
        finally
        {
            _loadingPeople = false;
        }
    }

    private ChatRow FriendRow(long userId)
    {
        if (!_friends.TryGetValue(userId, out ChatRow? row))
            _friends[userId] = row = new ChatRow(userId);
        return row;
    }

    private ChatRow RowOf(RobloxConversation chat)
    {
        if (_chats.TryGetValue(chat.Id, out ChatRow? row))
            return row;
        long partner = chat.PartnerOf(_selfId);
        return _chats[chat.Id] = chat.IsGroup || partner <= 0 || FriendRow(partner) is { Chat: not null } ? new ChatRow(partner) : FriendRow(partner);
    }

    private void ShowChats(List<RobloxConversation> chats)
    {
        foreach (RobloxConversation chat in chats)
        {
            ChatRow row = RowOf(chat);
            row.Show(chat, _selfId);
            if (row != _open)
                continue;
            _unseen |= row.Unread > 0;
            row.Unread = 0;
        }
        ArrangePeople();
    }

    private void ForgetGone(List<RobloxConversation> newest, bool isWholeList)
    {
        DateTimeOffset oldest = isWholeList || newest.Count == 0 ? DateTimeOffset.MinValue : newest.Min(static chat => chat.UpdatedUtc);
        HashSet<string> current = newest.Select(static chat => chat.Id).ToHashSet(StringComparer.Ordinal);
        foreach ((string id, ChatRow row) in _chats.ToList())
        {
            if (row == _open || current.Contains(id) || !isWholeList && row.UpdatedUtc <= oldest)
                continue;
            _chats.Remove(id);
            if (_friends.GetValueOrDefault(row.UserId) != row)
                continue;
            _friends.Remove(row.UserId);
            if (RobloxChatMemory.Friends(_selfId)?.Find(friend => friend.Id == row.UserId) is { } friend)
                FriendRow(friend.Id).Show(friend);
        }
    }

    private void ArrangePeople()
    {
        List<ChatRow> everyone = _chats
            .Values.OrderByDescending(static row => row.UpdatedUtc)
            .Concat((RobloxChatMemory.Friends(_selfId) ?? []).Select(friend => FriendRow(friend.Id)).Where(static row => row.Chat == null))
            .ToList();
        IReadOnlyList<ChatRow> wanted = SearchFilter.Apply(everyone, _search, static row => [row.Title, row.Handle, row.Preview]);
        Replace(wanted);
        PeopleNotice =
            wanted.Count > 0 ? string.Empty
            : everyone.Count > 0 ? Strings.Ui_Home_NoMatches
            : Strings.Ui_Friends_NoFriends;
    }

    private void Replace(IReadOnlyList<ChatRow> wanted)
    {
        HashSet<ChatRow> kept = [.. wanted];
        for (int index = People.Count - 1; index >= 0; index--)
        {
            if (!kept.Contains(People[index]))
                People.RemoveAt(index);
        }
        for (int index = 0; index < wanted.Count; index++)
        {
            if (index < People.Count && People[index] == wanted[index])
                continue;
            int from = People.IndexOf(wanted[index]);
            if (from < 0)
                People.Insert(index, wanted[index]);
            else
                People.Move(from, index);
        }
        OnPropertyChanged(nameof(Open));
    }

    private async Task RefreshPresenceAsync(CancellationToken token)
    {
        long[] people = People.Select(static row => row.UserId).Prepend(_speakerId).Where(static id => id > 0).Distinct().Take(PresenceBatch).ToArray();
        if (people.Length == 0)
            return;
        Dictionary<long, FriendPresenceInfo> found = await Task.Run(() => RobloxFriends.GetPresenceAsync(people, token, null, false), token);
        if (found.Count == 0)
            return;
        _presence = found;
        ShowPresence();
        long[] unknown = found.Values.Select(static presence => presence.UniverseId).Where(id => id > 0 && !_gameIcons.ContainsKey(id)).Distinct().ToArray();
        if (unknown.Length == 0)
            return;
        foreach ((long universeId, string icon) in await RobloxFriends.GetGameIconsAsync(unknown, token))
            _gameIcons[universeId] = icon;
        ShowPresence();
    }

    private void ShowPresence()
    {
        foreach (ChatRow row in People.Where(static row => row.Chat?.IsGroup != true))
        {
            FriendPresenceInfo? presence = _presence.GetValueOrDefault(row.UserId);
            row.IsOnline = presence is { Kind: not FriendPresenceKind.Offline };
            row.GameIcon = IconOf(presence);
        }
        ShowPartner();
    }

    private string? IconOf(FriendPresenceInfo? presence) =>
        presence is { Kind: FriendPresenceKind.InGame } ? _gameIcons.GetValueOrDefault(presence.UniverseId) : null;

    private void ShowPartner()
    {
        if (_open is not { UserId: > 0 } row || row.Chat?.IsGroup == true || !_presence.TryGetValue(row.UserId, out FriendPresenceInfo? presence))
        {
            Partner = null;
            return;
        }
        DateTimeOffset? seen = RobloxFriends.GetLastOnline([row.UserId]).TryGetValue(row.UserId, out DateTimeOffset when) ? when : null;
        Partner = new FriendEntry { UserId = row.UserId, Presence = presence, GameImage = IconOf(presence), LastOnline = seen };
    }

    private ChatRow? NewestChat() => People.FirstOrDefault(static row => row.Chat != null);

    private void OpenNewest()
    {
        if (_open == null && _search.Length == 0 && NewestChat() is { } newest)
            _ = OpenAsync(newest);
    }

    public async Task OpenWithAsync(long userId)
    {
        if (_disposed || userId <= 0)
            return;
        LeaveOtherAccount();
        await ShowKnownAsync();
        if (_disposed)
            return;
        ChatRow row = _chats.Values.FirstOrDefault(row => row.UserId == userId && row.Chat?.IsGroup == false) ?? FriendRow(userId);
        if (row.Title.Length == 0)
        {
            await RobloxChat.ResolveUsersAsync([userId], _token);
            row.Show(RobloxChat.GetCachedUser(userId) ?? new RobloxChatUser { Id = userId, Name = userId.ToString(CultureInfo.InvariantCulture) });
        }
        Search = string.Empty;
        ArrangePeople();
        await OpenAsync(row);
    }

    public async Task OpenAsync(ChatRow row)
    {
        const string LOG_IDENT = "ChatViewModel::OpenAsync";
        if (_disposed || row == _open && (row.Chat != null || _isLoading))
            return;
        Show(row);
        try
        {
            IsLoading = Lines.Count == 0;
            if (row.Chat != null || await StartChatAsync(row))
                await RefreshLinesAsync(_token);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The chat could not be opened: " + ex.Message);
            if (row == _open)
                ShowFailure(RobloxChatStatus.Unavailable);
        }
        finally
        {
            if (row == _open)
                IsLoading = false;
        }
    }

    private void Show(ChatRow row)
    {
        ClearTalk();
        Open = row;
        SpeakerId = row.UserId;
        ShowPartner();
        _livelyUntil = DateTime.UtcNow + LivelyFor;
        _unseen = row.Unread > 0;
        row.Unread = 0;
        if (row.Chat is { } chat && RobloxChatMemory.Messages(_selfId, chat.Id) is { } known)
            ShowPage(row, known, false);
        else
            Lines = new ObservableCollection<ChatLine>(row.Outbox);
    }

    private async Task<bool> StartChatAsync(ChatRow row)
    {
        RobloxChatResult<RobloxConversation> started = await RobloxChat.OpenDirectAsync(row.UserId, _token);
        if (_disposed)
            return false;
        if (started.Value is { } chat)
        {
            _chats[chat.Id] = row;
            row.Show(chat, _selfId);
            ArrangePeople();
        }
        if (row != _open)
            return false;
        OnPropertyChanged(nameof(CanWrite));
        if (row.Chat != null)
            return true;
        ShowFailure(started.Status);
        if (started.Status == RobloxChatStatus.Unavailable)
            TalkNotice = Strings.Ui_Chat_NotAllowed;
        return false;
    }

    private void ClearTalk()
    {
        Lines = [];
        _lineIds.Clear();
        _olderCursor = null;
        _unseen = false;
        IsLoading = false;
        IsAtEnd = true;
        TalkNotice = string.Empty;
    }

    private async Task RefreshLinesAsync(CancellationToken token)
    {
        if (_open is not { Chat: { } chat } row)
            return;
        long selfId = _selfId;
        RobloxChatResult<List<RobloxChatMessage>> result = await RobloxChat.GetMessagesAsync(chat.Id, null, token);
        if (_disposed || row != _open || selfId != _selfId)
            return;
        if (result.Status != RobloxChatStatus.Ready || result.Value == null)
        {
            ShowFailure(result.Status);
            return;
        }
        RobloxChatPage page = new(result.Value, result.Cursor);
        RobloxChatMemory.Remember(selfId, chat.Id, page);
        ShowPage(row, page, _lineIds.Count > 0);
        TalkNotice = Lines.Count == 0 ? Strings.Ui_Chat_SayHi : string.Empty;
        MarkSeen();
    }

    private void ShowPage(ChatRow row, RobloxChatPage page, bool isUpdate)
    {
        List<ChatLine> fresh = [];
        HashSet<string> known = new(_lineIds, StringComparer.Ordinal);
        if (!page.Messages.Exists(message => known.Contains(message.Id)) || Lines.Count > MaxLines && IsAtEnd)
        {
            _lineIds.Clear();
            _olderCursor = page.Cursor;
            List<ChatLine> lines = [];
            foreach (RobloxChatMessage message in page.Messages)
            {
                if (!_lineIds.Add(message.Id))
                    continue;
                ChatLine line = LineOf(row, message);
                lines.Add(line);
                if (!known.Contains(message.Id))
                    fresh.Add(line);
            }
            Lines = new ObservableCollection<ChatLine>(lines.Concat(row.Outbox));
        }
        else
        {
            foreach (RobloxChatMessage message in page.Messages)
            {
                if (!_lineIds.Add(message.Id))
                    continue;
                ChatLine line = LineOf(row, message);
                if (Lines.Contains(line))
                    continue;
                int index = Lines.Count;
                while (index > 0 && (Lines[index - 1].Id.Length == 0 || Lines[index - 1].CreatedUtc > line.CreatedUtc))
                    index--;
                line.IsNew = isUpdate;
                Lines.Insert(index, line);
                fresh.Add(line);
            }
            if (fresh.Count == 0)
                return;
        }
        FollowUp(row);
        if (page.Messages.Count > 0 && row.ShowLast(page.Messages[^1], _selfId))
            ArrangePeople();
        if (!isUpdate)
            return;
        _livelyUntil = DateTime.UtcNow + LivelyFor;
        _unseen |= fresh.Exists(static line => !line.IsMine);
        foreach (ChatLine line in fresh.Where(static line => !line.IsNotice).GroupBy(static line => line.SenderId).Select(static lines => lines.Last()))
            Spoke?.Invoke(line.SenderId, ChatMoods.Read(line.Text));
    }

    private ChatLine LineOf(ChatRow row, RobloxChatMessage message)
    {
        ChatLine? sent = message.SenderId != _selfId
            ? null
            : row.Outbox.Find(line => line.Text == message.Content && (message.CreatedUtc - line.CreatedUtc).Duration() < SameMessageWithin);
        if (sent == null)
            return ChatLine.From(message, _selfId);
        row.Outbox.Remove(sent);
        sent.Confirm(message);
        return sent;
    }

    private void FollowUp(ChatRow row)
    {
        bool isGroup = row.Chat?.IsGroup == true;
        ChatLine? previous = null;
        foreach (ChatLine line in Lines)
        {
            line.Follow(previous, isGroup);
            previous = line;
        }
        if (isGroup && Lines.LastOrDefault(static line => !line.IsMine && !line.IsNotice) is { } last)
            SpeakerId = last.SenderId;
    }

    public async Task<bool> LoadOlderAsync(Func<Task> holdPlace)
    {
        if (_loadingOlder || _disposed || _open is not { Chat: { } chat } row || _olderCursor is not { Length: > 0 } cursor || DateTime.UtcNow < _olderAfter)
            return false;
        _loadingOlder = true;
        _olderAfter = DateTime.UtcNow + CalmPause;
        try
        {
            RobloxChatResult<List<RobloxChatMessage>> page = await RobloxChat.GetMessagesAsync(chat.Id, cursor, _token);
            if (page.Value == null)
                return false;
            _olderAfter = DateTime.MinValue;
            await holdPlace();
            if (_disposed || row != _open || cursor != _olderCursor)
                return false;
            List<RobloxChatMessage> older = page.Value.FindAll(message => _lineIds.Add(message.Id));
            _olderCursor = older.Count == 0 || page.Cursor == cursor ? null : page.Cursor;
            for (int index = 0; index < older.Count; index++)
                Lines.Insert(index, ChatLine.From(older[index], _selfId));
            FollowUp(row);
            return older.Count > 0;
        }
        finally
        {
            _loadingOlder = false;
        }
    }

    public async Task SendAsync()
    {
        if (_disposed || _open is not { Chat: not null } row || row.Draft.Trim() is not { Length: > 0 } text)
            return;
        row.Draft = string.Empty;
        ChatLine line = ChatLine.Draft(text, _selfId);
        row.Outbox.Add(line);
        Lines.Add(line);
        FollowUp(row);
        TalkNotice = string.Empty;
        Spoke?.Invoke(_selfId, ChatMoods.Read(text));
        await DeliverAsync(row, line);
    }

    public async Task RetryAsync(ChatLine line)
    {
        if (_disposed || !line.IsFailed || _open is not { Chat: not null } row || !row.Outbox.Contains(line))
            return;
        line.Retry();
        await DeliverAsync(row, line);
    }

    private async Task DeliverAsync(ChatRow row, ChatLine line)
    {
        const string LOG_IDENT = "ChatViewModel::DeliverAsync";
        _livelyUntil = DateTime.UtcNow + LivelyFor;
        RobloxChatResult<RobloxChatMessage> result = RobloxChatResult<RobloxChatMessage>.Fail(RobloxChatStatus.Unavailable);
        try
        {
            await _sending.WaitAsync(_token);
            try
            {
                result = await RobloxChat.SendMessageAsync(row.Chat!.Id, line.Text, _token);
            }
            finally
            {
                _sending.Release();
            }
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The message could not be sent: " + ex.Message);
        }
        if (_disposed || !row.Outbox.Contains(line))
            return;
        if (result.Status != RobloxChatStatus.Ready)
        {
            line.Fail();
            return;
        }
        if (result.Value is not { } sent)
            return;
        row.Outbox.Remove(line);
        bool isShown = row == _open && Lines.Contains(line);
        if (!isShown || _lineIds.Add(sent.Id))
            line.Confirm(sent);
        else
            Lines.Remove(line);
        if (isShown)
            FollowUp(row);
        if (row.ShowLast(sent, _selfId))
            ArrangePeople();
    }

    public async Task NoteTypingAsync()
    {
        DateTime now = DateTime.UtcNow;
        if (_disposed || _open is not { Chat: { } chat } || now - _typedUtc < TypingEvery)
            return;
        _typedUtc = now;
        _livelyUntil = now + LivelyFor;
        await TellAsync(RobloxChat.SendTypingAsync, chat.Id);
    }

    private void MarkSeen()
    {
        if (_disposed || !_unseen || !_isAttentive || IsPaused || _watch == null || _open?.Chat is not { } chat)
            return;
        _unseen = false;
        _ = TellAsync(RobloxChat.MarkReadAsync, chat.Id);
    }

    private async Task TellAsync(Func<string, CancellationToken, Task> tell, string chatId)
    {
        const string LOG_IDENT = "ChatViewModel::TellAsync";
        try
        {
            await tell(chatId, _token);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Roblox could not be told about the chat: " + ex.Message);
        }
    }

    public async Task JoinAsync()
    {
        if (_disposed || _isJoining || _partner == null || _open is not { } row)
            return;
        _isJoining = true;
        OnPropertyChanged(nameof(CanJoin));
        try
        {
            string? problem = await JoinAlerts.JoinAsync(row.UserId, row.Title, _token);
            if (row == _open)
                _joinProblem = problem;
        }
        catch (OperationCanceledException) when (_disposed) { }
        finally
        {
            _isJoining = false;
            OnPropertyChanged(nameof(CanJoin));
            OnPropertyChanged(nameof(PartnerStatus));
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopWatching();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
