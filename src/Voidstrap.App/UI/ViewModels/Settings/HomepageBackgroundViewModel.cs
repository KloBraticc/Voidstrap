using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.MacOS;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class HomepageBackgroundViewModel : NotifyPropertyChangedViewModel
{
    private const string LOG_IDENT = "HomepageBackgroundViewModel";
    private const double PresetAngle = 45;
    private const string ImageFiles =
        "*.png;*.apng;*.jpg;*.jpeg;*.jpe;*.jfif;*.bmp;*.dib;*.gif;*.webp;*.tif;*.tiff;*.ico;*.tga;*.qoi;*.pbm;*.pgm;*.ppm;*.pnm;*.heic;*.heif;*.avif";
    private const string WindowsImageFiles = ImageFiles + ";*.wdp;*.jxr;*.hdp";
    private const string MacVideoFiles = "*.mp4;*.m4v;*.mov";
    private static readonly string[] Modes = ["Solid", "Gradient", "Media"];

    public sealed record GradientPreset(string First, string Second)
    {
        public Brush Preview { get; } = CreateGradient(First, Second, PresetAngle);

        public string Label => First + ", " + Second;
    }

    public HomepageBackgroundViewModel()
    {
        PickFirstColorCommand = new RelayCommand(() => FirstColor = PickColor(FirstColor));
        PickSecondColorCommand = new RelayCommand(() => SecondColor = PickColor(SecondColor));
        ApplyPresetCommand = new RelayCommand<GradientPreset>(ApplyPreset);
        ChooseMediaCommand = new RelayCommand(ChooseMedia);
        RemoveMediaCommand = new RelayCommand(() => SetMedia(""));
    }

    private static AppSettings Settings => App.Settings.Prop;

    public ICommand PickFirstColorCommand { get; }

    public ICommand PickSecondColorCommand { get; }

    public ICommand ApplyPresetCommand { get; }

    public ICommand ChooseMediaCommand { get; }

    public ICommand RemoveMediaCommand { get; }

    public IReadOnlyList<GradientPreset> Presets { get; } =
    [
        new("#0F2027", "#2C7DA0"),
        new("#1A1034", "#7B2FF7"),
        new("#3A1C71", "#FFAF7B"),
        new("#42275A", "#C06C84"),
        new("#0B3D2E", "#38B27B"),
        new("#1F1C2C", "#928DAB"),
    ];

    public bool IsExpanded { get; set; }

    public bool Enabled
    {
        get => Settings.HomepageBackgroundOverlayEnabled;
        set
        {
            if (Settings.HomepageBackgroundOverlayEnabled == value)
                return;
            Settings.HomepageBackgroundOverlayEnabled = value;
            IsExpanded = value;
            Save(true);
            if (value && Voidstrap.Utility.Platform.IsMacOS && !MacOSWindowCapture.HasPermission)
                RequestScreenRecording();
        }
    }

    public int Mode
    {
        get => Array.IndexOf(Modes, OverlaySettings.HomepageBackgroundMode);
        set
        {
            if (value < 0 || value == Mode)
                return;
            Settings.HomepageBackgroundOverlayMode = Modes[value];
            Save(true);
        }
    }

    public bool IsSolid => Mode == 0;

    public bool IsGradient => Mode == 1;

    public bool IsMedia => Mode == 2;

    public string FirstColor
    {
        get => ToHex(HomepageBackgroundSettings.ParseColor(Settings.HomepageBackgroundOverlayColor, HomepageBackgroundSettings.DefaultFirst));
        set
        {
            Settings.HomepageBackgroundOverlayColor = value;
            Save(false);
        }
    }

    public string SecondColor
    {
        get => ToHex(HomepageBackgroundSettings.ParseColor(Settings.HomepageBackgroundOverlayGradientColor, HomepageBackgroundSettings.DefaultSecond));
        set
        {
            Settings.HomepageBackgroundOverlayGradientColor = value;
            Save(false);
        }
    }

    public double Angle
    {
        get => Math.Clamp(Settings.HomepageBackgroundOverlayGradientAngle, 0, 360);
        set
        {
            double angle = Math.Clamp(Math.Round(value), 0, 360);
            if (angle == Angle)
                return;
            Settings.HomepageBackgroundOverlayGradientAngle = angle;
            Save(false);
        }
    }

    public string AngleText => $"{Angle:0}°";

    public string MediaPath => IsMedia ? Settings.HomepageBackgroundOverlayMediaPath ?? "" : "";

    public bool HasMedia => MediaPath.Length > 0;

    public string MediaName => HasMedia ? Path.GetFileName(MediaPath) : Strings.Ui_Keystrokes_NoFileSelected;

    public Brush Preview =>
        Mode switch
        {
            0 => CreateGradient(FirstColor, FirstColor, 0),
            1 => CreateGradient(FirstColor, SecondColor, Angle),
            _ => CreateGradient(ToHex(HomepageBackgroundSettings.DefaultFirst), ToHex(HomepageBackgroundSettings.DefaultFirst), 0),
        };

    private static string ToHex(uint color) => "#" + color.ToString("X6", CultureInfo.InvariantCulture);

    private static Color ToColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static LinearGradientBrush CreateGradient(string first, string second, double angle)
    {
        double x = Math.Cos(angle * Math.PI / 180);
        double y = Math.Sin(angle * Math.PI / 180);
        double reach = (Math.Abs(x) + Math.Abs(y)) / 2;
        LinearGradientBrush brush = new(ToColor(first), ToColor(second), new Point(0.5 - x * reach, 0.5 - y * reach), new Point(0.5 + x * reach, 0.5 + y * reach));
        brush.Freeze();
        return brush;
    }

    private static string PickColor(string current)
    {
        RinColorPickerDialog dialog = new(ToColor(current));
        Color color = dialog.ShowOwnedDialog() == true ? dialog.SelectedColor : ToColor(current);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private void ApplyPreset(GradientPreset? preset)
    {
        if (preset == null)
            return;
        Settings.HomepageBackgroundOverlayColor = preset.First;
        Settings.HomepageBackgroundOverlayGradientColor = preset.Second;
        Save(false);
    }

    private void ChooseMedia()
    {
        string images = Voidstrap.Utility.Platform.IsWindows ? WindowsImageFiles : ImageFiles;
        string videos = Voidstrap.Utility.Platform.IsMacOS ? MacVideoFiles : string.Join(';', OverlaySettings.HomepageVideoExtensions.Select(extension => "*" + extension));
        Microsoft.Win32.OpenFileDialog dialog = new()
        {
            Title = Strings.Ui_ChooseHomepageBackground,
            Filter =
                $"{Strings.HomepageMedia_Picker_ImagesAndVideos}|{images};{videos}|{Strings.HomepageMedia_Picker_Images}|{images}|{Strings.HomepageMedia_Picker_Videos}|{videos}|{Strings.Menu_AllFiles}|*.*",
        };
        if (dialog.ShowDialog() == true)
            SetMedia(Path.GetFullPath(dialog.FileName));
    }

    private void SetMedia(string path)
    {
        Settings.HomepageBackgroundOverlayMediaPath = path;
        Settings.HomepageBackgroundOverlayMode = "Media";
        Save(true);
    }

    private void Save(bool restart)
    {
        App.Settings.SaveDeferred();
        OnPropertyChanged(string.Empty);
        if (restart)
            OverlayHub.Refresh();
    }

    private static void RequestScreenRecording()
    {
        if (!MacOSWindowCapture.RequestPermission())
            SettingChangeNotifier.Try(LOG_IDENT, "Screen Recording settings could not be opened.", MacOSWindowCapture.OpenSettings);
        Frontend.ShowMessageBox(Strings.Ui_Mods_HomepageScreenRecording, MessageBoxImage.Information);
    }
}
