using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class ModExplorerPage : UiPage
{
    private const long MaxPreviewBytes = 128L * 1024 * 1024;

    private readonly ModExplorerViewModel _viewModel = new();

    private CancellationTokenSource? _previewCts;

    private string? _previewedPath;

    private string _shownFolder = "";

    private bool _isLoaded;

    public ModExplorerPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.RowsShown -= KeepSelection;
        _viewModel.RowsShown += KeepSelection;
        ShowTrail();
        if (_isLoaded)
            return;
        _isLoaded = true;
        await _viewModel.LoadAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.RowsShown -= KeepSelection;
        StopPreview();
    }

    private void ShowTrail()
    {
        string folder = _viewModel.Folder;
        if (folder.Length == 0)
        {
            Breadcrumb.SetTrail(this, null);
            BreadcrumbHeader.SetLocalized(this, nameof(Strings.Ui_Mods_ModExplorer));
            return;
        }
        List<BreadcrumbStep> steps = [new(Strings.Ui_Mods_ModExplorer, () => _viewModel.Folder = "")];
        for (int end = folder.IndexOf(Path.DirectorySeparatorChar); end > 0; end = folder.IndexOf(Path.DirectorySeparatorChar, end + 1))
        {
            string parent = folder[..end];
            steps.Add(new BreadcrumbStep(Path.GetFileName(parent), () => _viewModel.Folder = parent));
        }
        Breadcrumb.SetTrail(this, steps);
        BreadcrumbHeader.Set(this, Path.GetFileName(folder));
    }

    private void KeepSelection(IReadOnlyList<ModExplorerRow> rows)
    {
        if (_viewModel.Folder != _shownFolder)
        {
            _shownFolder = _viewModel.Folder;
            ShowTrail();
        }
        _previewedPath = null;
        foreach (ModExplorerRow row in rows)
            Files.SelectedItems.Add(row);
        if (rows.Count > 0)
            Files.ScrollIntoView(rows[0]);
    }

    private async void Files_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _viewModel.Select(Files.SelectedItems.Cast<ModExplorerRow>());
        await ShowPreviewAsync();
    }

    private async Task ShowPreviewAsync()
    {
        string? path = _viewModel.SelectedFile?.ShownPath;
        if (path == _previewedPath && path != null)
            return;
        StopPreview();
        _previewedPath = path;
        if (path == null)
        {
            Preview.ShowInfo(Strings.Ui_Misc2_SelectAnAssetToPreviewIt);
            return;
        }
        CancellationTokenSource preview = _previewCts = new CancellationTokenSource();
        CancellationToken token = preview.Token;
        try
        {
            if (new FileInfo(path).Length > MaxPreviewBytes)
            {
                Preview.ShowInfo(Strings.Ui_FileTooLargePreview);
                return;
            }
            byte[] content = await File.ReadAllBytesAsync(path, token);
            if (!token.IsCancellationRequested)
                Preview.Preview(Path.GetFileName(path), content, _viewModel.ClientRoot);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("ModExplorerPage::ShowPreviewAsync", "The preview could not be loaded: " + ex.Message);
            Preview.ShowInfo(Strings.Ui_CouldNotLoadPreview);
        }
    }

    private void StopPreview()
    {
        CancellationTokenSource? preview = Interlocked.Exchange(ref _previewCts, null);
        preview?.Cancel();
        preview?.Dispose();
        _previewedPath = null;
        Preview.ClearPreview();
    }

    private void Files_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.OriginalSource) is { } row)
            _viewModel.Open(row);
    }

    private void Files_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when Files.SelectedItem is ModExplorerRow row:
                _viewModel.Open(row);
                break;
            case Key.Back:
                _viewModel.GoUp();
                break;
            case Key.Delete when _viewModel.CanRestore:
                _viewModel.RestoreCommand.Execute(null);
                break;
            case Key.F5:
                _viewModel.RefreshCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFile(e) != null && TargetOf(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Files_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DroppedFile(e) is { } source && TargetOf(e) is { } file)
            await _viewModel.ReplaceAsync(file, source);
    }

    private RobloxClientFile? TargetOf(DragEventArgs e) => RowAt(e.OriginalSource)?.File ?? _viewModel.SelectedFile;

    private static string? DroppedFile(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files && File.Exists(files[0]) ? files[0] : null;

    private ModExplorerRow? RowAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(Files, element) is ListBoxItem { DataContext: ModExplorerRow row } ? row : null;

    private void Adjust_Click(object sender, RoutedEventArgs e) => EditImage(static file => new ImageAdjustWindow(file.ShownPath, file.Relative));

    private void Recolor_Click(object sender, RoutedEventArgs e) => EditImage(static file => new ImageRecolorWindow(file.ShownPath, file.Relative));

    private void EditImage(Func<RobloxClientFile, Window> create)
    {
        const string LOG_IDENT = "ModExplorerPage::EditImage";
        if (_viewModel.SelectedFile is not { } file)
            return;
        try
        {
            Window editor = create(file);
            editor.Owner = Window.GetWindow(this);
            editor.ShowOwnedDialog();
            _viewModel.RefreshCommand.Execute(null);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Preview.ShowInfo(Strings.Ui_CouldNotLoadPreview);
        }
    }
}
