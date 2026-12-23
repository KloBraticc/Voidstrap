using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Voidstrap.Integrations.Nvidia;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.Elements.Editor;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class NvidiaFFlagEditorPage : UiPage
{
    private sealed record HistoryEntry(string Message, List<NvidiaEditorEntry> Snapshot, DateTime Timestamp)
    {
        public override string ToString() => Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + Message;
    }

    private const int MaxHistoryEntries = 100;

    private readonly ObservableCollection<HistoryEntry> _history = [];

    private readonly ListCollectionView _view;

    private List<NvidiaEditorEntry>? _editSnapshot;

    private bool _editCommitted;

    public ObservableCollection<NvidiaEditorEntry> Entries { get; } = [];

    public IReadOnlyList<string> ValueTypes { get; } = Enum.GetNames<NvSettingType>();

    public NvidiaFFlagEditorPage()
    {
        DataContext = this;
        InitializeComponent();
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(Entries);
        _view.Filter = MatchesSearch;
        DataGridRef.ItemsSource = _view;
        HistoryListBox.ItemsSource = _history;
    }

    private void EditorSettings_Click(object sender, RoutedEventArgs e) =>
        new EditorSettingsWindow(DataGridRef, App.Settings.Prop.NvidiaEditorAppearance).ShowOwnedDialog();

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "NvidiaFFlagEditorPage::Page_Loaded";
        EditorAppearance.Apply(DataGridRef, App.Settings.Prop.NvidiaEditorAppearance);
        try
        {
            ReplaceEntries(NvidiaNip.LoadDefault().OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => CommitEdit();

    private bool MatchesSearch(object item)
    {
        string search = SearchTextBox.Text.Trim();
        return item is NvidiaEditorEntry entry
            && (search.Length == 0
                || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.SettingId.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.Value.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.ValueType.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CommitEdit();
        RefreshView();
    }

    private void DataGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e) => _editSnapshot ??= Snapshot();

    private void DataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        _editCommitted |= e.EditAction == DataGridEditAction.Commit;

    private void DataGrid_RowEditEnding(object sender, DataGridRowEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, FinishEdit);

    private void CommitEdit()
    {
        if (_editSnapshot is null)
            return;
        if (!DataGridRef.CommitEdit(DataGridEditingUnit.Row, true))
            DataGridRef.CancelEdit(DataGridEditingUnit.Row);
        FinishEdit();
    }

    private void FinishEdit()
    {
        if (_editSnapshot is not { } snapshot || _view.IsEditingItem)
            return;

        bool committed = _editCommitted;
        _editSnapshot = null;
        _editCommitted = false;
        if (!committed)
            return;

        if (Normalize())
        {
            RecordHistory("Edited a flag", snapshot);
            Save();
            RefreshView();
            return;
        }
        ReplaceEntries(snapshot);
        Frontend.ShowMessageBox(Strings.Nvidia_InvalidValue, MessageBoxImage.Exclamation);
    }

    private bool Normalize()
    {
        HashSet<uint> ids = [];
        foreach (NvidiaEditorEntry entry in Entries)
        {
            if (
                !NvidiaNip.TryParseId(entry.SettingId, out uint id)
                || !ids.Add(id)
                || !NvidiaValue.TryParse(entry.Value, entry.ValueType, out NvidiaValue? value)
            )
                return false;
            entry.SettingId = id.ToString(CultureInfo.InvariantCulture);
            entry.Value = value.Text;
        }
        return true;
    }

    private void DataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCounters();

    private void RefreshView()
    {
        if (!_view.IsEditingItem)
            _view.Refresh();
        UpdateCounters();
    }

    private void UpdateCounters()
    {
        TotalFlagsTextBlock.Text = string.Format(Strings.Ui_FlagsAdded, Entries.Count);
        SelectedFlagsTextBlock.Text = string.Format(Strings.Ui_SelectedCount, DataGridRef.SelectedItems.Count);
        EmptyStatePanel.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateTextBlock.Text = Entries.Count == 0 ? Strings.Ui_Pages_AddAnNVIDIASettingToGet : "No NVIDIA flags match your search.";
    }

    private List<NvidiaEditorEntry> Snapshot() => [.. Entries.Select(entry => entry.Clone())];

    private void ReplaceEntries(IEnumerable<NvidiaEditorEntry> entries)
    {
        List<NvidiaEditorEntry> replacement = [.. entries];
        Entries.Clear();
        foreach (NvidiaEditorEntry entry in replacement)
            Entries.Add(entry);
        RefreshView();
    }

    private void ChangeEntries(string message, IEnumerable<NvidiaEditorEntry> entries)
    {
        List<NvidiaEditorEntry> snapshot = Snapshot();
        ReplaceEntries(entries);
        RecordHistory(message, snapshot);
        Save();
    }

    private void Save()
    {
        const string LOG_IDENT = "NvidiaFFlagEditorPage::Save";
        try
        {
            NvidiaNip.Save(NvidiaNip.DefaultPath, Entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox("Failed to save NIP file:\n" + ex.Message, MessageBoxImage.Error);
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        AddNvidiaFFlagWindow dialog = new() { Owner = Window.GetWindow(this) };
        if (dialog.ShowOwnedDialog() != true)
            return;

        HashSet<string> added = [.. dialog.ResultEntries.Select(entry => entry.SettingId)];
        SearchTextBox.Text = string.Empty;
        ChangeEntries(
            added.Count == 1 ? "Added 1 flag" : "Added " + added.Count + " flags",
            Entries.Where(entry => !added.Contains(entry.SettingId)).Concat(dialog.ResultEntries)
        );
        DataGridRef.SelectedItem = dialog.ResultEntries[0];
        DataGridRef.ScrollIntoView(dialog.ResultEntries[0]);
    }

    private void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        List<NvidiaEditorEntry> selected = [.. DataGridRef.SelectedItems.OfType<NvidiaEditorEntry>()];
        if (selected.Count > 0)
            ChangeEntries(selected.Count == 1 ? "Deleted 1 flag" : "Deleted " + selected.Count + " flags", Entries.Except(selected));
    }

    private void DeleteAll_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        if (Entries.Count == 0)
            ShowInfo(Strings.Ui_NoFlagsToDelete);
        else if (
            Frontend.ShowMessageBox("Are you sure you want to delete all flags?", MessageBoxImage.Exclamation, MessageBoxButton.YesNo)
            == MessageBoxResult.Yes
        )
            ChangeEntries("Deleted all flags", []);
    }

    private void ExportNip_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "NvidiaFFlagEditorPage::ExportNip_Click";
        CommitEdit();
        if (Entries.Count == 0)
        {
            ShowInfo(Strings.Ui_NoNvidiaSettingsToExport);
            return;
        }

        Microsoft.Win32.SaveFileDialog dialog = new()
        {
            Title = Strings.Ui_ExportNvidiaProfile,
            Filter = "NVIDIA Profile (*.nip)|*.nip",
            FileName = "Voidstrap.nip",
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            NvidiaNip.Save(dialog.FileName, Entries);
            ShowInfo(Strings.Ui_NvidiaProfileExported);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox("Failed to export NIP file:\n\n" + ex.Message, MessageBoxImage.Error);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        if (Entries.Count == 0)
            ShowInfo(Strings.Ui_NoFlagsToCopy);
        else if (ClipboardService.SetText(NvidiaNip.Serialize(Entries)))
            ShowInfo(string.Format(Strings.Ui_CopiedNvidia, Entries.Count, "a NIP profile"));
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        await NvidiaApplyFlow.ApplyAsync(sender, Entries);
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        if (await NvidiaApplyFlow.ResetAsync(sender))
            ChangeEntries("Reset every NVIDIA flag", []);
    }

    private void BackButton(object sender, RoutedEventArgs e)
    {
        if (NavigationService?.CanGoBack == true)
            NavigationService.GoBack();
        else
            NavigationService?.Navigate(new NvidiaFastFlagsPage());
    }

    private void RecordHistory(string message, List<NvidiaEditorEntry> snapshot)
    {
        _history.Insert(0, new HistoryEntry(message, snapshot, DateTime.Now));
        if (_history.Count > MaxHistoryEntries)
            _history.RemoveAt(MaxHistoryEntries);
        UpdateHistoryCount();
    }

    private void UndoHistoryButton_Click(object sender, RoutedEventArgs e) => UndoSelected();

    private void HistoryListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e) => UndoSelected();

    private void UndoSelected()
    {
        CommitEdit();
        if (HistoryListBox.SelectedItem is not HistoryEntry entry)
            return;
        ReplaceEntries(entry.Snapshot);
        Save();
        _history.Remove(entry);
        UpdateHistoryCount();
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        UpdateHistoryCount();
    }

    private void UpdateHistoryCount() =>
        HistoryCountTextBlock.Text = _history.Count switch
        {
            0 => Strings.Ui_Pages_NoChangesRecorded,
            1 => "1 change recorded",
            int count => count + " changes recorded",
        };

    private static void ShowInfo(string message) => Frontend.ShowMessageBox(message, MessageBoxImage.Asterisk);
}
