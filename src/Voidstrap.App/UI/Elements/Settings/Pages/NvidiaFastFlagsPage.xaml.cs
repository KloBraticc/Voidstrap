using System.Windows;
using Voidstrap.Integrations.Nvidia;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class NvidiaFastFlagsPage : UiPage
{
    private readonly NvidiaFastFlagsViewModel _viewModel = new();

    public NvidiaFastFlagsPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e) => _viewModel.Reload();

    private void OpenRawEditor_Click(object sender, RoutedEventArgs e) => NavigationService?.Navigate(new NvidiaFFlagEditorPage());

    private async void Apply_Click(object sender, RoutedEventArgs e) => await NvidiaApplyFlow.ApplyAsync(sender, _viewModel.Entries);

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "NvidiaFastFlagsPage::Import_Click";
        if (!NvidiaApplyFlow.TryChooseNip(out string path))
            return;
        try
        {
            if (!NvidiaNip.TryLoad(path, out List<NvidiaEditorEntry> entries) || entries.Count == 0)
            {
                Frontend.ShowMessageBox(Strings.Nvidia_InvalidNip, MessageBoxImage.Exclamation);
                return;
            }
            NvidiaNip.Save(NvidiaNip.DefaultPath, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
            return;
        }
        _viewModel.Reload();
        await NvidiaApplyFlow.ApplyAsync(sender, _viewModel.Entries);
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (await NvidiaApplyFlow.ResetAsync(sender))
            _viewModel.Reload();
    }
}
