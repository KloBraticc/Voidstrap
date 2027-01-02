using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Chat;

public sealed class ChatRow(long userId) : NotifyPropertyChangedViewModel
{
    private string _title = string.Empty;

    private string _preview = string.Empty;

    private string? _shownMessageId;

    private int _unread;

    private bool _isOnline;

    private string? _avatar;

    private string? _gameIcon;

    private string _when = string.Empty;

    private string _draft = string.Empty;

    public long UserId { get; } = userId;

    public RobloxConversation? Chat { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public string Handle { get; private set; } = string.Empty;

    internal List<ChatLine> Outbox { get; } = [];

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Preview
    {
        get => _preview;
        private set => SetProperty(ref _preview, value);
    }

    public int Unread
    {
        get => _unread;
        set
        {
            if (!SetProperty(ref _unread, value))
                return;
            OnPropertyChanged(nameof(HasUnread));
            OnPropertyChanged(nameof(UnreadText));
        }
    }

    public bool HasUnread => _unread > 0;

    public string UnreadText => _unread > 99 ? "99+" : _unread.ToString(CultureInfo.CurrentCulture);

    public bool IsOnline
    {
        get => _isOnline;
        set => SetProperty(ref _isOnline, value);
    }

    public string? GameIcon
    {
        get => _gameIcon;
        set => SetProperty(ref _gameIcon, value);
    }

    public string When
    {
        get => _when;
        private set => SetProperty(ref _when, value);
    }

    public string? Avatar
    {
        get => _avatar;
        private set => SetProperty(ref _avatar, value);
    }

    public string Draft
    {
        get => _draft;
        set => SetProperty(ref _draft, value);
    }

    public void Show(RobloxChatUser friend)
    {
        Handle = "@" + friend.Name;
        ShowAvatar();
        if (Chat != null)
            return;
        Title = friend.Label;
        Preview = Handle;
    }

    public void Show(RobloxConversation chat, long selfId)
    {
        bool isOlder = chat.LastMessage == null || chat.LastMessage.CreatedUtc < UpdatedUtc;
        Chat = chat;
        ShowAvatar();
        Title = TitleOf(chat, selfId);
        Unread = chat.LastMessage?.Id == _shownMessageId ? 0 : chat.Unread;
        if (isOlder && _shownMessageId != null)
            return;
        Preview = PreviewOf(chat.LastMessage, selfId);
        UpdatedUtc = chat.UpdatedUtc;
        When = ShortTime(UpdatedUtc.ToLocalTime(), DateTimeOffset.Now);
    }

    public bool ShowLast(RobloxChatMessage message, long selfId)
    {
        _shownMessageId = message.Id;
        if (message.CreatedUtc < UpdatedUtc && Preview.Length > 0)
            return false;
        Preview = PreviewOf(message, selfId);
        bool moves = message.CreatedUtc > UpdatedUtc;
        UpdatedUtc = moves ? message.CreatedUtc : UpdatedUtc;
        When = ShortTime(UpdatedUtc.ToLocalTime(), DateTimeOffset.Now);
        return moves;
    }

    public void ShowAvatar() => Avatar = RobloxChatMemory.AvatarOf(UserId) ?? Avatar;

    private static string TitleOf(RobloxConversation chat, long selfId) =>
        !string.IsNullOrWhiteSpace(chat.Name)
            ? chat.Name
            : string.Join(", ", chat.ParticipantIds.Where(id => id != selfId).Take(4).Select(ChatViewModel.NameOf).DefaultIfEmpty(Strings.Ui_Misc2_Chat));

    private static string ShortTime(DateTimeOffset when, DateTimeOffset now) =>
        when.Year <= 1 ? string.Empty
        : when.Date == now.Date ? when.ToString("t", CultureInfo.CurrentCulture)
        : when.ToString(now.Date - when.Date < TimeSpan.FromDays(7) ? "ddd" : "d MMM", Locale.CurrentCulture);

    private static string PreviewOf(RobloxChatMessage? message, long selfId)
    {
        if (message == null)
            return string.Empty;
        string text = (message.Content.Length > 0 ? message.Content : Strings.Ui_Chat_Hidden).ReplaceLineEndings(" ");
        return message.SenderId == selfId ? string.Format(Locale.CurrentCulture, Strings.Ui_Chat_You, text) : text;
    }
}
