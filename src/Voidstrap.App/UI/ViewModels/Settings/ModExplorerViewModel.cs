using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Voidstrap.Core.Search;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class ModExplorerViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    public sealed record Crumb(string Name, string Path);

    private const int FilterImages = 1;

    private const int FilterSounds = 2;

    private const int FilterFonts = 3;

    private const int FilterModels = 4;

    private const int FilterReplaced = 5;

    private const int SortSize = 1;

    private const string DialogTypes = "|All files|*.*";

    private readonly CancellationTokenSource _lifetime = new();

    private readonly CancellationToken _token;

    private List<RobloxClientFile> _files = [];

    private string? _root;

    private string _folder = "";

    private string _searchText = "";

    private int _filterIndex;

    private int _sortIndex;

    private bool _isLoading;

    private bool _keepSize = true;

    private bool _allScales = true;

    private bool _disposed;

    public ModExplorerViewModel()
    {
        _token = _lifetime.Token;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        UpCommand = new RelayCommand(GoUp);
        OpenFolderCommand = new RelayCommand<string>(path => Folder = path ?? "");
        ReplaceCommand = new AsyncRelayCommand(ChooseReplacementAsync);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync);
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        RevealCommand = new RelayCommand(Reveal);
    }

    internal event Action<IReadOnlyList<ModExplorerRow>>? RowsShown;

    public ICommand RefreshCommand { get; }

    public ICommand UpCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand ReplaceCommand { get; }

    public ICommand RestoreCommand { get; }

    public ICommand ExportCommand { get; }

    public ICommand RevealCommand { get; }

    public IReadOnlyList<ModExplorerRow> Rows { get; private set; } = [];

    public IReadOnlyList<ModExplorerRow> Selection { get; private set; } = [];

    public IReadOnlyList<Crumb> Crumbs { get; private set; } = [];

    public string Folder
    {
        get => _folder;
        set
        {
            if (!SetProperty(ref _folder, value))
                return;
            _searchText = "";
            _filterIndex = 0;
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(FilterIndex));
            ShowRows();
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ShowRows();
        }
    }

    public int FilterIndex
    {
        get => _filterIndex;
        set
        {
            if (value >= 0 && SetProperty(ref _filterIndex, value))
                ShowRows();
        }
    }

    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (value >= 0 && SetProperty(ref _sortIndex, value))
                ShowRows();
        }
    }

    public bool KeepSize
    {
        get => _keepSize;
        set => SetProperty(ref _keepSize, value);
    }

    public bool AllScales
    {
        get => _allScales;
        set => SetProperty(ref _allScales, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(EmptyText));
        }
    }

    public string EmptyText =>
        IsLoading || Rows.Count > 0 ? ""
        : _root == null ? Strings.Ui_ModExplorer_NoRoblox
        : Strings.Ui_Main_NoResults;

    public string CountText => string.Format(Strings.Ui_ModExplorer_FileCount, Rows.Sum(row => row.IsFolder ? FilesIn(row.Path).Count() : 1));

    public bool CanGoUp => _folder.Length > 0;

    public RobloxClientFile? SelectedFile => Selection.Count == 1 ? Selection[0].File : null;

    public bool HasSelection => Selection.Count > 0;

    public bool HasFile => SelectedFile != null;

    public bool CanReplace => SelectedFile is { } file && !IsSkipped(file);

    public bool CanEditImage => CanReplace && SelectedFile!.IsEditableImage;

    public bool HasScales => CanEditImage && ScalesOf(SelectedFile!).Count > 1;

    public bool CanRestore => SelectedFiles.Any(static file => file.IsReplaced);

    public string Warning =>
        SelectedFile is not { } file ? ""
        : IsSkipped(file) ? Strings.Ui_ModExplorer_Skipped
        : file.ModName != null ? string.Format(Strings.Ui_ModExplorer_Covered, file.ModName)
        : "";

    public bool HasWarning => Warning.Length > 0;

    public string FileDetails { get; private set; } = "";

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

    private IEnumerable<RobloxClientFile> SelectedFiles =>
        Selection.SelectMany(row => row.File is { } file ? [file] : FilesIn(row.Path)).Distinct();

    public async Task LoadAsync()
    {
        const string LOG_IDENT = "ModExplorerViewModel::LoadAsync";
        if (IsLoading || _disposed)
            return;
        IsLoading = true;
        try
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                await Task.Run(() => global::Voidstrap.Bootstrapper.PrepareSoberClientTreeAsync(_token), _token);
            (_root, _files) = await Task.Run(
                () => RobloxClientFolder.Find() is { } root ? (root, RobloxClientFiles.Read(root, _token)) : ((string?)null, new List<RobloxClientFile>()),
                _token
            );
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowMessage(ex.Message, InfoBarSeverity.Error);
        }
        IsLoading = false;
        if (!_disposed)
            ShowRows();
    }

    public void Select(IEnumerable<ModExplorerRow> rows)
    {
        Selection = rows.ToList();
        FileDetails = "";
        OnPropertyChanged(string.Empty);
        if (SelectedFile is { } file)
            _ = LoadDetailsAsync(file);
    }

    public void Open(ModExplorerRow row)
    {
        if (row.IsFolder)
            Folder = row.Path;
    }

    public void GoUp()
    {
        if (CanGoUp)
            Folder = Path.GetDirectoryName(_folder) ?? "";
    }

    public async Task ReplaceAsync(RobloxClientFile file, string source)
    {
        const string LOG_IDENT = "ModExplorerViewModel::ReplaceAsync";
        try
        {
            if (IsSkipped(file))
                throw new InvalidDataException(Strings.Ui_ModExplorer_Skipped);
            foreach (RobloxClientFile target in AllScales && file.IsEditableImage ? ScalesOf(file) : [file])
                await FileReplacement.ReplaceAsync(target, source, KeepSize, _token);
            App.Logger.WriteLine(LOG_IDENT, "Replaced " + file.Relative);
            ShowMessage(Strings.Menu_SettingsSaved_Message, InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowMessage(string.Format(Strings.Ui_FailedToReplaceFile, ex.Message), InfoBarSeverity.Error);
        }
        await LoadAsync();
    }

    private async Task ChooseReplacementAsync()
    {
        if (SelectedFile is not { } file || IsSkipped(file))
            return;
        string types = file.IsEditableImage ? "*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif"
            : file.Extension == ".ogg" ? "*.ogg;*.mp3;*.wav;*.flac;*.m4a;*.aac"
            : "*" + file.Extension;
        OpenFileDialog dialog = new() { Title = string.Format(Strings.Ui_SelectReplacementFor, file.Name), Filter = types + "|" + types + DialogTypes };
        if (dialog.ShowDialog() == true)
            await ReplaceAsync(file, dialog.FileName);
    }

    private async Task RestoreAsync()
    {
        const string LOG_IDENT = "ModExplorerViewModel::RestoreAsync";
        List<RobloxClientFile> files = SelectedFiles.Where(static file => file.IsReplaced).ToList();
        if (AllScales && SelectedFile is { IsEditableImage: true } single)
            files = ScalesOf(single).Where(static file => file.IsReplaced).ToList();
        if (files.Count == 0)
            return;
        try
        {
            foreach (RobloxClientFile file in files)
                await FileReplacement.RestoreAsync(file.Relative);
            App.Logger.WriteLine(LOG_IDENT, $"Restored {files.Count} files");
            ShowMessage(Strings.Menu_SettingsSaved_Message, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowMessage(ex.Message, InfoBarSeverity.Error);
        }
        await LoadAsync();
    }

    private async Task ExportAsync()
    {
        const string LOG_IDENT = "ModExplorerViewModel::ExportAsync";
        try
        {
            if (SelectedFile is { } file)
            {
                SaveFileDialog dialog = new()
                {
                    Title = string.Format(Strings.Ui_ExportFileTitle, file.Name),
                    FileName = file.Name,
                    Filter = "*" + file.Extension + "|*" + file.Extension + DialogTypes,
                };
                if (dialog.ShowDialog() != true)
                    return;
                await Task.Run(() => File.Copy(file.ShownPath, dialog.FileName, overwrite: true), _token);
                ShowMessage(string.Format(Strings.Ui_ExportedTo, dialog.FileName), InfoBarSeverity.Success);
                return;
            }
            List<RobloxClientFile> files = SelectedFiles.ToList();
            OpenFolderDialog folder = new() { Title = Strings.Common_Export };
            if (files.Count == 0 || folder.ShowDialog() != true)
                return;
            await Task.Run(() => ExportFiles(files, folder.FolderName), _token);
            ShowMessage(string.Format(Strings.Ui_ExportedTo, folder.FolderName), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowMessage(ex.Message, InfoBarSeverity.Error);
        }
    }

    internal static void ExportFiles(IEnumerable<RobloxClientFile> files, string folder)
    {
        foreach (RobloxClientFile file in files)
        {
            string target = Path.Combine(folder, file.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file.ShownPath, target, overwrite: true);
        }
    }

    private void Reveal()
    {
        if (SelectedFile is { } file)
            PlatformShell.TryRevealFile(file.ShownPath);
        else if (_root != null)
            PlatformShell.TryOpenFolder(Path.Combine(_root, Selection.Count == 1 ? Selection[0].Path : _folder));
    }

    private async Task LoadDetailsAsync(RobloxClientFile file)
    {
        (int Width, int Height)? size = file.IsEditableImage ? await Task.Run(() => FileReplacement.ReadSize(file.ShownPath)) : null;
        if (SelectedFile != file)
            return;
        string details = Utilities.FormatBytes(file.Size) + (size is { } image ? $"  \u00B7  {image.Width} x {image.Height}" : "");
        FileDetails = file.Relative + "\n" + details;
        OnPropertyChanged(nameof(FileDetails));
    }

    private static bool IsSkipped(RobloxClientFile file) => ModAutoFixer.IsIgnoredModFile(file.Relative);

    private List<RobloxClientFile> ScalesOf(RobloxClientFile file)
    {
        string group = FileReplacement.ScaleGroupOf(file.Relative);
        return FilesIn(file.Folder)
            .Where(other => other.Folder == file.Folder && FileReplacement.ScaleGroupOf(other.Relative).Equals(group, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private IEnumerable<RobloxClientFile> FilesIn(string folder) =>
        folder.Length == 0 ? _files : _files.Where(file => file.Relative.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private void ShowRows()
    {
        List<string> selected = Selection.Select(static row => row.Path).ToList();
        string text = _searchText.Trim();
        bool isFlat = text.Length > 0 || _filterIndex > 0;
        Rows = isFlat ? FindRows(text) : FolderRows();
        List<Crumb> crumbs = [new("Roblox", "")];
        foreach (string part in _folder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            crumbs.Add(new Crumb(part, crumbs[^1].Path.Length == 0 ? part : Path.Combine(crumbs[^1].Path, part)));
        Crumbs = crumbs;
        OnPropertyChanged(string.Empty);
        RowsShown?.Invoke(Rows.Where(row => selected.Contains(row.Path)).ToList());
    }

    private List<ModExplorerRow> FindRows(string text)
    {
        IEnumerable<RobloxClientFile> files = FilesIn(_folder).Where(file => _filterIndex switch
        {
            FilterImages => file.Kind == RobloxFileKind.Image,
            FilterSounds => file.Kind == RobloxFileKind.Sound,
            FilterFonts => file.Kind == RobloxFileKind.Font,
            FilterModels => file.Kind == RobloxFileKind.Model,
            FilterReplaced => file.IsChanged,
            _ => true,
        });
        IEnumerable<RobloxClientFile> found = text.Length == 0 ? files : SearchFilter.Apply(files.ToList(), text, static file => [file.Name, file.Relative]);
        return Sort(found, keepOrder: text.Length > 0).Select(static file => ModExplorerRow.ForFile(file, showFolder: true)).ToList();
    }

    private List<ModExplorerRow> FolderRows()
    {
        List<RobloxClientFile> inside = FilesIn(_folder).ToList();
        int start = _folder.Length == 0 ? 0 : _folder.Length + 1;
        IEnumerable<ModExplorerRow> folders = inside
            .Where(file => file.Relative.IndexOf(Path.DirectorySeparatorChar, start) > 0)
            .GroupBy(file => file.Relative[..file.Relative.IndexOf(Path.DirectorySeparatorChar, start)], StringComparer.OrdinalIgnoreCase)
            .OrderBy(static group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(static group => ModExplorerRow.ForFolder(group.Key, group.Count(), group.Count(static file => file.IsChanged)));
        IEnumerable<RobloxClientFile> files = inside.Where(file => file.Relative.IndexOf(Path.DirectorySeparatorChar, start) < 0);
        return [.. folders, .. Sort(files, keepOrder: false).Select(static file => ModExplorerRow.ForFile(file, showFolder: false))];
    }

    private IEnumerable<RobloxClientFile> Sort(IEnumerable<RobloxClientFile> files, bool keepOrder) =>
        _sortIndex == SortSize ? files.OrderByDescending(static file => file.Size)
        : keepOrder ? files
        : files.OrderBy(static file => file.Name, StringComparer.CurrentCultureIgnoreCase);

    private void ShowMessage(string text, InfoBarSeverity severity)
    {
        Message = text;
        MessageSeverity = severity;
        OnPropertyChanged(nameof(MessageSeverity));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        RowsShown = null;
        GC.SuppressFinalize(this);
    }
}
