using Voidstrap.Models;
using Voidstrap.Resources;

namespace Voidstrap.UI.Effects;

public static class AmbientEffects
{
    public static readonly IReadOnlyList<EffectPreset> Builtins =
    [
        new EffectPreset { Id = "snow", Kind = EffectKind.Snow },
        new EffectPreset { Id = "rain", Kind = EffectKind.Rain, Density = 1.4 },
        new EffectPreset { Id = "stars", Kind = EffectKind.Stars, Density = 1.6 },
        new EffectPreset { Id = "fireflies", Kind = EffectKind.Fireflies, Density = 0.6 },
        new EffectPreset { Id = "petals", Kind = EffectKind.Petals, Density = 0.7 },
        new EffectPreset { Id = "bubbles", Kind = EffectKind.Bubbles, Density = 0.6 },
        new EffectPreset { Id = "embers", Kind = EffectKind.Embers, Density = 0.8 },
        new EffectPreset { Id = "confetti", Kind = EffectKind.Confetti, Density = 0.8 },
    ];

    public static event EventHandler? Changed;

    public static IEnumerable<EffectPreset> All => Builtins.Concat(App.Settings.Prop.CustomEffectPresets);

    public static EffectPreset? Active => Find(App.Settings.Prop.EffectPresetId);

    public static bool Physics => App.Settings.Prop.EffectPhysics;

    public static bool Behind => App.Settings.Prop.EffectBehind;

    public static bool IsBuiltin(EffectPreset preset) => Builtins.Contains(preset);

    public static EffectPreset? Find(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        return All.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.Ordinal));
    }

    public static string DisplayName(EffectPreset preset) => preset.Name.Length > 0 ? preset.Name : KindName(preset.Kind);

    public static string KindName(EffectKind kind) =>
        kind switch
        {
            EffectKind.Snow => Strings.Ui_Appearance_Snow,
            EffectKind.Rain => Strings.Ui_RiShade_Linux_Sky_Rain,
            EffectKind.Stars => Strings.Ui_Effects_Kind_Stars,
            EffectKind.Fireflies => Strings.Ui_Effects_Kind_Fireflies,
            EffectKind.Petals => Strings.Ui_Effects_Kind_Petals,
            EffectKind.Bubbles => Strings.Ui_Effects_Kind_Bubbles,
            EffectKind.Embers => Strings.Ui_Effects_Kind_Embers,
            _ => Strings.Ui_Effects_Kind_Confetti,
        };

    public static void Select(EffectPreset? preset)
    {
        App.Settings.Prop.EffectPresetId = preset?.Id ?? "";
        Save();
    }

    public static void SetPhysics(bool enabled)
    {
        App.Settings.Prop.EffectPhysics = enabled;
        Save();
    }

    public static void SetBehind(bool enabled)
    {
        App.Settings.Prop.EffectBehind = enabled;
        Save();
    }

    public static void Preview(EffectPreset preset) => Changed?.Invoke(preset, EventArgs.Empty);

    public static EffectPreset CreateCustom(EffectPreset source)
    {
        EffectPreset preset = source.Clone();
        preset.Id = "custom:" + Guid.NewGuid().ToString("N");
        preset.Name = DisplayName(source) + " 2";
        App.Settings.Prop.CustomEffectPresets.Add(preset);
        Select(preset);
        return preset;
    }

    public static void Delete(EffectPreset preset)
    {
        if (!App.Settings.Prop.CustomEffectPresets.Remove(preset))
            return;
        if (App.Settings.Prop.EffectPresetId == preset.Id)
            App.Settings.Prop.EffectPresetId = "";
        Save();
    }

    public static void Save()
    {
        App.Settings.Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void MigrateLegacySnow()
    {
        if (!App.Settings.Prop.SnowWOWSOCOOLWpfSnowbtw)
            return;
        App.Settings.Prop.SnowWOWSOCOOLWpfSnowbtw = false;
        if (App.Settings.Prop.EffectPresetId.Length == 0)
            App.Settings.Prop.EffectPresetId = "snow";
        App.Settings.Save();
    }
}
