namespace Voidstrap.Integrations.Overlays;

public sealed record CrosshairPresetDefinition(string Key, Func<string> Label, CrosshairPresetData Settings);

public sealed class CrosshairPresetStore
{
    public const string SavedPrefix = "saved:";
    public const string CustomKey = "custom";
    public const int MaxNameLength = 48;

    public static CrosshairPresetStore Instance { get; } = new();

    private static readonly CrosshairPresetDefinition[] BuiltIns =
    [
        new(
            "default",
            () => Strings.Common_Default,
            new CrosshairPresetData
            {
                ShapeIndex = 0,
                FillColorHex = "#00FF00",
                OutlineColorHex = "#000000",
                Size = 20,
                LineThickness = 2,
                OutlineThickness = 1,
                Gap = 4,
                Opacity = 1.0,
            }
        ),
        new(
            "dot",
            () => Strings.Ui_OverlayStudio_ShapeDot,
            new CrosshairPresetData
            {
                ShapeIndex = 1,
                FillColorHex = "#FFFFFF",
                OutlineColorHex = "#000000",
                Size = 6,
                LineThickness = 2,
                OutlineThickness = 1,
                Gap = 0,
                Opacity = 1.0,
            }
        ),
        new(
            "circle",
            () => Strings.Ui_OverlayStudio_ShapeCircle,
            new CrosshairPresetData
            {
                ShapeIndex = 2,
                FillColorHex = "#FFFFFF",
                OutlineColorHex = "#000000",
                Size = 22,
                LineThickness = 2,
                OutlineThickness = 1,
                Gap = 0,
                Opacity = 1.0,
            }
        ),
        new(
            "competitive",
            () => Strings.Ui_OverlayStudio_PresetCompetitive,
            new CrosshairPresetData
            {
                ShapeIndex = 0,
                FillColorHex = "#FFFFFF",
                OutlineColorHex = "#000000",
                Size = 24,
                LineThickness = 3,
                OutlineThickness = 2,
                Gap = 5,
                Opacity = 1.0,
            }
        ),
    ];

    private CrosshairPresetStore() => App.Settings.ExternalChangesAdopted += OnExternalChangesAdopted;

    public event Action? SettingsChanged;

    public event Action? PresetsChanged;

    public IReadOnlyList<CrosshairPresetDefinition> BuiltInPresets => BuiltIns;

    public IReadOnlyList<CrosshairPreset> SavedPresets => App.Settings.Prop.CrosshairPresets ??= [];

    public bool Update(Func<CrosshairPresetData, CrosshairPresetData> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        CrosshairPresetData current = CrosshairPresetData.Capture(App.Settings.Prop);
        CrosshairPresetData next = change(current).Normalize();
        if (next.Matches(current) && next.ImagePath == current.ImagePath)
            return false;
        next.ApplyTo(App.Settings.Prop);
        PersistAndNotify();
        return true;
    }

    public bool SetEnabled(bool enabled)
    {
        if (App.Settings.Prop.Crosshair == enabled)
            return false;
        App.Settings.Prop.Crosshair = enabled;
        PersistAndNotify();
        return true;
    }

