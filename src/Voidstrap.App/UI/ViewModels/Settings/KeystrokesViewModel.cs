using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.Elements.Editor;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class KeystrokesViewModel : NotifyPropertyChangedViewModel
{
    private const string CustomPosition = "custom";

    private static readonly ChoiceOption<string>[] AnchorPositions =
    [
        new("0,0", static () => Strings.Ui_SessionNotify_TopLeft),
        new("50,0", static () => Strings.Ui_SessionNotify_Top),
        new("100,0", static () => Strings.Ui_SessionNotify_TopRight),
        new("0,50", static () => Strings.Ui_Mods_Left),
        new("50,50", static () => Strings.Ui_OverlayStudio_CenterPanel),
        new("100,50", static () => Strings.Ui_Mods_Right),
        new("0,100", static () => Strings.Ui_SessionNotify_BottomLeft),
        new("50,100", static () => Strings.Ui_SessionNotify_Bottom),
        new("100,100", static () => Strings.Ui_SessionNotify_BottomRight),
    ];

    private static readonly ChoiceOption<KeystrokesRgbMode>[] RgbModeOptions =
    [
        new(KeystrokesRgbMode.Off, static () => Strings.Ui_Sound_Equalizer_Off),
        new(KeystrokesRgbMode.Cycle, static () => Strings.Ui_Keystrokes_RgbCycle),
        new(KeystrokesRgbMode.Wave, static () => Strings.Ui_Keystrokes_RgbWave),
    ];

    private static readonly ChoiceOption<string> CustomPositionOption = new(CustomPosition, static () => Strings.Common_Custom);

    private KeystrokesLook _themeLook = new();
    private string _themeName = string.Empty;

    public KeystrokesViewModel()
    {
        ResetLookCommand = new RelayCommand(ResetLook);
        ResetStatisticsCommand = new RelayCommand(ResetStatistics);
        GrantMacInputCommand = new AsyncRelayCommand(GrantMacInputAsync);
        NewThemeCommand = new RelayCommand(NewTheme);
        EditThemeCommand = new RelayCommand(EditTheme);
        RenameThemeCommand = new RelayCommand(RenameTheme);
        DeleteThemeCommand = new RelayCommand(DeleteTheme);
        ExportThemeCommand = new RelayCommand(ExportTheme);
        OpenThemeFolderCommand = new RelayCommand(() => Utilities.ShellExecute(KeystrokeThemeManager.GetThemeFolder(SelectedTheme)));
        ChooseKeyboardWavCommand = new RelayCommand(() => ChooseWav(Strings.Ui_Keystrokes_KeyboardCustomWav, path => KeyboardWav = path));
        ClearKeyboardWavCommand = new RelayCommand(() => KeyboardWav = string.Empty);
        ChooseMouseWavCommand = new RelayCommand(() => ChooseWav(Strings.Ui_Keystrokes_MouseCustomWav, path => MouseWav = path));
        ClearMouseWavCommand = new RelayCommand(() => MouseWav = string.Empty);
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        ReadTheme();
    }

    private static AppSettings Settings => App.Settings.Prop;

    private static OverlayLayoutSettings Layout => Settings.OverlayLayout ??= new();

    public ICommand ResetLookCommand { get; }

    public ICommand ResetStatisticsCommand { get; }

    public ICommand GrantMacInputCommand { get; }

    public ICommand NewThemeCommand { get; }

    public ICommand EditThemeCommand { get; }

    public ICommand RenameThemeCommand { get; }

    public ICommand DeleteThemeCommand { get; }

    public ICommand ExportThemeCommand { get; }

    public ICommand OpenThemeFolderCommand { get; }

    public ICommand ChooseKeyboardWavCommand { get; }

    public ICommand ClearKeyboardWavCommand { get; }

    public ICommand ChooseMouseWavCommand { get; }

    public ICommand ClearMouseWavCommand { get; }

    public bool LinuxInputNotice => KeystrokeInputService.LinuxNeedsInputAccess;

    public bool MacInputNotice => KeystrokeInputService.MacNeedsInputAccess;

    public bool OverlayEnabled
    {
        get => Settings.KeystrokesOverlayEnabled;
        set => Set(OverlayEnabled, value, static enabled => Settings.KeystrokesOverlayEnabled = enabled);
    }

    public ObservableCollection<string> Themes { get; } = [];

    public string SelectedTheme
    {
        get => Themes.FirstOrDefault(static name => name.Equals(Settings.KeystrokesThemeName, StringComparison.OrdinalIgnoreCase)) ?? KeystrokeThemeManager.DefaultThemeName;
        set
        {
            if (string.IsNullOrEmpty(value) || value.Equals(SelectedTheme, StringComparison.OrdinalIgnoreCase))
                return;
            KeystrokeThemeManager.ActivateTheme(value);
            ReadTheme();
        }
    }

    public bool ThemeIsCustom => KeystrokeThemeManager.IsCustom(SelectedTheme);

    public bool ThemeHasStatistics => KeystrokeThemeLook.HasStatistics(KeystrokeThemeManager.ActiveTheme.GetXml());

    public string ThemeName
    {
        get => _themeName;
        set => SetProperty(ref _themeName, value);
    }

    public double Size
    {
        get => Math.Round(Layout.SafeKeystrokesScale * 100);
        set => Set(Size, Math.Round(value), static size => Layout.KeystrokesScale = size / 100);
    }

    public double Opacity
    {
        get => Math.Round(Layout.SafeKeystrokesOpacity * 100);
        set => Set(Opacity, Math.Round(value), static opacity => Layout.KeystrokesOpacity = opacity / 100);
    }

    public IReadOnlyList<ChoiceOption<string>> Positions =>
        Position == CustomPosition ? [.. AnchorPositions, CustomPositionOption] : AnchorPositions;

    public string Position
    {
        get
        {
            string current = string.Create(CultureInfo.InvariantCulture, $"{Layout.SafeKeystrokesHorizontal:0.##},{Layout.SafeKeystrokesVertical:0.##}");
            return AnchorPositions.Any(option => option.Value == current) ? current : CustomPosition;
        }
        set
        {
            if (value is null or CustomPosition || value == Position)
                return;
            string[] parts = value.Split(',');
            Layout.KeystrokesHorizontal = double.Parse(parts[0], CultureInfo.InvariantCulture);
            Layout.KeystrokesVertical = double.Parse(parts[1], CultureInfo.InvariantCulture);
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(Positions));
            OnPropertyChanged();
        }
    }

    public string? KeyColor
    {
        get => Look.KeyColor ?? _themeLook.KeyColor;
        set => ChangeLook(Look with { KeyColor = value });
    }

    public string? PressedColor
    {
        get => Look.PressedColor ?? _themeLook.PressedColor;
        set => ChangeLook(Look with { PressedColor = value });
    }

    public string? TextColor
    {
        get => Look.TextColor ?? _themeLook.TextColor;
        set => ChangeLook(Look with { TextColor = value });
    }

    public string? PressedTextColor
    {
        get => Look.PressedTextColor ?? _themeLook.PressedTextColor;
        set => ChangeLook(Look with { PressedTextColor = value });
    }

    public string? BorderColor
    {
        get => Look.BorderColor ?? _themeLook.BorderColor;
        set => ChangeLook(Look with { BorderColor = value });
    }

    public double CornerRadius
    {
        get => Math.Min(Look.CornerRadius ?? _themeLook.CornerRadius ?? 0, KeystrokeThemeLook.MaxCornerRadius);
        set
        {
            if (Math.Round(value) != CornerRadius)
                ChangeLook(Look with { CornerRadius = Math.Round(value) });
        }
    }

    public bool LookChanged => Look != new KeystrokesLook();

    public IReadOnlyList<ChoiceOption<KeystrokesRgbMode>> RgbModes => RgbModeOptions;

    public KeystrokesRgbMode RgbMode
    {
        get => Settings.KeystrokesRgbMode;
        set
        {
            if (Set(RgbMode, value, static mode => Settings.KeystrokesRgbMode = mode))
                OnPropertyChanged(nameof(RgbEnabled));
        }
    }

    public bool RgbEnabled => RgbMode != KeystrokesRgbMode.Off;

    public double RgbSpeed
    {
        get => KeystrokeRgbEffect.SafeSpeed(Settings.KeystrokesRgbSpeed);
        set => Set(RgbSpeed, Math.Round(value), static speed => Settings.KeystrokesRgbSpeed = speed);
    }

    public bool RgbKeys
    {
        get => Settings.KeystrokesRgbKeys;
        set => Set(RgbKeys, value, static color => Settings.KeystrokesRgbKeys = color);
    }

    public bool RgbText
    {
        get => Settings.KeystrokesRgbText;
        set => Set(RgbText, value, static color => Settings.KeystrokesRgbText = color);
    }

    public bool RgbBorder
    {
        get => Settings.KeystrokesRgbBorder;
        set => Set(RgbBorder, value, static color => Settings.KeystrokesRgbBorder = color);
    }

    public bool RgbPressed
    {
        get => Settings.KeystrokesRgbPressed;
        set => Set(RgbPressed, value, static color => Settings.KeystrokesRgbPressed = color);
    }

    public bool ShowKeys
    {
        get => Settings.KeystrokesShowKeys;
        set => Set(ShowKeys, value, static show => Settings.KeystrokesShowKeys = show);
    }

    public bool ShowMouseButtons
    {
        get => Settings.KeystrokesShowMouseButtons;
        set => Set(ShowMouseButtons, value, static show => Settings.KeystrokesShowMouseButtons = show);
    }

    public bool ShowSpaceAndShift
    {
        get => Settings.KeystrokesShowSpaceAndShift;
        set => Set(ShowSpaceAndShift, value, static show => Settings.KeystrokesShowSpaceAndShift = show);
    }

    public bool ShowCps
    {
        get => Settings.KeystrokesShowCps;
        set => Set(ShowCps, value, static show => Settings.KeystrokesShowCps = show);
    }

    public IReadOnlyList<ChoiceOption<string>> KeyboardPacks { get; } = PackOptions(KeystrokeSoundPacks.Keyboard);

    public IReadOnlyList<ChoiceOption<string>> MousePacks { get; } = PackOptions(KeystrokeSoundPacks.Mouse);

    public bool KeyboardSound
    {
        get => Settings.KeystrokesKeyboardSound;
        set
        {
            Set(KeyboardSound, value, static enabled => Settings.KeystrokesKeyboardSound = enabled);
            OnPropertyChanged(nameof(KeyboardPackIsCustom));
        }
    }

    public string KeyboardPack
    {
        get => KnownPack(KeystrokeSoundPacks.Keyboard, Settings.KeystrokesKeyboardSoundPack);
        set
        {
            if (value == null || !Set(KeyboardPack, value, static pack => Settings.KeystrokesKeyboardSoundPack = pack))
                return;
            OnPropertyChanged(nameof(KeyboardPackIsCustom));
            KeystrokeAudioService.PlaySample(mouse: false);
        }
    }

    public bool KeyboardPackIsCustom => KeyboardSound && KeyboardPack == KeystrokeSoundPacks.Custom;

    public string KeyboardWavName => WavName(KeyboardWav);

    public double KeyboardVolume
    {
        get => Math.Round(Settings.KeystrokesKeyboardVolume * 100);
        set => Set(KeyboardVolume, Math.Round(value), static volume => Settings.KeystrokesKeyboardVolume = volume / 100);
    }

    public bool MouseSound
    {
        get => Settings.KeystrokesMouseSound;
        set
        {
            Set(MouseSound, value, static enabled => Settings.KeystrokesMouseSound = enabled);
            OnPropertyChanged(nameof(MousePackIsCustom));
        }
    }

    public string MousePack
    {
        get => KnownPack(KeystrokeSoundPacks.Mouse, Settings.KeystrokesMouseSoundPack);
        set
        {
            if (value == null || !Set(MousePack, value, static pack => Settings.KeystrokesMouseSoundPack = pack))
                return;
            OnPropertyChanged(nameof(MousePackIsCustom));
            KeystrokeAudioService.PlaySample(mouse: true);
        }
    }

    public bool MousePackIsCustom => MouseSound && MousePack == KeystrokeSoundPacks.Custom;

    public string MouseWavName => WavName(MouseWav);

    public double MouseVolume
    {
        get => Math.Round(Settings.KeystrokesMouseVolume * 100);
        set => Set(MouseVolume, Math.Round(value), static volume => Settings.KeystrokesMouseVolume = volume / 100);
    }

    private static KeystrokesLook Look => KeystrokeThemeLook.For(KeystrokeThemeManager.ActiveTheme.Name);

    private string KeyboardWav
    {
        get => Settings.KeystrokesKeyboardCustomWav ?? string.Empty;
        set
        {
            if (Set(KeyboardWav, value, static path => Settings.KeystrokesKeyboardCustomWav = path))
                OnPropertyChanged(nameof(KeyboardWavName));
        }
    }

    private string MouseWav
    {
        get => Settings.KeystrokesMouseCustomWav ?? string.Empty;
        set
        {
            if (Set(MouseWav, value, static path => Settings.KeystrokesMouseCustomWav = path))
                OnPropertyChanged(nameof(MouseWavName));
        }
    }

    public void Refresh()
    {
        ReadTheme();
        OnPropertyChanged(string.Empty);
    }

    public void RefreshMacInputNotice() => OnPropertyChanged(nameof(MacInputNotice));

    private bool Set<T>(T current, T value, Action<T> store, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
            return false;
        store(value);
        App.Settings.SaveDeferred();
        OnPropertyChanged(name);
        return true;
    }

    private void ReadTheme()
    {
        IReadOnlyList<string> names = KeystrokeThemeManager.GetAllThemeNames();
        if (!Themes.SequenceEqual(names))
        {
            foreach (string removed in Themes.Except(names).ToArray())
                Themes.Remove(removed);
            for (int i = 0; i < names.Count; i++)
            {
                if (i >= Themes.Count || Themes[i] != names[i])
                    Themes.Insert(i, names[i]);
            }
        }
        _themeLook = KeystrokeThemeLook.Read(KeystrokeThemeManager.ActiveTheme.GetXml());
        ThemeName = SelectedTheme;
        OnPropertyChanged(nameof(SelectedTheme));
        OnPropertyChanged(nameof(ThemeIsCustom));
        OnPropertyChanged(nameof(ThemeHasStatistics));
        RaiseLook();
    }

    private void ChangeLook(KeystrokesLook look)
    {
        if (look == Look)
            return;
        KeystrokeThemeLook.Store(KeystrokeThemeManager.ActiveTheme.Name, look);
        RaiseLook();
    }

    private void ResetLook() => ChangeLook(new());

    private void ResetStatistics() =>
        Set(Settings.KeystrokesStatisticsReset, Settings.KeystrokesStatisticsReset + 1, static count => Settings.KeystrokesStatisticsReset = count);

    private void RaiseLook()
    {
        OnPropertyChanged(nameof(KeyColor));
        OnPropertyChanged(nameof(PressedColor));
        OnPropertyChanged(nameof(TextColor));
        OnPropertyChanged(nameof(PressedTextColor));
        OnPropertyChanged(nameof(BorderColor));
        OnPropertyChanged(nameof(CornerRadius));
        OnPropertyChanged(nameof(LookChanged));
    }

    private async Task GrantMacInputAsync()
    {
        await KeystrokeInputService.GrantMacInputAccessAsync();
        RefreshMacInputNotice();
    }

    private void NewTheme()
    {
        AddKeystrokeThemeDialog dialog = new();
        dialog.ShowOwnedDialog();
        if (!dialog.Created)
            return;
        KeystrokeThemeManager.ActivateTheme(dialog.ThemeName);
        ReadTheme();
        if (dialog.OpenEditor)
            EditTheme();
    }

    private void EditTheme()
    {
        new KeystrokeThemeEditorWindow(SelectedTheme).ShowOwnedDialog();
        ReadTheme();
    }

    private void RenameTheme()
    {
        string name = ThemeName.Trim();
        if (name == SelectedTheme)
            return;
        if (!KeystrokeThemeManager.RenameCustomTheme(SelectedTheme, name))
            Frontend.ShowMessageBox(Strings.Ui_Keystrokes_RenameError, MessageBoxImage.Hand);
        ReadTheme();
    }

    private void DeleteTheme()
    {
        string prompt = string.Format(Strings.Ui_Keystrokes_DeleteConfirm, SelectedTheme);
        if (Frontend.ShowMessageBox(prompt, MessageBoxImage.Question, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        KeystrokeThemeManager.DeleteCustomTheme(SelectedTheme);
        ReadTheme();
    }

    private void ExportTheme()
    {
        Microsoft.Win32.SaveFileDialog dialog = new()
        {
            FileName = SelectedTheme + ".zip",
            Filter = "Zip archive (*.zip)|*.zip|XML theme (*.xml)|*.xml",
        };
        if (dialog.ShowDialog() != true)
            return;
        if (KeystrokeThemeManager.ExportCustomTheme(SelectedTheme, dialog.FileName))
            Utilities.ShellExecute(Path.GetDirectoryName(dialog.FileName)!);
        else
            Frontend.ShowMessageBox(string.Format(Strings.Ui_ModGen_ExportFailed, SelectedTheme), MessageBoxImage.Hand);
    }

    private static void ChooseWav(string title, Action<string> store)
    {
        Microsoft.Win32.OpenFileDialog dialog = new() { Title = title, Filter = "Wave audio (*.wav)|*.wav" };
        if (dialog.ShowDialog() == true)
            store(dialog.FileName);
    }

    private static string WavName(string path) => path.Length == 0 ? Strings.Ui_Keystrokes_NoFileSelected : Path.GetFileName(path);

    private static string KnownPack(IReadOnlyList<string> packs, string? name) =>
        packs.FirstOrDefault(pack => pack.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? packs[0];

    private static ChoiceOption<string>[] PackOptions(IReadOnlyList<string> packs) =>
        packs.Select(static pack => new ChoiceOption<string>(pack, pack == KeystrokeSoundPacks.Custom ? static () => Strings.Common_Custom : () => pack)).ToArray();

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (ChoiceOption<string> option in AnchorPositions.Append(CustomPositionOption).Concat(KeyboardPacks).Concat(MousePacks))
            option.Refresh();
        foreach (ChoiceOption<KeystrokesRgbMode> option in RgbModeOptions)
            option.Refresh();
        OnPropertyChanged(string.Empty);
    }
}
