using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Dialogs;

namespace Voidstrap.UI.Elements.Editor;

public partial class KeystrokeThemeEditorWindow : WpfUiWindow
{
    private const string ImageFilter = "Image Files (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files (*.*)|*.*";

    private string _themeName;
    private string _themeDirectory;
    private bool _selectOnSave;
    private readonly DispatcherTimer _compileTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _savedCode;
    private bool _deleted;
    private nint _overlayHandle;

    public KeystrokeThemeEditorWindow(string themeName)
    {
        InitializeComponent();
        VisualStudioTheme.Apply(this);

        KeystrokeTheme theme = KeystrokeThemeManager.GetTheme(themeName);
        _selectOnSave = KeystrokeThemeManager.IsBuiltIn(theme.Name);
        _themeName = _selectOnSave ? KeystrokeThemeManager.GetUniqueName(theme.Name) : themeName;
        _themeDirectory = KeystrokeThemeManager.GetThemeFolder(_themeName);
        _savedCode = KeystrokeThemeLook.Apply(theme.GetXml(), KeystrokeThemeLook.For(theme.Name));

        UpdateThemeHeading();
        UpdateThemeActions();
        ReferenceView.Text = KeystrokeXmlTemplates.Reference;
        CodeEditor.Text = _savedCode;

        TryPad.View.ThemeStateChanged += OnThemeStateChanged;
        _compileTimer.Tick += OnCompileTick;
        CodeEditor.TextChanged += OnCodeEditorTextChanged;
        CodeEditor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
        Closed += OnWindowClosed;
        RegisterMcpEditor();

        CompileNow();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Closed -= OnWindowClosed;
        _compileTimer.Stop();
        _compileTimer.Tick -= OnCompileTick;
        TryPad.View.ThemeStateChanged -= OnThemeStateChanged;
        CodeEditor.TextChanged -= OnCodeEditorTextChanged;
        CodeEditor.TextArea.Caret.PositionChanged -= OnCaretPositionChanged;
        TryPad.View.Dispose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Window? owner = Owner;
        if (!Voidstrap.Utility.Platform.IsWindows || owner is not { Topmost: true })
            return;
        nint ownerHandle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        if (ownerHandle == IntPtr.Zero || !Voidstrap.Integrations.Overlays.OverlayDiagnostics.IsOverlayHandle(ownerHandle))
            return;
        nint handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        _overlayHandle = handle;
        Voidstrap.Integrations.Overlays.OverlayDiagnostics.RegisterOverlayHandle(handle);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_overlayHandle != IntPtr.Zero)
        {
            Voidstrap.Integrations.Overlays.OverlayDiagnostics.UnregisterOverlayHandle(_overlayHandle);
            _overlayHandle = IntPtr.Zero;
        }
        base.OnClosed(e);
    }

    private void OnCodeEditorTextChanged(object? sender, EventArgs e)
    {
        _compileTimer.Stop();
        _compileTimer.Start();
    }

    private void OnCompileTick(object? sender, EventArgs e) => CompileNow();

    private string? CompileNow()
    {
        _compileTimer.Stop();
        ReadThemeParts();
        return TryPad.View.Load(CodeEditor.Text, _themeDirectory);
    }

    private void OnThemeStateChanged(string? error)
    {
        StatusText.Text = error == null ? Strings.Ui_Keystrokes_Editor_CodeValid : $"{Strings.Ui_Keystrokes_Editor_CodeInvalid}: {error}";
        StatusText.Foreground = error == null ? Brushes.LightGreen : Brushes.IndianRed;
    }

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        var caret = CodeEditor.TextArea.Caret;
        CaretText.Text = $"{caret.Line}:{caret.Column}";
    }

    private void ReplaceCode(string code)
    {
        CodeEditor.Document.Replace(0, CodeEditor.Document.TextLength, code);
        CompileNow();
    }

    private void OnExampleClicked(object sender, RoutedEventArgs e) =>
        ReplaceCode(
            (sender as FrameworkElement)?.Tag switch
            {
                "Minimal" => KeystrokeXmlTemplates.Minimal,
                "Mouse" => KeystrokeXmlTemplates.Mouse,
                "Cps" => KeystrokeXmlTemplates.Cps,
                _ => KeystrokeXmlTemplates.Classic,
            }
        );

    private void OnAddImageClicked(object sender, RoutedEventArgs e)
    {
        if (ImportImage() is { } image)
            CodeEditor.Document.Insert(CodeEditor.CaretOffset, $"\"{image}\"");
    }

    private string? ImportImage()
    {
        const string LOG_IDENT = "KeystrokeThemeEditorWindow::ImportImage";

        Microsoft.Win32.OpenFileDialog dialog = new() { Filter = ImageFilter, Title = Strings.Ui_Keystrokes_Editor_AddImage };
        if (dialog.ShowDialog() != true)
            return null;
        string fileName = Path.GetFileName(dialog.FileName);
        string destination = Path.Combine(_themeDirectory, fileName);
        try
        {
            Directory.CreateDirectory(_themeDirectory);
            if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                File.Copy(dialog.FileName, destination, overwrite: true);
            return "theme://" + fileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The image could not be added: " + ex.Message);
            Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Hand);
            return null;
        }
    }

    private void OnOpenFolderClicked(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_themeDirectory);
        Utilities.ShellExecute(_themeDirectory);
    }

    private void OnRevertClicked(object sender, RoutedEventArgs e) => ReplaceCode(_savedCode);

    private void EditorSettings_Click(object sender, RoutedEventArgs e) => new EditorSettingsWindow().ShowOwnedDialog();

    private void UpdateThemeHeading()
    {
        Title = $"{Strings.Ui_Keystrokes_Editor_Title}: {_themeName}";
        TitleBarControl.Title = Title;
        EditorThemeNameText.Text = _themeName;
    }

    private void UpdateThemeActions()
    {
        bool custom = KeystrokeThemeManager.IsCustom(_themeName);
        DeleteThemeButton.IsEnabled = custom;
        DeleteThemeMenuItem.IsEnabled = custom;
    }

    private bool SaveCode()
    {
        string code = CodeEditor.Text;
        if (!KeystrokeThemeManager.SaveCustomTheme(new KeystrokeTheme { Name = _themeName, XmlSource = code }))
            return false;
        _savedCode = code;
        KeystrokeThemeLook.Store(_themeName, new());
        if (_selectOnSave)
            KeystrokeThemeManager.ActivateTheme(_themeName);
        else
            KeystrokeThemeManager.NotifyThemeChanged();
        UpdateThemeActions();
        return true;
    }

    private bool TrySave()
    {
        if (CompileNow() is { } error && Frontend.ShowMessageBox(error, MessageBoxImage.Warning, MessageBoxButton.OKCancel) != MessageBoxResult.OK)
            return false;
        if (SaveCode())
            return true;
        Frontend.ShowMessageBox(Strings.Ui_Keystrokes_AddTheme_ErrorSaveFailed, MessageBoxImage.Hand);
        return false;
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e) => TrySave();

    private void OnSaveAsClicked(object sender, RoutedEventArgs e)
    {
        if (CompileNow() is { } error && Frontend.ShowMessageBox(error, MessageBoxImage.Warning, MessageBoxButton.OKCancel) != MessageBoxResult.OK)
            return;
        string? name = PromptSaveAsName(KeystrokeThemeManager.GetUniqueName(_themeName + " copy"));
        if (name == null)
            return;
        SaveAs(name);
    }

    private string? PromptSaveAsName(string initial)
    {
        while (true)
        {
            TextInputDialog dialog = new(Strings.SettingsProfiles_Name, initial)
            {
                Title = Strings.Ui_Keystrokes_Editor_SaveAs,
                MaxLength = 80,
            };
            dialog.ShowOwnedDialog();
            if (!dialog.Confirmed)
                return null;
            string name = dialog.Value.Trim();
            string? error =
                name.Length == 0 ? Strings.Ui_Keystrokes_AddTheme_ErrorEmpty
                : name.EndsWith('.') ? Strings.Ui_Keystrokes_AddTheme_ErrorWindowsReserved
                : !KeystrokeThemeManager.IsValidName(name) ? Strings.Ui_Keystrokes_AddTheme_ErrorInvalid
                : KeystrokeThemeManager.GetAllThemeNames().Contains(name, StringComparer.OrdinalIgnoreCase) ? Strings.Ui_Keystrokes_AddTheme_ErrorExists
                : null;
            if (error == null)
                return name;
            Frontend.ShowMessageBox(error, MessageBoxImage.Warning);
            initial = name;
        }
    }

    private void SaveAs(string name)
    {
        const string LOG_IDENT = "KeystrokeThemeEditorWindow::SaveAs";

        string code = CodeEditor.Text;
        string sourceDirectory = _themeDirectory;
        string targetDirectory = KeystrokeThemeManager.GetThemeFolder(name);
        if (!KeystrokeThemeManager.SaveCustomTheme(new KeystrokeTheme { Name = name, XmlSource = code }))
        {
            Frontend.ShowMessageBox(Strings.Ui_Keystrokes_AddTheme_ErrorSaveFailed, MessageBoxImage.Hand);
            return;
        }
        try
        {
            if (Directory.Exists(sourceDirectory) && !string.Equals(Path.GetFullPath(sourceDirectory), Path.GetFullPath(targetDirectory), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(targetDirectory);
                foreach (string source in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(sourceDirectory, source);
                    if (relative.Equals("Theme.xml", StringComparison.OrdinalIgnoreCase) || relative.Equals("Theme.json", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string target = Path.Combine(targetDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target, overwrite: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The theme assets could not be copied: " + ex.Message);
        }
        _themeName = name;
        _themeDirectory = targetDirectory;
        _selectOnSave = false;
        _savedCode = code;
        UpdateThemeHeading();
        UpdateThemeActions();
        KeystrokeThemeManager.ActivateTheme(name);
        CompileNow();
    }

    private void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (!KeystrokeThemeManager.IsCustom(_themeName))
            return;
        string prompt = string.Format(Strings.Ui_Keystrokes_DeleteConfirm, _themeName);
        if (Frontend.ShowMessageBox(prompt, MessageBoxImage.Question, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        if (!KeystrokeThemeManager.DeleteCustomTheme(_themeName))
        {
            Frontend.ShowMessageBox(Strings.Ui_Keystrokes_Editor_DeleteFailed, MessageBoxImage.Hand);
            return;
        }
        _deleted = true;
        Close();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_deleted)
            return;
        if (CodeEditor.Text == _savedCode)
            return;
        MessageBoxResult answer = Frontend.ShowMessageBox(Strings.Ui_Keystrokes_Editor_UnsavedPrompt, MessageBoxImage.Question, MessageBoxButton.YesNoCancel);
        e.Cancel = answer switch
        {
            MessageBoxResult.Yes => !TrySave(),
            MessageBoxResult.No => false,
            _ => true,
        };
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
