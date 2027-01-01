using System.Collections.ObjectModel;
using System.Windows.Threading;
using Voidstrap.Integrations.Clipper;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class RecordingsViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    public sealed record Group(string Name, string? Collection, bool IsFavorites, int Count)
    {
        public bool IsCollection => Collection != null;
    }

    private const int SortOldest = 1;

    private const int SortName = 2;

    private const int SortSize = 3;

    private const int SortCustom = 4;

    private static readonly TimeSpan ReloadDelay = TimeSpan.FromMilliseconds(700);

    private static readonly TimeSpan UnfinishedDelay = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _lifetime = new();

    private readonly CancellationToken _token;

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private readonly DispatcherTimer _reloadTimer = new();

    private readonly List<FileSystemWatcher> _watchers = [];

    private List<RecordingRow> _all = [];

    private string _searchText = "";

    private int _sortIndex = Math.Clamp(RecordingStore.Sort, 0, SortCustom);

    private Group? _selectedGroup;

    private RecordingRow? _current;

    private bool _isLoading;

    private bool _reloadWanted;

    private bool _hasLoaded;

    private bool _refreshingGroups;

    private bool _disposed;

    public RecordingsViewModel()
    {
        _token = _lifetime.Token;
        _reloadTimer.Tick += OnReloadTick;
        RefreshGroups();
    }

    public ObservableCollection<RecordingRow> Rows { get; } = [];

    public ObservableCollection<Group> Groups { get; } = [];

    public IReadOnlyList<RecordingRow> Selection { get; private set; } = [];

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ShowRows();
        }
    }

    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _sortIndex, value))
                return;
            RecordingStore.Sort = value;
            ShowRows();
        }
    }

    public Group? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (_refreshingGroups || value == null || !SetProperty(ref _selectedGroup, value))
                return;
            OnPropertyChanged(nameof(IsInCollection));
            ShowRows();
        }
    }

    public bool IsInCollection => _selectedGroup?.IsCollection == true;

    public RecordingRow? Current
    {
        get => _current;
        set
        {
            if (!SetProperty(ref _current, value))
                return;
            OnPropertyChanged(nameof(IsViewing));
            OnPropertyChanged(nameof(IsBrowsing));
        }
    }

    public bool IsViewing => _current != null;

    public bool IsBrowsing => _current == null;

    public bool HasSelection => Selection.Count > 0;

    public bool HasSingleSelection => Selection.Count == 1;

    public bool IsBusy => !_hasLoaded;

    public bool IsEmpty => _hasLoaded && Rows.Count == 0;

    public string EmptyText => _all.Count == 0 ? Strings.Ui_Recordings_Empty : Strings.Ui_Main_NoResults;

    public string Message { get; private set; } = "";

    public InfoBarSeverity MessageSeverity { get; private set; }

    public bool HasMessage
    {
        get => Message.Length > 0;
        set
        {
            if (!value)
                ShowMessage("", InfoBarSeverity.Informational);
        }
    }

    public void Watch()
    {
        StopWatching();
        foreach (string folder in RecordingLibrary.Folders)
        {
            try
            {
                FileSystemWatcher watcher = new(folder) { NotifyFilter = NotifyFilters.FileName };
                watcher.Created += OnFilesChanged;
                watcher.Deleted += OnFilesChanged;
                watcher.Renamed += OnFilesChanged;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
            {
                App.Logger.WriteWarning("RecordingsViewModel::Watch", "A video folder is not watched for changes: " + ex.Message);
            }
        }
    }

    public void StopWatching()
    {
        _reloadTimer.Stop();
        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.Created -= OnFilesChanged;
            watcher.Deleted -= OnFilesChanged;
            watcher.Renamed -= OnFilesChanged;
            watcher.Dispose();
        }
        _watchers.Clear();
    }

    private void OnFilesChanged(object sender, FileSystemEventArgs e) =>
        _dispatcher.InvokeAsync(() =>
        {
            if (_watchers.Count > 0)
                ReloadIn(ReloadDelay);
        });

    private void ReloadIn(TimeSpan delay)
    {
        _reloadTimer.Stop();
        _reloadTimer.Interval = delay;
        _reloadTimer.Start();
    }

    private async void OnReloadTick(object? sender, EventArgs e)
    {
        _reloadTimer.Stop();
        await LoadAsync();
    }

    public async Task LoadAsync()
    {
        const string LOG_IDENT = "RecordingsViewModel::LoadAsync";
        if (_disposed)
            return;
        if (_isLoading)
        {
            _reloadWanted = true;
            return;
        }
        _isLoading = true;
        try
        {
            do
            {
                _reloadWanted = false;
                (List<Recording> found, bool hasUnfinished) = await Task.Run(static () => RecordingLibrary.List(RecordingLibrary.Folders), _token);
                Dictionary<Recording, RecordingRow> known = _all.ToDictionary(static row => row.Recording);
                _all = found.Select(recording => known.GetValueOrDefault(recording) ?? new RecordingRow(recording, _token)).ToList();
                if (hasUnfinished && _watchers.Count > 0)
                    ReloadIn(UnfinishedDelay);
            } while (_reloadWanted);
            _hasLoaded = true;
            RefreshGroups();
            ShowRows();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            _hasLoaded = true;
            ShowRows();
            ShowMessage(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void Select(IEnumerable<RecordingRow> rows)
    {
        Selection = rows.ToList();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasSingleSelection));
    }

    public void ToggleFavorite(IReadOnlyList<RecordingRow> rows)
    {
        if (rows.Count == 0)
            return;
        bool favorite = !rows.All(static row => row.IsFavorite);
        RecordingStore.SetFavorite(PathsOf(rows), favorite);
        foreach (RecordingRow row in rows)
            row.IsFavorite = favorite;
        RefreshGroups();
        if (_selectedGroup?.IsFavorites == true)
            ShowRows();
    }

    public void AddTo(string collection, IReadOnlyList<RecordingRow> rows)
    {
        RecordingStore.SetInCollection(collection, PathsOf(rows), true);
        RefreshGroups();
        ShowRows();
    }

    public void RemoveFromCollection(IReadOnlyList<RecordingRow> rows)
    {
        if (_selectedGroup?.Collection is not { } collection)
            return;
        RecordingStore.SetInCollection(collection, PathsOf(rows), false);
        RefreshGroups();
        ShowRows();
    }

    public void AddCollection(string name, IReadOnlyList<RecordingRow> rows)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        AddTo(RecordingStore.AddCollection(name), rows);
    }

    public void RenameCollection(string collection, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        string renamed = RecordingStore.RenameCollection(collection, name);
        RefreshGroups(_selectedGroup?.Collection == collection ? renamed : null);
    }

    public void DeleteCollection(string collection)
    {
        RecordingStore.DeleteCollection(collection);
        RefreshGroups();
        ShowRows();
    }

    public void Move(IReadOnlyList<RecordingRow> rows, RecordingRow target, bool after)
    {
        if (rows.Contains(target))
            return;
        List<RecordingRow> ordered = Rows.Except(rows).ToList();
        int index = ordered.IndexOf(target);
        if (index < 0)
            return;
        ordered.InsertRange(after ? index + 1 : index, Rows.Where(rows.Contains));
        List<string> shown = PathsOf(ordered);
        List<string> order = [.. shown, .. CustomOrder(_all).Select(static row => row.Recording.FullPath).Except(shown, StringComparer.OrdinalIgnoreCase)];
        RecordingStore.SetOrder(order);
        if (_sortIndex == SortCustom)
            ShowRows();
        else
            SortIndex = SortCustom;
    }

    public async Task<string?> RenameAsync(RecordingRow row, string name)
    {
        const string LOG_IDENT = "RecordingsViewModel::RenameAsync";
        try
        {
            if (!ShortcutTask.IsValidName(name))
                throw new IOException(Strings.Menu_Shortcuts_InvalidName);
            string path = row.Recording.FullPath;
            string renamed = await RecordingLibrary.RenameAsync(path, name.Trim());
            RecordingStore.Renamed(path, renamed);
            await LoadAsync();
            return renamed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The recording could not be renamed: " + ex.Message);
            ShowMessage(ex.Message, InfoBarSeverity.Error);
            return null;
        }
    }

    public async Task DeleteAsync(IReadOnlyList<RecordingRow> rows)
    {
        const string LOG_IDENT = "RecordingsViewModel::DeleteAsync";
        List<string> deleted = [];
        try
        {
            foreach (string path in PathsOf(rows))
            {
                await RecordingLibrary.DeleteAsync(path);
                deleted.Add(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A recording could not be deleted: " + ex.Message);
            ShowMessage(ex.Message, InfoBarSeverity.Error);
        }
        if (deleted.Count > 0)
            RecordingStore.Forget(deleted);
        await LoadAsync();
    }

    public async Task<bool> TrimAsync(RecordingRow row, long startMs, long endMs, bool replace)
    {
        if (replace)
        {
            try
            {
                await RecordingLibrary.WaitUntilFreeAsync(row.Recording.FullPath);
            }
            catch (IOException ex)
            {
                ShowMessage(ex.Message, InfoBarSeverity.Error);
                return false;
            }
        }
        ClipperResult result = await ClipLibrary.TrimAsync(row.Recording.FullPath, startMs, endMs, replace);
        ShowMessage(result.Error ?? Strings.Ui_Clipper_TrimSaved, result.Clip == null ? InfoBarSeverity.Error : InfoBarSeverity.Success);
        await LoadAsync();
        return result.Clip != null;
    }

    public RecordingRow? Find(string path) => _all.Find(row => string.Equals(row.Recording.FullPath, path, StringComparison.OrdinalIgnoreCase));

    public void ShowMessage(string text, InfoBarSeverity severity)
    {
        Message = text;
        MessageSeverity = severity;
        OnPropertyChanged(nameof(MessageSeverity));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    public void RefreshTexts() => RefreshGroups();

    private void RefreshGroups(string? select = null)
    {
        Group? previous = _selectedGroup;
        string? collection = select ?? previous?.Collection;
        int CountIn(Func<string, bool> includes) => _all.Count(row => includes(row.Recording.FullPath));
        List<Group> groups =
        [
            new(Strings.Ui_Downloads_Filter_Everything, null, false, _all.Count),
            new(Strings.ContextMenu_GameBrowser_Favorites, null, true, _all.Count(static row => row.IsFavorite)),
            .. RecordingStore.Collections.Select(item => new Group(item.Name, item.Name, false, CountIn(item.Contains))),
        ];
        _refreshingGroups = true;
        Groups.Clear();
        foreach (Group group in groups)
            Groups.Add(group);
        _refreshingGroups = false;
        _selectedGroup = groups.Find(group => previous != null && group.IsFavorites == previous.IsFavorites && group.Collection == collection) ?? groups[0];
        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(IsInCollection));
    }

    private void ShowRows()
    {
        string text = _searchText.Trim();
        IEnumerable<RecordingRow> rows = _all.Where(row => row.Matches(text));
        if (_selectedGroup?.IsFavorites == true)
            rows = rows.Where(static row => row.IsFavorite);
        else if (RecordingStore.Collections.FirstOrDefault(item => item.Name == _selectedGroup?.Collection) is { } collection)
            rows = rows.Where(row => collection.Contains(row.Recording.FullPath));
        List<RecordingRow> wanted = Sort(rows).ToList();
        foreach (RecordingRow gone in Rows.Except(wanted).ToList())
            Rows.Remove(gone);
        for (int index = 0; index < wanted.Count; index++)
        {
            int current = Rows.IndexOf(wanted[index]);
            if (current < 0)
                Rows.Insert(index, wanted[index]);
            else if (current != index)
                Rows.Move(current, index);
        }
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private IEnumerable<RecordingRow> Sort(IEnumerable<RecordingRow> rows) => _sortIndex switch
    {
        SortOldest => rows.OrderBy(static row => row.Recording.Started),
        SortName => rows.OrderBy(static row => row.Title, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(static row => row.Recording.Started),
        SortSize => rows.OrderByDescending(static row => row.Recording.SizeBytes),
        SortCustom => CustomOrder(rows),
        _ => rows.OrderByDescending(static row => row.Recording.Started),
    };

    private static IEnumerable<RecordingRow> CustomOrder(IEnumerable<RecordingRow> rows)
    {
        Dictionary<string, int> order = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in RecordingStore.Order)
            order.TryAdd(path, order.Count);
        return rows.OrderBy(row => order.GetValueOrDefault(row.Recording.FullPath, -1)).ThenByDescending(static row => row.Recording.Started);
    }

    private static List<string> PathsOf(IEnumerable<RecordingRow> rows) => rows.Select(static row => row.Recording.FullPath).ToList();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopWatching();
        _reloadTimer.Tick -= OnReloadTick;
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
