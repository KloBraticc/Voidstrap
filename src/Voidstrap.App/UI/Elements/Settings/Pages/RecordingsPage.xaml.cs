using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.ViewModels.ContextMenu;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class RecordingsPage : UiPage
{
    private const string DragFormat = "Voidstrap.Recordings";

    private readonly RecordingsViewModel _viewModel = new();

    private Point? _dragStart;

    private RecordingRow? _pressedRow;

    private long _trimStartMs;

    private long _trimEndMs;

    private bool _isWorking;

    public RecordingsPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
        Player.PositionChanged += Player_PositionChanged;
    }

    private IReadOnlyList<RecordingRow> Targets => _viewModel.Current is { } current ? [current] : _viewModel.Selection;

    internal void ShowList()
    {
        Player.Close();
        _viewModel.Current = null;
        UpdateBreadcrumb();
    }

    internal void Release()
    {
        Player.PositionChanged -= Player_PositionChanged;
        Player.Close();
        _viewModel.Dispose();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        Breadcrumb.RemoveBackRequestedHandler(this, OnBreadcrumbBack);
        Breadcrumb.AddBackRequestedHandler(this, OnBreadcrumbBack);
        System.ComponentModel.PropertyChangedEventManager.RemoveHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        System.ComponentModel.PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        VoidstrapPresence.Set(new VoidstrapPresenceContext(nameof(RecordingsPage), Voidstrap.Utility.RpcText.Mark("Recordings")));
        _viewModel.Watch();
        UpdateBreadcrumb();
        await _viewModel.LoadAsync();
        if (IsLoaded && _viewModel.Current is { } current)
            await OpenAsync(current);
        _ = Task.Run(RecordingLibrary.RemoveOldPictures);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        Breadcrumb.RemoveBackRequestedHandler(this, OnBreadcrumbBack);
        System.ComponentModel.PropertyChangedEventManager.RemoveHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        VoidstrapPresence.Clear(nameof(RecordingsPage));
        _viewModel.StopWatching();
        Player.Close();
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _viewModel.RefreshTexts();

    private void OnBreadcrumbBack(object sender, RoutedEventArgs e) => ShowList();

    private void UpdateBreadcrumb()
    {
        Breadcrumb.SetRootTitle(this, _viewModel.Current == null ? null : Strings.Ui_Recordings_Title);
        if (_viewModel.Current is { } current)
            BreadcrumbHeader.Set(this, current.Title);
        else
            BreadcrumbHeader.SetLocalized(this, nameof(Strings.Ui_Recordings_Title));
    }

    private async Task OpenAsync(RecordingRow row)
    {
        Player.Close();
        _viewModel.Current = row;
        UpdateBreadcrumb();
        if (!row.HasDuration)
            await row.LoadAsync();
        if (!ReferenceEquals(_viewModel.Current, row) || !IsLoaded)
            return;
        TrimPanel.Visibility = row.DurationMs > ClipItemViewModel.ShortestClipMs ? Visibility.Visible : Visibility.Collapsed;
        SetTrim(0, row.DurationMs);
        Player.Open(row.Recording.ToClip(row.DurationMs), row.Picture);
        Player.Focus();
    }

    private void Videos_SelectionChanged(object sender, SelectionChangedEventArgs e) => _viewModel.Select(Videos.SelectedItems.Cast<RecordingRow>());

    private async void Videos_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) is { } row)
            await OpenAsync(row);
    }

    private async void Videos_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when _viewModel.HasSingleSelection:
                e.Handled = true;
                await OpenAsync(_viewModel.Selection[0]);
                break;
            case Key.Delete when _viewModel.HasSelection:
                e.Handled = true;
                await DeleteAsync();
                break;
            case Key.F2 when _viewModel.HasSingleSelection:
                e.Handled = true;
                await RenameAsync();
                break;
        }
    }

    private void Videos_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressedRow = RowAt(e.OriginalSource);
        _dragStart = _pressedRow == null ? null : e.GetPosition(this);
        bool keepsSelection = _pressedRow != null && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1 && _viewModel.Selection.Count > 1 && _viewModel.Selection.Contains(_pressedRow);
        e.Handled = keepsSelection;
    }

    private void Videos_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart != null && _pressedRow != null && Keyboard.Modifiers == ModifierKeys.None && _viewModel.Selection.Count > 1)
            Videos.SelectedItem = _pressedRow;
        EndDrag();
    }

    private void Videos_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _pressedRow is not { } pressed)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }
        Vector moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        EndDrag();
        List<RecordingRow> rows = _viewModel.Selection.Contains(pressed) ? [.. _viewModel.Selection] : [pressed];
        DataObject data = new(DragFormat, rows);
        data.SetData(DataFormats.FileDrop, PathsOf(rows));
        try
        {
            DragDrop.DoDragDrop(Videos, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("RecordingsPage::Videos_PreviewMouseMove", "The recordings could not be dragged: " + ex.Message);
        }
    }

    private void EndDrag()
    {
        _dragStart = null;
        _pressedRow = null;
    }

    private void Videos_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DraggedRows(e) is { } rows && RowAt(e.OriginalSource) is { } target && !rows.Contains(target) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Videos_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DraggedRows(e) is not { } rows || RowAt(e.OriginalSource) is not { } target || Videos.ItemContainerGenerator.ContainerFromItem(target) is not FrameworkElement card)
            return;
        _viewModel.Move(rows, target, e.GetPosition(card).X > card.ActualWidth / 2);
    }

    private void Groups_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DraggedRows(e) != null && GroupAt(e.OriginalSource) is { } group && (group.IsCollection || group.IsFavorites) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Groups_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DraggedRows(e) is not { } rows || GroupAt(e.OriginalSource) is not { } group)
            return;
        if (group.Collection is { } collection)
            _viewModel.AddTo(collection, rows);
        else if (group.IsFavorites && !rows.TrueForAll(static row => row.IsFavorite))
            _viewModel.ToggleFavorite(rows);
    }

    private static List<RecordingRow>? DraggedRows(DragEventArgs e) => e.Data.GetDataPresent(DragFormat) ? e.Data.GetData(DragFormat) as List<RecordingRow> : null;

    private void Groups_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (GroupAt(e.OriginalSource) is not { Collection: { } collection })
            return;
        e.Handled = true;
        System.Windows.Controls.ContextMenu menu = new() { PlacementTarget = GroupList };
        AddMenuItem(menu, Strings.Library_RenameCollection, () =>
        {
            if (Ask(Strings.Library_CollectionNamePrompt, collection) is { } name)
                _viewModel.RenameCollection(collection, name);
        });
        AddMenuItem(menu, Strings.Library_DeleteCollection, () =>
        {
            if (Frontend.ShowMessageBox(string.Format(Strings.Ui_Recordings_DeleteCollection, collection), MessageBoxImage.Question, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                _viewModel.DeleteCollection(collection);
        });
        menu.IsOpen = true;
    }

    private void AddTo_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<RecordingRow> rows = Targets;
        if (rows.Count == 0 || sender is not FrameworkElement button)
            return;
        System.Windows.Controls.ContextMenu menu = new() { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (string collection in RecordingStore.Collections.Select(static collection => collection.Name))
            AddMenuItem(menu, collection, () => _viewModel.AddTo(collection, rows));
        AddMenuItem(menu, Strings.Library_NewCollection, () => AskForCollection(rows));
        menu.IsOpen = true;
    }

    private static void AddMenuItem(System.Windows.Controls.ContextMenu menu, string text, Action action)
    {
        System.Windows.Controls.MenuItem item = new() { Header = new System.Windows.Controls.TextBlock { Text = text } };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void NewCollection_Click(object sender, RoutedEventArgs e) => AskForCollection(_viewModel.Selection);

    private void AskForCollection(IReadOnlyList<RecordingRow> rows)
    {
        if (Ask(Strings.Library_CollectionNamePrompt, "") is { } name)
            _viewModel.AddCollection(name, rows);
    }

    private string? Ask(string prompt, string initial)
    {
        TextInputDialog dialog = new(prompt, initial) { Owner = Window.GetWindow(this) };
        dialog.ShowOwnedDialog();
        return dialog.Confirmed ? dialog.Value : null;
    }

    private void Favorite_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleFavorite(Targets);

    private void RemoveFrom_Click(object sender, RoutedEventArgs e) => _viewModel.RemoveFromCollection(Targets);

    private async void Rename_Click(object sender, RoutedEventArgs e) => await RenameAsync();

    private async Task RenameAsync()
    {
        if (_isWorking || Targets is not [{ } row] || Ask(Strings.Common_Rename, Path.GetFileNameWithoutExtension(row.FileName)) is not { } name)
            return;
        bool isViewing = _viewModel.IsViewing;
        _isWorking = true;
        try
        {
            Player.Close();
            string path = await _viewModel.RenameAsync(row, name) ?? row.Recording.FullPath;
            if (isViewing)
                await ReopenAsync(path);
            else if (_viewModel.Find(path) is { } renamed)
                Videos.SelectedItem = renamed;
        }
        finally
        {
            _isWorking = false;
        }
    }

    private async Task ReopenAsync(string path)
    {
        if (_viewModel.Find(path) is { } row)
            await OpenAsync(row);
        else
            ShowList();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e) => await DeleteAsync();

    private async Task DeleteAsync()
    {
        IReadOnlyList<RecordingRow> rows = [.. Targets];
        if (
            _isWorking
            || rows.Count == 0
            || Frontend.ShowMessageBox(string.Format(Strings.Ui_Recordings_DeleteConfirm, rows.Count), MessageBoxImage.Warning, MessageBoxButton.YesNo) != MessageBoxResult.Yes
        )
            return;
        _isWorking = true;
        try
        {
            ShowList();
            await _viewModel.DeleteAsync(rows);
        }
        finally
        {
            _isWorking = false;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!Voidstrap.Utility.Platform.IsWindows || Targets.Count == 0)
            return;
        try
        {
            StringCollection files = [];
            files.AddRange(PathsOf(Targets));
            Clipboard.SetFileDropList(files);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("RecordingsPage::Copy_Click", "The recordings could not be copied: " + ex.Message);
        }
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (Targets is [{ } row, ..])
            PlatformShell.TryRevealFile(row.Recording.FullPath);
    }

    private void OpenOutside_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Current is not { } row)
            return;
        Player.Pause();
        Utilities.ShellExecute(row.Recording.FullPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        PlatformShell.TryOpenFolder(Directory.Exists(RecordingLibrary.RobloxFolder) ? RecordingLibrary.RobloxFolder : ClipLibrary.Folder);

    private void Player_PositionChanged(object? sender, EventArgs e)
    {
        if (_trimEndMs == 0 && Player.DurationMs > 1)
            SetTrim(0, Player.DurationMs);
    }

    private void MarkStart_Click(object sender, RoutedEventArgs e)
    {
        long start = Math.Clamp(Player.PositionMs, 0, Math.Max(0, Player.DurationMs - ClipItemViewModel.ShortestClipMs));
        SetTrim(start, _trimEndMs - start >= ClipItemViewModel.ShortestClipMs ? _trimEndMs : Player.DurationMs);
    }

    private void MarkEnd_Click(object sender, RoutedEventArgs e)
    {
        long end = Math.Clamp(Player.PositionMs, ClipItemViewModel.ShortestClipMs, Math.Max(ClipItemViewModel.ShortestClipMs, Player.DurationMs));
        SetTrim(end - _trimStartMs >= ClipItemViewModel.ShortestClipMs ? _trimStartMs : 0, end);
    }

    private void SetTrim(long startMs, long endMs)
    {
        _trimStartMs = startMs;
        _trimEndMs = endMs;
        TrimText.Text = SavedClipInfo.FormatTime(startMs) + " : " + SavedClipInfo.FormatTime(endMs);
        bool isTrimmed = startMs > 0 || endMs < Player.DurationMs && endMs > 0;
        TrimCopyButton.IsEnabled = isTrimmed;
        TrimReplaceButton.IsEnabled = isTrimmed;
    }

    private async void TrimCopy_Click(object sender, RoutedEventArgs e) => await TrimAsync(false);

    private async void TrimReplace_Click(object sender, RoutedEventArgs e) => await TrimAsync(true);

    private async Task TrimAsync(bool replace)
    {
        if (_isWorking || _viewModel.Current is not { } row)
            return;
        _isWorking = true;
        TrimPanel.IsEnabled = false;
        try
        {
            if (replace)
                Player.Close();
            else
                Player.Pause();
            await _viewModel.TrimAsync(row, _trimStartMs, _trimEndMs, replace);
            if (replace)
                await ReopenAsync(row.Recording.FullPath);
        }
        finally
        {
            TrimPanel.IsEnabled = true;
            _isWorking = false;
        }
    }

    private RecordingRow? RowAt(object source) => ItemAt<RecordingRow>(Videos, source);

    private RecordingsViewModel.Group? GroupAt(object source) => ItemAt<RecordingsViewModel.Group>(GroupList, source);

    private static T? ItemAt<T>(ItemsControl list, object source)
        where T : class =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(list, element) is FrameworkElement { DataContext: T item } ? item : null;

    private static string[] PathsOf(IEnumerable<RecordingRow> rows) => rows.Select(static row => row.Recording.FullPath).ToArray();
}
