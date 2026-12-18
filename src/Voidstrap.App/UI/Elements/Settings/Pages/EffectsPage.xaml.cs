using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Models;
using Voidstrap.Resources;
using Voidstrap.UI.Effects;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class EffectsPage : UiPage
{
    private sealed record PresetItem(EffectPreset? Preset, string Name);

    private sealed record KindItem(EffectKind Kind, string Name);

    private readonly DispatcherTimer _saveTimer;

    private bool _loading;

    public EffectsPage()
    {
        InitializeComponent();
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
    }

    private EffectPreset? Selected => (PresetList.SelectedItem as PresetItem)?.Preset;

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _saveTimer.Tick += SaveTimer_Tick;
        _loading = true;
        PhysicsToggle.IsChecked = AmbientEffects.Physics;
        KindBox.ItemsSource = Enum.GetValues<EffectKind>().Select(kind => new KindItem(kind, AmbientEffects.KindName(kind))).ToList();
        _loading = false;
        Preview.Physics = AmbientEffects.Physics;
        RebuildList(AmbientEffects.Active);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        FlushSave();
        _saveTimer.Tick -= SaveTimer_Tick;
        Preview.SetActive(false);
    }

    private void RebuildList(EffectPreset? select)
    {
        List<PresetItem> items = [new PresetItem(null, Strings.Ui_Misc_None)];
        items.AddRange(AmbientEffects.All.Select(preset => new PresetItem(preset, AmbientEffects.DisplayName(preset))));
        _loading = true;
        PresetList.ItemsSource = items;
        PresetList.SelectedItem = items.FirstOrDefault(item => ReferenceEquals(item.Preset, select)) ?? items[0];
        _loading = false;
        ShowSelected();
    }

    private void ShowSelected()
    {
        EffectPreset? preset = Selected;
        bool custom = preset != null && !AmbientEffects.IsBuiltin(preset);
        DuplicateButton.IsEnabled = preset != null;
        DeleteButton.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        EditorPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom)
        {
            _loading = true;
            NameBox.Text = preset!.Name;
            KindBox.SelectedItem = ((IEnumerable<KindItem>)KindBox.ItemsSource).First(item => item.Kind == preset.Kind);
            DensitySlider.Value = preset.Density;
            SpeedSlider.Value = preset.Speed;
            SizeSlider.Value = preset.Size;
            OpacitySlider.Value = preset.Opacity;
            ColorBox.Text = preset.Color;
            _loading = false;
        }
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        Preview.Apply(Selected);
        Preview.SetActive(Selected != null);
    }

    private void PresetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;
        FlushSave();
        AmbientEffects.Select(Selected);
        ShowSelected();
    }

    private void PhysicsToggle_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = PhysicsToggle.IsChecked == true;
        Preview.Physics = enabled;
        AmbientEffects.SetPhysics(enabled);
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not EffectPreset source)
            return;
        FlushSave();
        RebuildList(AmbientEffects.CreateCustom(source));
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not EffectPreset preset)
            return;
        _saveTimer.Stop();
        AmbientEffects.Delete(preset);
        RebuildList(AmbientEffects.Active);
    }

    private void Edited()
    {
        if (_loading || Selected is not EffectPreset preset || AmbientEffects.IsBuiltin(preset))
            return;
        preset.Name = NameBox.Text.Trim();
        if (KindBox.SelectedItem is KindItem kind)
            preset.Kind = kind.Kind;
        preset.Density = DensitySlider.Value;
        preset.Speed = SpeedSlider.Value;
        preset.Size = SizeSlider.Value;
        preset.Opacity = OpacitySlider.Value;
        string color = ColorBox.Text.Trim();
        preset.Color = color.Length == 0 || IsColor(color) ? color : preset.Color;
        UpdatePreview();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private static bool IsColor(string text)
    {
        try
        {
            return ColorConverter.ConvertFromString(text) is Color;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private void SaveTimer_Tick(object? sender, EventArgs e) => FlushSave();

    private void FlushSave()
    {
        if (!_saveTimer.IsEnabled)
            return;
        _saveTimer.Stop();
        AmbientEffects.Save();
        if (PresetList.SelectedItem is PresetItem { Preset: EffectPreset preset } item && item.Name != AmbientEffects.DisplayName(preset))
            RebuildList(preset);
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e) => Edited();

    private void KindBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => Edited();

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Edited();

    private void ColorBox_TextChanged(object sender, TextChangedEventArgs e) => Edited();

    private void ColorDefault_Click(object sender, RoutedEventArgs e) => ColorBox.Text = "";
}
