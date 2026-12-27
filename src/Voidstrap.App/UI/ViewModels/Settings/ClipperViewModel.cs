using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations.Clipper;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class ClipperViewModel : NotifyPropertyChangedViewModel
{
    public ClipperViewModel()
    {
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
    }

    public ICommand OpenClipsFolderCommand { get; } = new RelayCommand(static () => Utilities.ShellExecute(ClipLibrary.Folder));

    public string ClipperDescription => ClipperSettingsViewModel.Describe(ClipperService.ActivePreferences);

    public bool ClipperIsClipMode => ClipperService.ClipMode;

    public bool ClipperEnabled
    {
        get => App.Settings.Prop.ClipperEnabled;
        set
        {
            if (value == App.Settings.Prop.ClipperEnabled)
                return;
            if (!value && (ClipperService.Status.Recording != 0 || ClipperService.Status.BufferedMs > 0))
            {
                MessageBoxResult answer = MessageBox.Show(
                    string.Format(Strings.Ui_Clipper_DisablePrompt, ClipperService.Status.Recording != 0 ? Strings.Ui_Clipper_SummaryRecord : Strings.Ui_Clipper_CaptureSettings),
                    Strings.Ui_Clipper_Title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    OnPropertyChanged(nameof(ClipperEnabled));
                    return;
                }
            }
            App.Settings.Prop.ClipperEnabled = value;
            App.Settings.SaveDeferred();
            ClipperService.ApplySettings();
            Refresh();
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(ClipperDescription));
    }

    public void Activate()
    {
        ClipperService.StateChanged -= OnCaptureChanged;
        ClipperService.StateChanged += OnCaptureChanged;
        Refresh();
    }

    public void Deactivate() => ClipperService.StateChanged -= OnCaptureChanged;

    private void OnCaptureChanged() => Refresh();

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => Refresh();
}
