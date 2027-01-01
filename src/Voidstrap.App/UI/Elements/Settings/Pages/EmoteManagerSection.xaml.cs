using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class EmoteManagerSection : UserControl
{
    private EmoteWheelSettings _settings = new EmoteWheelSettings();

    private bool _loading;

    private bool _initialized;

    private bool _working;

    private bool _previewRunning;

    private bool _previewPending;

    private Point? _dragStart;

    private double _dragOffsetX;

    private double _dragOffsetY;

    public EmoteManagerSection()
    {
        InitializeComponent();
    }

    private EmoteImagePlacement Target => TargetPicker.SelectedIndex == 1 ? _settings.BackgroundImage : _settings.CenterImage;

    private bool CanAdjustImage => !_working && !string.IsNullOrWhiteSpace(Target.Path);

    private async void Section_Loaded(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "EmoteManagerSection::Section_Loaded";
        if (!_initialized)
        {
            _initialized = true;
            SetWorking(true);
            try
            {
                (string? modId, EmoteWheelSettings? saved) = await Task.Run(() =>
                {
                    string? id = EmoteWheelGenerator.FindModId();
                    return (id, id == null ? null : EmoteWheelGenerator.LoadSettings(id));
                });
                _settings = saved ?? _settings;
                ShowInstalled(modId != null);
                if (saved != null && saved.GeneratedUtc != default)
                {
                    StatusText.Text = string.Format(
                        CultureInfo.CurrentCulture,
                        Strings.Ui_ModGen_LastGenerated,
                        saved.GeneratedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                    );
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The saved emote wheel could not be loaded: " + ex.Message);
            }
            finally
            {
                SetWorking(false);
            }
        }
        ShowSettings();
    }

    private void ShowInstalled(bool installed)
    {
        RemoveButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        GenerateButton.Content = installed ? Strings.Ui_ModGen_RegenerateMod : Strings.Ui_ModGen_GenerateMod;
    }

    private void ShowSettings()
    {
        bool hasCenter = !string.IsNullOrWhiteSpace(_settings.CenterImage.Path);
        bool hasBackground = !string.IsNullOrWhiteSpace(_settings.BackgroundImage.Path);
        _loading = true;
        try
        {
            if (hasCenter != hasBackground)
            {
                TargetPicker.SelectedIndex = hasBackground ? 1 : 0;
            }
            BackgroundOpacitySlider.Value = Math.Round(_settings.BackgroundOpacity * 100.0);
            WheelOpacitySlider.Value = Math.Round(_settings.WheelOpacity * 100.0);
            SizeSlider.Value = Math.Round(Target.Scale * 100.0);
            RotationSlider.Value = Math.Round(Target.Rotation);
            ImageOpacitySlider.Value = Math.Round(Target.Opacity * 100.0);
            EditorToggle.IsChecked = _settings.RecolorEditor;
            IconsToggle.IsChecked = _settings.RecolorIcons;
        }
        finally
        {
            _loading = false;
        }
        CenterImageText.Text = hasCenter ? Path.GetFileName(_settings.CenterImage.Path) : Strings.Ui_ModGen_NoImageChosen;
        BackgroundImageText.Text = hasBackground ? Path.GetFileName(_settings.BackgroundImage.Path) : Strings.Ui_ModGen_NoImageChosen;
        ClearCenterButton.Visibility = hasCenter ? Visibility.Visible : Visibility.Collapsed;
        ClearBackgroundButton.Visibility = hasBackground ? Visibility.Visible : Visibility.Collapsed;
        ImageTools.Visibility = hasCenter || hasBackground ? Visibility.Visible : Visibility.Collapsed;
        TargetRow.Visibility = hasCenter && hasBackground ? Visibility.Visible : Visibility.Collapsed;
        PreviewImage.Cursor = hasCenter || hasBackground ? Cursors.SizeAll : null;
        IconSwatch.Visibility = _settings.RecolorIcons ? Visibility.Visible : Visibility.Collapsed;
        ClearCenterEndButton.Visibility = string.IsNullOrWhiteSpace(_settings.CenterColorEnd) ? Visibility.Collapsed : Visibility.Visible;
        ClearGlowEndButton.Visibility = string.IsNullOrWhiteSpace(_settings.GlowColorEnd) ? Visibility.Collapsed : Visibility.Visible;
        foreach (Button swatch in new[] { CenterSwatch, CenterEndSwatch, LineSwatch, BackgroundSwatch, GlowSwatch, GlowEndSwatch, MarkerSwatch, IconSwatch })
        {
            swatch.Background = EmoteWheelGenerator.TryParseColor(ColorOf(swatch), out Color color) ? new SolidColorBrush(color) : Brushes.Transparent;
        }
        UpdateSliderTexts();
        SchedulePreview();
    }

    private string? ColorOf(Button swatch) =>
        swatch.Name switch
        {
            nameof(CenterSwatch) => _settings.CenterColor,
            nameof(CenterEndSwatch) => _settings.CenterColorEnd,
            nameof(LineSwatch) => _settings.LineColor,
            nameof(BackgroundSwatch) => _settings.BackgroundColor,
            nameof(GlowSwatch) => _settings.GlowColor,
            nameof(GlowEndSwatch) => _settings.GlowColorEnd,
            nameof(MarkerSwatch) => _settings.MarkerColor,
            _ => _settings.IconColor,
        };

    private void SetColor(Button swatch, string color)
    {
        switch (swatch.Name)
        {
            case nameof(CenterSwatch):
                _settings.CenterColor = color;
                break;
            case nameof(CenterEndSwatch):
                _settings.CenterColorEnd = color;
                break;
            case nameof(LineSwatch):
                _settings.LineColor = color;
                break;
            case nameof(BackgroundSwatch):
                _settings.BackgroundColor = color;
                break;
            case nameof(GlowSwatch):
                _settings.GlowColor = color;
                break;
            case nameof(GlowEndSwatch):
                _settings.GlowColorEnd = color;
                break;
            case nameof(MarkerSwatch):
                _settings.MarkerColor = color;
                break;
            default:
                _settings.IconColor = color;
                break;
        }
    }

    private void UpdateSliderTexts()
    {
        BackgroundOpacitySliderText.Text = Math.Round(BackgroundOpacitySlider.Value) + "%";
        WheelOpacitySliderText.Text = Math.Round(WheelOpacitySlider.Value) + "%";
        SizeSliderText.Text = Math.Round(SizeSlider.Value) + "%";
        RotationSliderText.Text = Math.Round(RotationSlider.Value) + "°";
        ImageOpacitySliderText.Text = Math.Round(ImageOpacitySlider.Value) + "%";
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _loading)
        {
            return;
        }
        double value = e.NewValue;
        if (ReferenceEquals(sender, SizeSlider))
        {
            Target.Scale = value / 100.0;
        }
        else if (ReferenceEquals(sender, RotationSlider))
        {
            Target.Rotation = value;
        }
        else if (ReferenceEquals(sender, ImageOpacitySlider))
        {
            Target.Opacity = value / 100.0;
        }
        else if (ReferenceEquals(sender, BackgroundOpacitySlider))
        {
            _settings.BackgroundOpacity = value / 100.0;
        }
        else
        {
            _settings.WheelOpacity = value / 100.0;
        }
        UpdateSliderTexts();
        SchedulePreview();
    }

    private void Target_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized && !_loading)
        {
            ShowSettings();
        }
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.RecolorEditor = EditorToggle.IsChecked == true;
        _settings.RecolorIcons = IconsToggle.IsChecked == true;
        ShowSettings();
    }

    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        Button swatch = (Button)sender;
        if (!EmoteWheelGenerator.TryParseColor(ColorOf(swatch), out Color initial))
        {
            initial = Colors.White;
        }
        RinColorPickerDialog dialog = new RinColorPickerDialog(initial);
        if (dialog.ShowOwnedDialog() != true)
        {
            return;
        }
        SetColor(swatch, ToHex(dialog.SelectedColor));
        ShowSettings();
    }

    private void ClearFade_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, ClearGlowEndButton))
        {
            _settings.GlowColorEnd = null;
        }
        else
        {
            _settings.CenterColorEnd = null;
        }
        ShowSettings();
    }

    private async void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new OpenFileDialog
        {
            Filter = Strings.Ui_ModGen_ImagesFilter + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        SetWorking(true);
        bool readable = await Task.Run(() => EmoteWheelGenerator.CanRead(dialog.FileName));
        SetWorking(false);
        if (!readable)
        {
            StatusText.Text = Strings.HomepageMedia_Preview_DecodeError;
            return;
        }
        StatusText.Text = Strings.Ui_ModGen_ReadyToGenerate;
        bool background = ReferenceEquals(sender, ChooseBackgroundButton);
        (background ? _settings.BackgroundImage : _settings.CenterImage).Path = dialog.FileName;
        TargetPicker.SelectedIndex = background ? 1 : 0;
        ShowSettings();
    }

    private void ClearImage_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, ClearBackgroundButton))
        {
            _settings.BackgroundImage = new EmoteImagePlacement();
        }
        else
        {
            _settings.CenterImage = new EmoteImagePlacement();
        }
        ShowSettings();
    }

    private void ResetPosition_Click(object sender, RoutedEventArgs e)
    {
        EmoteImagePlacement target = Target;
        target.OffsetX = 0;
        target.OffsetY = 0;
        target.Scale = 1.0;
        target.Rotation = 0;
        ShowSettings();
    }

    private void Preview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanAdjustImage || PreviewImage.ActualWidth <= 0)
        {
            return;
        }
        _dragStart = e.GetPosition(PreviewImage);
        _dragOffsetX = Target.OffsetX;
        _dragOffsetY = Target.OffsetY;
        PreviewImage.CaptureMouse();
        e.Handled = true;
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point start)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed || !CanAdjustImage)
        {
            _dragStart = null;
            PreviewImage.ReleaseMouseCapture();
            return;
        }
        Point now = e.GetPosition(PreviewImage);
        double side = Math.Max(1.0, Math.Min(PreviewImage.ActualWidth, PreviewImage.ActualHeight));
        Target.OffsetX = Math.Clamp(_dragOffsetX + (now.X - start.X) / side, -1.0, 1.0);
        Target.OffsetY = Math.Clamp(_dragOffsetY + (now.Y - start.Y) / side, -1.0, 1.0);
        SchedulePreview();
    }

    private void Preview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart == null)
        {
            return;
        }
        _dragStart = null;
        PreviewImage.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Preview_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!CanAdjustImage)
        {
            return;
        }
        SizeSlider.Value = Math.Clamp(SizeSlider.Value + (e.Delta > 0 ? 5 : -5), SizeSlider.Minimum, SizeSlider.Maximum);
        e.Handled = true;
    }

    private void SchedulePreview()
    {
        _previewPending = true;
        if (!_previewRunning)
        {
            _ = RenderPreviewAsync();
        }
    }

    private async Task RenderPreviewAsync()
    {
        _previewRunning = true;
        PreviewRing.Visibility = PreviewImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            while (_previewPending && IsLoaded)
            {
                _previewPending = false;
                EmoteWheelSettings settings = _settings.Clone();
                BitmapSource? preview = await Task.Run(() => EmoteWheelGenerator.RenderPreview(settings));
                PreviewImage.Source = preview;
                PreviewRing.Visibility = Visibility.Collapsed;
                PreviewNote.Visibility = preview == null ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            _previewRunning = false;
        }
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "EmoteManagerSection::Generate_Click";
        if (_working)
        {
            return;
        }
        SetWorking(true);
        bool waiting = ModGenerator.IsGenerating;
        GenerateProgress.Visibility = Visibility.Visible;
        GenerateProgress.IsIndeterminate = waiting;
        GenerateProgress.Value = 0;
        StatusText.Text = waiting ? Strings.Ui_ModGen_WaitingForOther : Strings.Ui_EmoteMgr_Restyling;
        EmoteWheelSettings settings = _settings.Clone();
        try
        {
            int written = await EmoteWheelGenerator.GenerateAsync(settings, new Progress<double>(OnProgress));
            _settings.CenterImage.Path = settings.CenterImage.Path;
            _settings.BackgroundImage.Path = settings.BackgroundImage.Path;
            StatusText.Text = string.Format(
                CultureInfo.CurrentCulture,
                Strings.Ui_EmoteMgr_Generated,
                written.ToString("N0", CultureInfo.CurrentCulture)
            );
            ShowInstalled(true);
            ShowSettings();
            RefreshMods();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Generation failed: " + ex.Message);
            StatusText.Text = string.Format(CultureInfo.CurrentCulture, Strings.Ui_ModGen_Failed, ex.Message);
        }
        finally
        {
            GenerateProgress.Visibility = Visibility.Collapsed;
            GenerateProgress.IsIndeterminate = false;
            SetWorking(false);
        }
    }

    private void OnProgress(double value)
    {
        if (!_working)
        {
            return;
        }
        GenerateProgress.IsIndeterminate = false;
        GenerateProgress.Value = value;
        StatusText.Text = Strings.Ui_EmoteMgr_Restyling;
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "EmoteManagerSection::Remove_Click";
        if (_working)
        {
            return;
        }
        SetWorking(true);
        try
        {
            await EmoteWheelGenerator.RemoveAsync();
            _settings.CenterImage = new EmoteImagePlacement();
            _settings.BackgroundImage = new EmoteImagePlacement();
            StatusText.Text = Strings.Ui_EmoteMgr_Removed;
            ShowInstalled(false);
            ShowSettings();
            RefreshMods();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The emote mod could not be removed: " + ex.Message);
            StatusText.Text = string.Format(CultureInfo.CurrentCulture, Strings.Ui_ModGen_Failed, ex.Message);
        }
        finally
        {
            SetWorking(false);
        }
    }

    private void RefreshMods()
    {
        if (DataContext is ModsViewModel mods && mods.RefreshManagedModsCommand.CanExecute(null))
        {
            mods.RefreshManagedModsCommand.Execute(null);
        }
    }

    private void SetWorking(bool working)
    {
        _working = working;
        GenerateButton.IsEnabled = !working;
        RemoveButton.IsEnabled = !working;
        ResetButton.IsEnabled = !working;
        RandomizeButton.IsEnabled = !working;
        ChooseCenterButton.IsEnabled = !working;
        ChooseBackgroundButton.IsEnabled = !working;
        ClearCenterButton.IsEnabled = !working;
        ClearBackgroundButton.IsEnabled = !working;
    }

    private void Randomize_Click(object sender, RoutedEventArgs e)
    {
        double hue = Random.Shared.NextDouble() * 360.0;
        double accent = (hue + 20.0 + Random.Shared.NextDouble() * 60.0) % 360.0;
        _settings.CenterColor = FromHsv(hue, 0.8, 0.25);
        _settings.CenterColorEnd = Random.Shared.Next(2) == 0 ? null : FromHsv(accent, 0.8, 0.35);
        _settings.LineColor = FromHsv(hue, 0.6, 1.0);
        _settings.BackgroundColor = FromHsv(hue, 0.8, 0.12);
        _settings.GlowColor = FromHsv(accent, 0.75, 1.0);
        _settings.GlowColorEnd = null;
        _settings.MarkerColor = FromHsv(accent, 0.3, 1.0);
        _settings.IconColor = _settings.LineColor;
        ShowSettings();
    }

    private static string FromHsv(double hue, double saturation, double value)
    {
        double chroma = value * saturation;
        double x = chroma * (1 - Math.Abs(hue / 60.0 % 2 - 1));
        double m = value - chroma;
        (double r, double g, double b) = (hue % 360) switch
        {
            < 60 => (chroma, x, 0.0),
            < 120 => (x, chroma, 0.0),
            < 180 => (0.0, chroma, x),
            < 240 => (0.0, x, chroma),
            < 300 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        return ToHex(
            Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255))
        );
    }

    private static string ToHex(Color color) => string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _settings = new EmoteWheelSettings();
        ShowSettings();
    }
}
