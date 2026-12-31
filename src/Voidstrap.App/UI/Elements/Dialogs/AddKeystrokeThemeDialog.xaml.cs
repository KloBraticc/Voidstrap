using System.Windows;
using Microsoft.Win32;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.UI.Elements.Base;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class AddKeystrokeThemeDialog : WpfUiWindow
{
    private string _importFilePath = string.Empty;

    public bool Created { get; private set; }

    public string ThemeName { get; private set; } = string.Empty;

    public bool OpenEditor { get; private set; }

    public AddKeystrokeThemeDialog()
    {
        InitializeComponent();
        TemplateComboBox.ItemsSource = KeystrokeThemeManager.GetAllThemeNames();
        TemplateComboBox.SelectedItem = KeystrokeThemeManager.ActiveTheme.Name;
        ThemeNameBox.Text = KeystrokeThemeManager.GetUniqueName("Custom Theme");
    }

    private void OnBrowseImportClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Theme Files (*.xml;*.json;*.zip)|*.xml;*.json;*.zip|All Files (*.*)|*.*",
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            _importFilePath = dialog.FileName;
            ImportPathText.Text = Path.GetFileName(_importFilePath);
            ImportErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnOkClicked(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedIndex == 0)
            CreateTheme();
        else
            ImportTheme();
    }

    private void CreateTheme()
    {
        string name = ThemeNameBox.Text.Trim();
        string? error = KeystrokeThemeManager.FindNameError(name);
        if (error == null && !KeystrokeThemeManager.SaveCustomTheme(KeystrokeThemeManager.GetTheme(TemplateComboBox.SelectedItem as string).Clone(name)))
            error = Strings.Ui_Keystrokes_AddTheme_ErrorSaveFailed;

        if (error == null)
            Finish(name, openEditor: true);
        else
            ShowError(ErrorText, error);
    }

    private void ImportTheme()
    {
        if (!File.Exists(_importFilePath))
            ShowError(ImportErrorText, Strings.Ui_Keystrokes_AddTheme_ErrorSelectFile);
        else if (!KeystrokeThemeManager.ImportCustomTheme(_importFilePath, out string importedName))
            ShowError(ImportErrorText, Strings.Ui_Keystrokes_AddTheme_ErrorImportFailed);
        else
            Finish(importedName, openEditor: false);
    }

    private void Finish(string name, bool openEditor)
    {
        ThemeName = name;
        OpenEditor = openEditor;
        Created = true;
        DialogResult = true;
    }

    private static void ShowError(System.Windows.Controls.TextBlock target, string message)
    {
        target.Text = message;
        target.Visibility = Visibility.Visible;
    }
}
