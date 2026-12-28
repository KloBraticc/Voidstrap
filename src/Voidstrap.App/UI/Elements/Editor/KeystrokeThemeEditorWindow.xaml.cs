using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.UI.Elements.Base;

namespace Voidstrap.UI.Elements.Editor;

public partial class KeystrokeThemeEditorWindow : WpfUiWindow
{
    private const string ImageFilter = "Image Files (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files (*.*)|*.*";

    private readonly string _themeName;
    private readonly string _themeDirectory;
    private readonly bool _selectOnSave;
    private readonly DispatcherTimer _compileTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _savedCode;

    public KeystrokeThemeEditorWindow(string themeName)
    {
        InitializeComponent();
        VisualStudioTheme.Apply(this);

        KeystrokeTheme theme = KeystrokeThemeManager.GetTheme(themeName);
        _selectOnSave = KeystrokeThemeManager.IsBuiltIn(theme.Name);
        _themeName = _selectOnSave ? KeystrokeThemeManager.GetUniqueName(theme.Name) : themeName;
        _themeDirectory = KeystrokeThemeManager.GetThemeFolder(_themeName);
        _savedCode = KeystrokeThemeLook.Apply(theme.GetXml(), KeystrokeThemeLook.For(theme.Name));

        Title = $"{Strings.Ui_Keystrokes_Editor_Title}: {_themeName}";
        TitleBarControl.Title = Title;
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
                "Jkps" => KeystrokeXmlTemplates.Jkps,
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

    private bool SaveCode()
    {
        string code = CodeEditor.Text;
        if (!KeystrokeThemeManager.SaveCustomTheme(new KeystrokeTheme { Name = _themeName, XmlSource = code }))
            return false;
        _savedCode = code;
        KeystrokeThemeLook.Store(_themeName, new());
        if (_selectOnSave)
            KeystrokeThemeManager.ActivateTheme(_themeName);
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

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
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
