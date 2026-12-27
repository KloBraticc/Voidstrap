using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Controls;

public partial class ClipperSettingsPanel : UserControl
{
    public event EventHandler? KeybindRequested;

    public ClipperSettingsPanel()
    {
        InitializeComponent();
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(OnPreviewMouseWheel), true);
    }

    private void OpenCaptureFolder_Click(object sender, RoutedEventArgs e) => Utilities.ShellExecute(ClipLibrary.Folder);

    private void KeybindButton_Click(object sender, RoutedEventArgs e) => KeybindRequested?.Invoke(this, EventArgs.Empty);

    private void RestartCapture_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ClipperSettingsViewModel settings)
            settings.RestartCapture();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        DependencyObject? current = e.OriginalSource as DependencyObject;
        while (current != null && current is not ComboBox)
            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        if (current is ComboBox { IsDropDownOpen: false })
            e.Handled = true;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ClipperSettingsViewModel settings)
            return;
        Microsoft.Win32.OpenFolderDialog dialog = new()
        {
            Title = Strings.Ui_Clipper_BrowseFolder,
            Multiselect = false,
        };
        if (Directory.Exists(settings.OutputFolder))
            dialog.InitialDirectory = settings.OutputFolder;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            settings.OutputFolder = dialog.FolderName;
    }
}