    public bool ApplyKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key == CustomKey)
            return false;

        return FindSettings(key) is { } settings && ApplyData(settings);
    }

    private static CrosshairPresetData? FindSettings(string key)
    {
        if (BuiltIns.FirstOrDefault(item => item.Key == key) is { } builtIn)
            return builtIn.Settings;
        if (!key.StartsWith(SavedPrefix, StringComparison.Ordinal))
            return null;
        string id = key[SavedPrefix.Length..];
        CrosshairPreset? saved = App.Settings.Prop.CrosshairPresets?.FirstOrDefault(item => item.Id == id);
        return saved == null ? null : saved.Settings ?? new CrosshairPresetData();
    }

    public string GetSelectionKey(string? preferred = null)
    {
        CrosshairPresetData current = CrosshairPresetData.Capture(App.Settings.Prop);
        if (preferred != null && FindSettings(preferred)?.Normalize().Matches(current) == true)
            return preferred;
        foreach (CrosshairPreset saved in SavedPresets.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(saved.Id) && (saved.Settings ?? new CrosshairPresetData()).Normalize().Matches(current))
                return SavedPrefix + saved.Id;
        }
        foreach (CrosshairPresetDefinition builtIn in BuiltIns)
        {
            if (builtIn.Settings.Normalize().Matches(current))
                return builtIn.Key;
        }
        return CustomKey;
    }

    public string? SaveCurrentPreset(string? rawName)
    {
        string name = (rawName ?? "").Trim();
        if (name.Length is 0 or > MaxNameLength)
            return null;
        if (
            BuiltIns.Any(item =>
                string.Equals(item.Key, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Label(), name, StringComparison.CurrentCultureIgnoreCase)
            )
        )
            return null;

        List<CrosshairPreset> presets = App.Settings.Prop.CrosshairPresets ??= [];
        CrosshairPreset? existing = presets.FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.CurrentCultureIgnoreCase)
        );
        CrosshairPresetData snapshot = CrosshairPresetData.Capture(App.Settings.Prop).Copy();
        if (existing == null)
        {
            existing = new CrosshairPreset { Name = name, Settings = snapshot };
            presets.Add(existing);
        }
        else
        {
            existing.Name = name;
            existing.Settings = snapshot;
        }
        App.Settings.SaveDeferred();
        PresetsChanged?.Invoke();
        return SavedPrefix + existing.Id;
    }

    public bool RemoveSavedPreset(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        List<CrosshairPreset> presets = App.Settings.Prop.CrosshairPresets ??= [];
        CrosshairPreset? preset = presets.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (preset == null)
            return false;
        presets.Remove(preset);
        App.Settings.SaveDeferred();
        PresetsChanged?.Invoke();
        return true;
    }

    public void NotifyExternalChange()
    {
        CrosshairPresetData.Capture(App.Settings.Prop).Normalize().ApplyTo(App.Settings.Prop);
        PersistAndNotify();
    }

    public void NotifyPresetsChanged() => PresetsChanged?.Invoke();

    private void OnExternalChangesAdopted(IReadOnlyList<string> names)
    {
        if (names.Contains(nameof(AppSettings.CrosshairPresets)))
            PresetsChanged?.Invoke();
        if (names.Contains(nameof(AppSettings.OverlayLayout)) || names.Any(static name => name.StartsWith(nameof(AppSettings.Crosshair), StringComparison.Ordinal)))
            SettingsChanged?.Invoke();
    }

    public void WriteIni()
    {
        const string LOG_IDENT = "CrosshairPresetStore::WriteIni";

        try
        {
            string directory = Paths.UserData;
            Paths.TryEnsureDirectory(directory);
            string file = Path.Combine(directory, "crosshair.ini");
            CrosshairPresetData data = CrosshairPresetData.Capture(App.Settings.Prop);
            IniFile.Write(
                file,
                new Dictionary<string, string>
                {
                    ["Shape"] = data.ShapeIndex switch
                    {
                        1 => "Dot",
                        2 => "Circle",
                        3 => "Image",
                        _ => "Cross",
                    },
                    ["Color"] = data.FillColorHex,
                    ["Outline"] = data.OutlineColorHex,
                    ["Size"] = data.Size.ToString(CultureInfo.InvariantCulture),
                    ["Thickness"] = data.LineThickness.ToString(CultureInfo.InvariantCulture),
                    ["OutlineThickness"] = data.OutlineThickness.ToString(CultureInfo.InvariantCulture),
                    ["Gap"] = data.Gap.ToString(CultureInfo.InvariantCulture),
                    ["Opacity"] = data.Opacity.ToString(CultureInfo.InvariantCulture),
                    ["ImageUrl"] = data.ImagePath,
                    ["OffsetX"] = data.OffsetX.ToString(CultureInfo.InvariantCulture),
                    ["OffsetY"] = data.OffsetY.ToString(CultureInfo.InvariantCulture),
                }
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not write crosshair.ini: " + ex.Message);
        }
    }

    public void AdoptLegacyIniIfNeeded()
    {
        const string LOG_IDENT = "CrosshairPresetStore::AdoptLegacyIniIfNeeded";

        try
        {
            string file = Path.Combine(Paths.UserData, "crosshair.ini");
            if (!File.Exists(file))
                return;
            CrosshairPresetData current = CrosshairPresetData.Capture(App.Settings.Prop);
            if (!current.Matches(BuiltIns[0].Settings.Normalize()))
                return;
            Dictionary<string, string> values = IniFile.Read(file);
            CrosshairPresetData legacy = current.Copy();
            if (values.TryGetValue("Shape", out string? shape))
            {
                legacy.ShapeIndex = shape.Trim().ToLowerInvariant() switch
                {
                    "dot" => 1,
                    "circle" => 2,
                    "image" => 3,
                    _ => 0,
                };
            }
            if (values.TryGetValue("Color", out string? color))
                legacy.FillColorHex = CrosshairPresetData.NormalizeColorHex(color, legacy.FillColorHex);
            if (values.TryGetValue("Outline", out string? outline))
                legacy.OutlineColorHex = CrosshairPresetData.NormalizeColorHex(outline, legacy.OutlineColorHex);
            if (int.TryParse(values.GetValueOrDefault("Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int size))
                legacy.Size = size;
            if (int.TryParse(values.GetValueOrDefault("Thickness"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int thickness))
                legacy.LineThickness = thickness;
            if (int.TryParse(values.GetValueOrDefault("OutlineThickness"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int outlineThickness))
                legacy.OutlineThickness = outlineThickness;
            if (int.TryParse(values.GetValueOrDefault("Gap"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int gap))
                legacy.Gap = gap;
            if (double.TryParse(values.GetValueOrDefault("Opacity")?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double opacity))
                legacy.Opacity = opacity;
            if (values.TryGetValue("ImageUrl", out string? imageUrl))
                legacy.ImagePath = imageUrl;
            if (int.TryParse(values.GetValueOrDefault("OffsetX"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int offsetX))
                legacy.OffsetX = offsetX;
            if (int.TryParse(values.GetValueOrDefault("OffsetY"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int offsetY))
                legacy.OffsetY = offsetY;
            CrosshairPresetData normalized = legacy.Normalize();
            if (normalized.Matches(current))
                return;
            normalized.ApplyTo(App.Settings.Prop);
            WriteIni();
            App.Settings.SaveDeferred();
            OverlayHub.RefreshCrosshair();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not migrate crosshair.ini: " + ex.Message);
        }
    }

    private bool ApplyData(CrosshairPresetData data)
    {
        CrosshairPresetData next = data.Normalize();
        CrosshairPresetData current = CrosshairPresetData.Capture(App.Settings.Prop);
        if (next.Matches(current))
            return false;
        if (next.ShapeIndex != CrosshairPresetData.ImageShapeIndex)
            next.ImagePath = current.ImagePath;
        next.ApplyTo(App.Settings.Prop);
        PersistAndNotify();
        return true;
    }

    private void PersistAndNotify()
    {
        WriteIni();
        App.Settings.SaveDeferred();
        OverlayHub.RefreshCrosshair();
        SettingsChanged?.Invoke();
    }
}
