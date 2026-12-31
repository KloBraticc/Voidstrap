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

    public ICommand OpenClipsFolderCommand { get; } = new RelayCommand(static () => PlatformShell.TryOpenFolder(ClipLibrary.Folder));

    public string ClipperDescription => ClipperSettingsViewModel.Describe(ClipperService.Preferences);

    public bool ClipperIsClipMode => ClipperService.ClipMode;

    public bool ClipperEnabled
    {
        get => App.Settings.Prop.ClipperEnabled;
        set
        {
            if (value == App.Settings.Prop.ClipperEnabled)
                return;
            if (!value
                && ClipperService.Status.BufferedMs > 0
                && Frontend.ShowMessageBox(Strings.Ui_Clipper_DisablePrompt, MessageBoxImage.Warning, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                OnPropertyChanged(nameof(ClipperEnabled));
                return;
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
