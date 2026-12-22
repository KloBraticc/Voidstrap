using System.Windows;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class PrivateServerGame : NotifyPropertyChangedViewModel
{
    private string _name = string.Empty;

    private string? _iconUrl;

    private string? _bannerUrl;

    private bool _isPinned;

    private List<PrivateServerRow> _servers = [];

    public PrivateServerGame(long universeId)
    {
        UniverseId = universeId;
    }

    public long UniverseId { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string? IconUrl
    {
        get => _iconUrl;
        set => SetProperty(ref _iconUrl, value);
    }

    public string? BannerUrl
    {
        get => _bannerUrl;
        set => SetProperty(ref _bannerUrl, value);
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (!SetProperty(ref _isPinned, value))
                return;
            OnPropertyChanged(nameof(PinVisibility));
            OnPropertyChanged(nameof(PinText));
        }
    }

    public Visibility PinVisibility => _isPinned ? Visibility.Visible : Visibility.Collapsed;

    public string PinText => _isPinned ? Strings.Library_Unpin : Strings.Library_Pin;

    public List<PrivateServerRow> Servers
    {
        get => _servers;
        set
        {
            if (!_servers.SequenceEqual(value))
            {
                _servers = value;
                OnPropertyChanged(nameof(Servers));
                OnPropertyChanged(nameof(CountText));
            }
            OnPropertyChanged(nameof(CostText));
            OnPropertyChanged(nameof(CostVisibility));
        }
    }

    public long PlaceId => _servers.Select(row => row.Server.PlaceId).FirstOrDefault(id => id > 0);

    public string CountText => string.Format(Strings.PrivateServers_Count, _servers.Count);

    public string CostText => string.Format(Strings.PrivateServers_MonthlyPrice, MonthlyCost);

    public Visibility CostVisibility => MonthlyCost > 0 ? Visibility.Visible : Visibility.Collapsed;

    private long MonthlyCost => _servers.Where(row => row.Server.IsMine && row.Server.WillRenew).Sum(row => row.Server.Price);

    public bool Matches(string query) =>
        query.Length == 0
        || Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || _servers.Exists(row =>
            row.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || (!row.Server.IsMine && row.Server.OwnerName.Contains(query, StringComparison.CurrentCultureIgnoreCase))
        );

    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        foreach (PrivateServerRow row in _servers)
            row.Refresh();
    }
}
