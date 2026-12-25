using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class ModsViewModel
{
    private const string NoSkybox = "";

    private const string ClassicSkybox = "Default";

    private const string SkyboxImageFilter =
        "Image files|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.tif;*.tiff;*.tga;*.pbm;*.pgm;*.ppm;*.qoi;*.ico;*.heic;*.heif;*.avif;*.jfif;*.dds;*.tex|All files|*.*";

    public IReadOnlyList<ChoiceOption<string>> Skyboxes { get; private set; } = [];

    public string SelectedSkybox
    {
        get => App.Settings.Prop.SkyBoxDataSending ? App.Settings.Prop.SkyboxName : NoSkybox;
        set
        {
            if (value is null || value == SelectedSkybox)
                return;
            if (value == SkyboxImageConverter.CustomPackName && !SkyboxImageConverter.HasCustomPack())
                Dispatcher.CurrentDispatcher.BeginInvoke(() => ChooseSkyboxImagesCommand.Execute(null));
            else
                SelectSkybox(value);
        }
    }

    public bool SkyboxSelected => SelectedSkybox != NoSkybox;

    public bool SkyboxIsCustom => SelectedSkybox == SkyboxImageConverter.CustomPackName;

    public int SkyboxPreviewVersion { get; private set; }

    private void SelectSkybox(string name)
    {
        App.Settings.Prop.SkyBoxDataSending = name != NoSkybox;
        if (name != NoSkybox)
            App.Settings.Prop.SkyboxName = name;
        App.Settings.SaveDeferred();
        NotifySkyboxChanged();
    }

    private void NotifySkyboxChanged()
    {
        OnPropertyChanged(nameof(SelectedSkybox));
        OnPropertyChanged(nameof(SkyboxSelected));
        OnPropertyChanged(nameof(SkyboxIsCustom));
    }

    private async Task LoadSkyboxesAsync()
    {
        const string LOG_IDENT = "ModsViewModel::LoadSkyboxes";

        ShowSkyboxes(await Task.Run(SkyboxCatalog.SavedNames));
        try
        {
            ShowSkyboxes(await SkyboxCatalog.RefreshAsync(CancellationToken.None));
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The skybox list could not be refreshed: " + ex.Message);
        }
    }

    private void ShowSkyboxes(IReadOnlyList<string> packs)
    {
        string saved = App.Settings.Prop.SkyboxName;
        string[] names =
        [
            NoSkybox,
            ClassicSkybox,
            .. packs
                .Append(saved)
                .Where(name => SkyboxCatalog.IsSafeName(name) && name != ClassicSkybox && name != SkyboxImageConverter.CustomPackName)
                .Distinct()
                .Order(StringComparer.CurrentCultureIgnoreCase),
            SkyboxImageConverter.CustomPackName,
        ];
        if (names.SequenceEqual(Skyboxes.Select(option => option.Value)))
            return;
        Skyboxes = [.. names.Select(name => new ChoiceOption<string>(name, () => SkyboxLabel(name)))];
        OnPropertyChanged(nameof(Skyboxes));
        NotifySkyboxChanged();
    }

    private static string SkyboxLabel(string name) =>
        name switch
        {
            NoSkybox => Strings.Ui_RiShade_Linux_Sky_Off,
            ClassicSkybox => Strings.Ui_Mods_Skybox_Classic,
            SkyboxImageConverter.CustomPackName => Strings.Ui_Mods_CustomSkybox,
            _ => name,
        };

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (ChoiceOption<MusicDuckingMode> option in MusicDuckingModes)
            option.Refresh();
        foreach (ChoiceOption<string> option in Skyboxes)
            option.Refresh();
    }

    private async Task ChooseSkyboxImagesAsync()
    {
        const string LOG_IDENT = "ModsViewModel::ChooseSkyboxImages";

        try
        {
            string[] files = PickSkyboxImages();
            if (files.Length == 0)
                return;
            if (SkyboxImageConverter.MatchFaces(files) is not { } faces)
            {
                Frontend.ShowMessageBox(Strings.Ui_Mods_Skybox_PickHelp, MessageBoxImage.Information);
                return;
            }
            await SkyboxImageConverter.ImportAsync(faces, CancellationToken.None);
            SkyboxPreviewVersion++;
            OnPropertyChanged(nameof(SkyboxPreviewVersion));
            SelectSkybox(SkyboxImageConverter.CustomPackName);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(string.Format(Strings.Ui_Mods_Skybox_SaveFailed, ex.Message), MessageBoxImage.Hand);
        }
        finally
        {
            NotifySkyboxChanged();
        }
    }

    private static string[] PickSkyboxImages()
    {
        const string LOG_IDENT = "ModsViewModel::PickSkyboxImages";

        try
        {
            Microsoft.Win32.OpenFileDialog dialog = new()
            {
                Title = Strings.Ui_Mods_Skybox_ChooseImage,
                CheckFileExists = true,
                Multiselect = true,
                Filter = SkyboxImageFilter,
            };
            return dialog.ShowDialog() == true ? dialog.FileNames : [];
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(Strings.Ui_Mods_Skybox_PickerFailed, MessageBoxImage.Hand);
            return [];
        }
    }
}
