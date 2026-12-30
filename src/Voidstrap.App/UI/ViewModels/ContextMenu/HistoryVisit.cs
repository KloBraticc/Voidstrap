using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.ContextMenu;

internal sealed class HistoryVisit(ActivityData session) : NotifyPropertyChangedViewModel
{
    private const string PartSeparator = "  \u00B7  ";

    private string _region = "";

    public ActivityData Session { get; private set; } = session;

    public bool IsCurrent { get; private set; }

    public ServerCheck Check { get; private set; }

    public DateTime CheckedAt { get; private set; }

    public bool IsChecking { get; private set; }

    public DateTime Joined => Session.TimeJoined;

    public TimeSpan Played
    {
        get
        {
            DateTime? end = IsCurrent ? DateTime.Now : Session.TimeLeft;
            return end > Joined ? end.Value - Joined : TimeSpan.Zero;
        }
    }

    public bool CanCheck => !IsCurrent && Session.ServerType == ServerType.Public && !string.IsNullOrWhiteSpace(Session.JobId) && Check != ServerCheck.Ended;

    public bool CanRejoin =>
        !IsCurrent
        && Session.ServerType switch
        {
            ServerType.Public => !string.IsNullOrWhiteSpace(Session.JobId) && Check != ServerCheck.Ended,
            ServerType.Private => !string.IsNullOrWhiteSpace(Session.AccessCode),
            _ => false,
        };

    public bool IsRunning => Check == ServerCheck.Running;

    public bool IsFull => Check == ServerCheck.Full;

    public bool IsEnded => Check == ServerCheck.Ended;

    public string StatusText =>
        IsCurrent ? Strings.Ui_Profile_CurrentlyPlaying
        : Session.ServerType != ServerType.Public ? Session.ServerType.ToTranslatedString()
        : IsChecking && Check == ServerCheck.Unknown ? Strings.ContextMenu_GameHistory_Checking
        : Check switch
        {
            ServerCheck.Running => Strings.ContextMenu_GameHistory_Running,
            ServerCheck.Full => Strings.ContextMenu_GameHistory_Full,
            ServerCheck.Ended => Strings.ContextMenu_GameHistory_Ended,
            _ => "",
        };

    public bool HasStatus => StatusText.Length > 0;

    public string JoinedText => Joined.ToLocalTime().ToString("g", Locale.CurrentCulture);

    public string DetailText => string.Join(PartSeparator, new[] { DurationText(Played), _region }.Where(static part => part.Length > 0));

    public string FullDetailText => string.Join(PartSeparator, new[] { JoinedText, DetailText }.Where(static part => part.Length > 0));

    public static string DurationText(TimeSpan played) =>
        played.TotalMinutes < 1 ? ""
        : played.TotalHours < 1 ? string.Format(Locale.CurrentCulture, Strings.Library_Minutes, (int)played.TotalMinutes)
        : string.Format(Locale.CurrentCulture, Strings.Stats_Duration_HoursMinutes, (int)played.TotalHours, played.Minutes);

    public void Update(ActivityData session, bool isCurrent)
    {
        if (string.IsNullOrEmpty(session.MachineAddress))
            session.MachineAddress = Session.MachineAddress;
        Session = session;
        IsCurrent = isCurrent;
        Refresh();
    }

    public void SetChecking()
    {
        IsChecking = true;
        Refresh();
    }

    public void SetCheck(ServerCheck check)
    {
        IsChecking = false;
        CheckedAt = DateTime.UtcNow;
        if (check != ServerCheck.Unknown || Check == ServerCheck.Unknown)
            Check = check;
        Refresh();
    }

    public void SetRegion(string? region)
    {
        _region = region ?? "";
        Refresh();
    }

    private void Refresh() => OnPropertyChanged(string.Empty);
}
