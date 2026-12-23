using System.Windows;
using System.Windows.Controls;
using Voidstrap.Integrations.Nvidia;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Settings.Pages;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class AddNvidiaFFlagWindow : WpfUiWindow
{
    private const int SingleTab = 0;

    private const int NipTab = 1;

    private static readonly string[] RowTypes = ["Dword", "Boolean", "Hex"];

    public List<NvidiaEditorEntry> ResultEntries { get; private set; } = [];

    public AddNvidiaFFlagWindow()
    {
        InitializeComponent();
        UpdateState();
        NameBox.Focus();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        string? error = Tabs.SelectedIndex switch
        {
            SingleTab => AddSingle(),
            NipTab => ImportNip(),
            _ => AddRows(),
        };
        if (error is null)
            DialogResult = true;
        else if (Tabs.SelectedIndex == SingleTab)
            SingleStatusText.Text = error;
        else
            Frontend.ShowMessageBox(error, MessageBoxImage.Exclamation);
    }

    private string? AddSingle()
    {
        string type = (string)((ComboBoxItem)ValueTypeBox.SelectedItem).Content;
        return TryAdd(NameBox.Text, SettingIdBox.Text, ValueBox.Text, type, ResultEntries = []);
    }

    private string? ImportNip()
    {
        if (!NvidiaNip.TryParse(NipTextBox.Text, out List<NvidiaEditorEntry> entries) || entries.Count == 0)
            return Strings.Nvidia_InvalidNip;
        ResultEntries = entries;
        return null;
    }

    private string? AddRows()
    {
        ResultEntries = [];
        string[] lines = FullValueBox.Text.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
            return "Paste at least one setting row.";

        for (int index = 0; index < lines.Length; index++)
        {
            string[] parts = lines[index].Split('|', StringSplitOptions.TrimEntries);
            string? error = parts.Length == 4 ? TryAdd(parts[0], parts[1], parts[2], parts[3], ResultEntries) : "Use Name | ID | Value | Type.";
            if (error is not null)
                return "Row " + (index + 1) + ": " + error;
        }
        return null;
    }

    private static string? TryAdd(string name, string rawId, string rawValue, string type, List<NvidiaEditorEntry> target)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Enter a setting name.";
        if (!NvidiaNip.TryParseId(rawId, out uint id))
            return "Enter a valid decimal or hex setting ID.";
        if (!RowTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
            return "The value type must be Dword, Boolean, or Hex.";

        string value = string.IsNullOrWhiteSpace(rawValue) ? "0" : rawValue;
        if (!NvidiaValue.TryParse(value, type, out _))
            return "Enter a valid value for the selected type.";

        NvidiaEditorEntry entry = NvidiaNip.CreateEntry(name, id, value, type);
        target.RemoveAll(existing => existing.SettingId == entry.SettingId);
        target.Add(entry);
        return null;
    }

    private void ImportFromFile_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "AddNvidiaFFlagWindow::ImportFromFile_Click";
        if (!NvidiaApplyFlow.TryChooseNip(out string path))
            return;
        try
        {
            if (!NvidiaNip.TryLoad(path, out List<NvidiaEditorEntry> entries) || entries.Count == 0)
            {
                Frontend.ShowMessageBox(Strings.Nvidia_InvalidNip, MessageBoxImage.Exclamation);
                return;
            }
            NipTextBox.Text = NvidiaNip.Serialize(entries);
            ImportStatusText.Text = Path.GetFileName(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
        }
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateState();

    private void Input_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void UpdateState()
    {
        if (AddButton is null || Tabs is null || SingleStatusText is null)
            return;
        SingleStatusText.Text = string.Empty;
        AddButton.Content = Tabs.SelectedIndex == SingleTab ? "Add Setting" : "Import Settings";
        if (Tabs.SelectedIndex != NipTab)
            ImportStatusText.Text = string.Empty;
    }
}
