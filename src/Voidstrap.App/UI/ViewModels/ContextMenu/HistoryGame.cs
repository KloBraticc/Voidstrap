namespace Voidstrap.UI.ViewModels.ContextMenu;

internal sealed class HistoryGame(string key) : NotifyPropertyChangedViewModel
{
    private bool _isExpanded;

    public string Key { get; } = key;

    public IReadOnlyList<HistoryVisit> Visits { get; private set; } = [];

    public HistoryVisit Latest => Visits[0];

    public IEnumerable<HistoryVisit> EarlierVisits => Visits.Skip(1);

    public bool HasEarlierVisits => Visits.Count > 1;

    public string Name => Latest.Session.GameName;

    public string Creator => Latest.Session.UniverseDetails?.Data?.Creator?.Name ?? "";

    public bool HasCreator => Creator.Length > 0;

    public string? IconUrl => Latest.Session.UniverseDetails?.Thumbnail?.ImageUrl;

    public TimeSpan Played => Visits.Aggregate(TimeSpan.Zero, static (total, visit) => total + visit.Played);

    public string VisitsText
    {
        get
        {
            string count = string.Format(Locale.CurrentCulture, Strings.ContextMenu_GameHistory_Visits, Visits.Count);
            string played = HistoryVisit.DurationText(Played);
            return played.Length > 0 ? count + ", " + played : count;
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public long StartPlaceId => Latest.Session.UniverseDetails?.Data?.RootPlaceId is > 0 and long root ? root : Latest.Session.PlaceId;

    public void Update(IReadOnlyList<HistoryVisit> visits)
    {
        Visits = visits;
        OnPropertyChanged(string.Empty);
    }

    public bool Matches(string text) =>
        text.Length == 0
        || Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || Creator.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || Visits.Any(visit => visit.Session.PlaceId.ToString(CultureInfo.InvariantCulture) == text);
}
