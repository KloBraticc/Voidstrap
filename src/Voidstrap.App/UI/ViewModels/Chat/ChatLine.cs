namespace Voidstrap.UI.ViewModels.Chat;

public sealed class ChatLine
{
    private const double CloseGap = 3;

    private const double WideGap = 12;

    private static readonly TimeSpan NearbyTime = TimeSpan.FromMinutes(20);

    private ChatLine(string id, long senderId, bool isMine, DateTimeOffset createdUtc, string text)
    {
        Id = id;
        SenderId = senderId;
        IsMine = isMine;
        CreatedUtc = createdUtc;
        Text = text;
    }

    public static ChatLine From(RobloxChatMessage message, long selfId) =>
        new(message.Id, message.SenderId, message.SenderId == selfId, message.CreatedUtc, TextOf(message)) { IsHidden = message.Moderated };

    public static ChatLine Draft(string text, long selfId) =>
        new(string.Empty, selfId, true, DateTimeOffset.UtcNow, text) { IsSending = true, IsNew = true };

    public event Action? Changed;

    public string Id { get; private set; }

    public long SenderId { get; }

    public bool IsMine { get; }

    public bool IsNotice => SenderId <= 0;

    public DateTimeOffset CreatedUtc { get; private set; }

    public string Text { get; private set; }

    public bool IsHidden { get; private set; }

    public bool IsNew { get; set; }

    public bool IsSending { get; private set; }

    public bool IsFailed { get; private set; }

    public string? When { get; private set; }

    public string? Sender { get; private set; }

    public double Gap { get; private set; }

    public void Confirm(RobloxChatMessage message)
    {
        Id = message.Id;
        CreatedUtc = message.CreatedUtc;
        Text = TextOf(message);
        IsHidden = message.Moderated;
        SetState(false, false);
    }

    public void Retry()
    {
        CreatedUtc = DateTimeOffset.UtcNow;
        SetState(true, false);
    }

    public void Fail() => SetState(false, true);

    private void SetState(bool isSending, bool isFailed)
    {
        IsSending = isSending;
        IsFailed = isFailed;
        Changed?.Invoke();
    }

    public void Follow(ChatLine? previous, bool showSender)
    {
        bool isApart = previous == null || CreatedUtc - previous.CreatedUtc > NearbyTime;
        bool isSameSender = !isApart && previous!.SenderId == SenderId;
        string? when = isApart ? TimeText(CreatedUtc.ToLocalTime(), DateTimeOffset.Now) : null;
        string? sender = showSender && !IsMine && !IsNotice && !isSameSender ? ChatViewModel.NameOf(SenderId) : null;
        double gap = isApart || isSameSender ? CloseGap : WideGap;
        if (when == When && sender == Sender && gap == Gap)
            return;
        When = when;
        Sender = sender;
        Gap = gap;
        Changed?.Invoke();
    }

    private static string TextOf(RobloxChatMessage message) => message.Content.Length > 0 ? message.Content : Strings.Ui_Chat_Hidden;

    private static string TimeText(DateTimeOffset when, DateTimeOffset now)
    {
        string time = when.ToString("t", CultureInfo.CurrentCulture);
        if (when.Date == now.Date)
            return time;
        string day = when.ToString(now.Date - when.Date < TimeSpan.FromDays(7) ? "dddd" : when.Year == now.Year ? "M" : "d", Locale.CurrentCulture);
        return day + "  " + time;
    }
}
