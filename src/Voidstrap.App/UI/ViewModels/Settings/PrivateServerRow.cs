using System.Windows;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class PrivateServerRow : NotifyPropertyChangedViewModel
{
    private const int MaxFaces = 3;

    private const int EndlessYears = 20;

    private static readonly TimeSpan LiveFor = TimeSpan.FromSeconds(60);

    private AccountPrivateServer _server;

    private RobloxPrivateServer? _live;

    private long _liveAt;

    private bool _busy;

    public PrivateServerRow(AccountPrivateServer server)
    {
        _server = server;
    }

    public AccountPrivateServer Server
    {
        get => _server;
        set
        {
            if (_server == value)
                return;
            _server = value;
            if (!value.Active)
                ShowLive(null);
            Refresh();
        }
    }

    public PrivateServerSettings? Settings { get; set; }

    public IReadOnlyList<AvatarSlot> Avatars { get; private set; } = [];

    public string[] PlayerTokens => _live?.PlayerTokens ?? [];

    public string? AccessCode => _live is { AccessCode.Length: > 0 } live && Stopwatch.GetElapsedTime(_liveAt) < LiveFor ? live.AccessCode : null;

    public string JobId => _live?.JobId ?? string.Empty;

    public string Title => string.IsNullOrWhiteSpace(Server.Name) ? Strings.PrivateServers_Title : Server.Name;

    public string Owner =>
        Server.IsMine ? Strings.PrivateServers_Yours
        : string.IsNullOrWhiteSpace(Server.OwnerName) ? Strings.PrivateServers_Shared
        : string.Format(Strings.PrivateServers_OwnedBy, Server.OwnerName);

    public string Detail
    {
        get
        {
            List<string> parts = [Owner];
            if (!Server.Active)
                parts.Add(Strings.PrivateServers_Off);
            if (PlayersText.Length > 0)
                parts.Add(PlayersText);
            if (Server.IsMine && Server.Price > 0)
                parts.Add(string.Format(Strings.PrivateServers_MonthlyPrice, Server.Price));
            if (Server.IsMine && Server.Expires is DateTime expires && expires < DateTime.UtcNow.AddYears(EndlessYears))
            {
                string format =
                    Expired ? Strings.PrivateServers_Ended
                    : Server.WillRenew ? Strings.PrivateServers_Renews
                    : Strings.PrivateServers_Ends;
                parts.Add(string.Format(format, expires.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)));
            }
            return string.Join("  •  ", parts);
        }
    }

    private string PlayersText =>
        _live == null ? string.Empty
        : _live.MaxPlayers > 0 ? string.Format(Strings.ContextMenu_ServerBrowser_Capacity, _live.Playing, _live.MaxPlayers)
        : string.Format(Strings.ContextMenu_ServerBrowser_CapacityUnknown, _live.Playing);

    public double RowOpacity => Server.Active ? 1.0 : 0.6;

    public Visibility ToggleVisibility => Server.IsMine && (Server.Active || !Expired) ? Visibility.Visible : Visibility.Collapsed;

    public Visibility OwnerVisibility => Server.IsMine ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ShutDownVisibility => Server.IsMine && _live is { Playing: > 0, JobId.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public string ToggleText => Server.Active ? Strings.PrivateServers_TurnOff : Strings.PrivateServers_TurnOn;

    public bool Busy
    {
        get => _busy;
        set
        {
            if (!SetProperty(ref _busy, value))
                return;
            OnPropertyChanged(nameof(CanAct));
            OnPropertyChanged(nameof(CanJoin));
        }
    }

    public bool CanAct => !_busy;

    public bool CanJoin => !_busy && Server.Active && Server.PlaceId > 0;

    private bool Expired => Server.Expires is DateTime expires && expires <= DateTime.UtcNow;

    public void ShowLive(RobloxPrivateServer? live)
    {
        bool samePlayers = live != null && _live != null && live.Playing == _live.Playing && live.PlayerTokens.SequenceEqual(_live.PlayerTokens);
        _live = live;
        _liveAt = Stopwatch.GetTimestamp();
        if (!samePlayers)
        {
            Avatars = live == null ? [] : ServerCard.Faces(live.Playing, live.PlayerTokens.Length, MaxFaces);
            OnPropertyChanged(nameof(Avatars));
        }
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(ShutDownVisibility));
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}
