using System.ComponentModel;

namespace Voidstrap.Models;

public sealed class GameOfTheMonthState
{
    [JsonPropertyName("now")]
    public long Now { get; set; }

    [JsonPropertyName("month")]
    public string Month { get; set; } = string.Empty;

    [JsonPropertyName("locked")]
    public bool Locked { get; set; }

    [JsonPropertyName("closesAt")]
    public long ClosesAt { get; set; }

    [JsonPropertyName("resetsAt")]
    public long ResetsAt { get; set; }

    [JsonPropertyName("minVisits")]
    public long MinVisits { get; set; }

    [JsonPropertyName("siteKey")]
    public string? SiteKey { get; set; }

    [JsonPropertyName("mine")]
    public long? Mine { get; set; }

    [JsonPropertyName("winner")]
    public GameOfTheMonthGame? Winner { get; set; }

    [JsonPropertyName("games")]
    public List<GameOfTheMonthGame> Games { get; set; } = [];
}

public sealed class GameOfTheMonthGame : INotifyPropertyChanged
{
    [JsonPropertyName("id")]
    public long UniverseId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("visits")]
    public long Visits { get; set; }

    [JsonPropertyName("votes")]
    public long Votes { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("month")]
    public string? Month { get; set; }

    [JsonIgnore]
    public bool IsResting { get; set; }

    [JsonIgnore]
    public bool IsSelected
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    [JsonIgnore]
    public string VotesText => string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_Votes, Votes.ToString("N0", Locale.CurrentCulture));

    [JsonIgnore]
    public string Status =>
        IsResting ? Strings.Ui_GameOfTheMonth_Resting
        : Visits > 0
            ? VotesText + "   " + Strings.Ui_Pages_Visits + ": " + UI.ViewModels.Settings.LibraryViewModel.FormatCount(Visits)
            : VotesText;

    public event PropertyChangedEventHandler? PropertyChanged;

    public GameOfTheMonthGame Update(GameOfTheMonthGame latest)
    {
        if (latest.Visits <= 0)
            latest.Visits = Visits;
        if (Name == latest.Name && Visits == latest.Visits && Votes == latest.Votes && Icon == latest.Icon && IsResting == latest.IsResting)
            return this;
        Name = latest.Name;
        Visits = latest.Visits;
        Votes = latest.Votes;
        Icon = latest.Icon;
        IsResting = latest.IsResting;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        return this;
    }
}
