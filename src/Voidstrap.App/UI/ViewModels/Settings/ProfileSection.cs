using System.Collections.ObjectModel;
using System.Windows;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class ProfileSection : NotifyPropertyChangedViewModel
{
    private const int PageSize = 60;

    private const int DefaultColumns = 6;

    private readonly double _minTileWidth;

    private readonly int _collapsedRows;

    private readonly Action<IReadOnlyList<ProfileTile>> _showing;

    private readonly List<ProfileTile> _all = new();

    private int _columns = DefaultColumns;

    private int _expandedCount;

    public ProfileSection(double minTileWidth, int collapsedRows, Action<IReadOnlyList<ProfileTile>> showing)
    {
        _minTileWidth = minTileWidth;
        _collapsedRows = collapsedRows;
        _showing = showing;
    }

    public ObservableCollection<ProfileTile> Items { get; } = new();

    public IReadOnlyList<ProfileTile> All => _all;

    public int Columns
    {
        get => _columns;
        private set => SetProperty(ref _columns, value);
    }

    public bool HasMorePages { get; private set; }

    public bool NeedsNextPage => _expandedCount > _all.Count && HasMorePages;

    public string CountText => _all.Count == 0 ? string.Empty : _all.Count.ToString("N0", CultureInfo.CurrentCulture) + (HasMorePages ? "+" : string.Empty);

    public Visibility Visibility => _all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MoreVisibility => Items.Count < _all.Count || HasMorePages ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LessVisibility => _expandedCount > 0 && Items.Count > _columns * _collapsedRows ? Visibility.Visible : Visibility.Collapsed;

    public string MoreText => _expandedCount > 0 ? Strings.Ui_Mods_LoadMore : Strings.Ui_Home_ShowAllSections;

    public void Set(IEnumerable<ProfileTile> tiles, bool hasMorePages = false)
    {
        _all.Clear();
        _all.AddRange(tiles);
        HasMorePages = hasMorePages;
        _expandedCount = 0;
        Items.Clear();
        Apply();
    }

    public void Append(IEnumerable<ProfileTile> tiles, bool hasMorePages)
    {
        HashSet<long> known = _all.Select(static tile => tile.Id).ToHashSet();
        _all.AddRange(tiles.Where(tile => known.Add(tile.Id)));
        HasMorePages = hasMorePages;
        Apply();
    }

    public void Fit(double width)
    {
        if (width <= 0 || double.IsNaN(width))
            return;
        int columns = Math.Max(1, (int)(width / _minTileWidth));
        if (columns == _columns)
            return;
        Columns = columns;
        Apply();
    }

    public void ShowMore()
    {
        _expandedCount = Math.Max(_expandedCount, Items.Count) + PageSize;
        Apply();
    }

    public void ShowLess()
    {
        _expandedCount = 0;
        Apply();
    }

    public void RefreshText()
    {
        foreach (ProfileTile tile in Items)
            tile.RefreshText();
        OnPropertyChanged(string.Empty);
    }

    private void Apply()
    {
        int count = Math.Min(_all.Count, Math.Max(_columns * _collapsedRows, _expandedCount));
        while (Items.Count > count)
            Items.RemoveAt(Items.Count - 1);
        List<ProfileTile> added = _all.GetRange(Items.Count, count - Items.Count);
        foreach (ProfileTile tile in added)
            Items.Add(tile);
        List<ProfileTile> waiting = added.Where(static tile => !tile.ImageRequested).ToList();
        foreach (ProfileTile tile in waiting)
            tile.ImageRequested = true;
        if (waiting.Count > 0)
            _showing(waiting);
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Visibility));
        OnPropertyChanged(nameof(MoreVisibility));
        OnPropertyChanged(nameof(LessVisibility));
        OnPropertyChanged(nameof(MoreText));
    }
}
