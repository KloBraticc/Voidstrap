using System.Windows;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class ChannelViewModel
{
    private long _compressionSavedBytes;

    private bool _applyingInstallCompression;

    public string InstallCompressionDescription =>
        _compressionSavedBytes > 0
            ? Strings.Ui_Channel_InstallCompression_Description
                + "\n"
                + string.Format(Strings.Ui_Channel_InstallCompression_Saving, Utilities.FormatBytes(_compressionSavedBytes))
            : Strings.Ui_Channel_InstallCompression_Description;

    public bool CompressRobloxInstalls
    {
        get => App.Settings.Prop.CompressRobloxInstalls;
        set
        {
            if (App.Settings.Prop.CompressRobloxInstalls == value)
                return;
            App.Settings.Prop.CompressRobloxInstalls = value;
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(CompressRobloxInstalls));
            RunSafeAsync(ApplyInstallCompressionAsync);
        }
    }

    private async Task ApplyInstallCompressionAsync()
    {
        if (_applyingInstallCompression)
            return;
        _applyingInstallCompression = true;
        try
        {
            bool compress;
            bool supported;
            do
            {
                compress = App.Settings.Prop.CompressRobloxInstalls;
                supported = await Task.Run(() => RobloxInstallCompression.SetAll(compress));
            } while (App.Settings.Prop.CompressRobloxInstalls != compress);
            if (compress && !supported)
            {
                App.Settings.Prop.CompressRobloxInstalls = false;
                App.Settings.SaveDeferred();
                OnPropertyChanged(nameof(CompressRobloxInstalls));
                Frontend.ShowMessageBox(Strings.Ui_Channel_InstallCompression_Unsupported, MessageBoxImage.Exclamation);
            }
        }
        finally
        {
            _applyingInstallCompression = false;
        }
        await RefreshInstallCompressionAsync();
    }

    private async Task RefreshInstallCompressionAsync()
    {
        _compressionSavedBytes = CompressRobloxInstalls ? await Task.Run(RobloxInstallCompression.SavedBytes) : 0;
        OnPropertyChanged(nameof(InstallCompressionDescription));
    }
}
