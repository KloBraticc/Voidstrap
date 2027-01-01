namespace Voidstrap.Models;

public sealed class EqualizerSettings
{
    public const int BandCount = 10;

    public const string FlatPreset = "Flat";

    public const string CustomPreset = "Custom";

    private const int MaxFileSize = 4194304;

    public static string FilePath => Path.Combine(Paths.Config, "music_eq.json");

    public bool Enabled { get; set; }

    public string Preset { get; set; } = FlatPreset;

    public double[] Bands { get; set; } = new double[BandCount];

    public double[]? Custom { get; set; }

    [JsonIgnore]
    public double[]? ActiveBands => Enabled && Array.Exists(Bands, gain => gain != 0) ? Bands : null;

    public static EqualizerSettings Load()
    {
        const string LOG_IDENT = "EqualizerSettings::Load";
        EqualizerSettings settings = new();
        try
        {
            if (File.Exists(FilePath))
                settings = Utility.JsonFile.Deserialize<EqualizerSettings>(FilePath, Utility.JsonOptions.Tolerant, MaxFileSize) ?? settings;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The equalizer settings could not be loaded: " + ex.Message);
        }
        if (string.IsNullOrEmpty(settings.Preset))
            settings.Preset = FlatPreset;
        settings.Bands = Normalize(settings.Bands);
        settings.Custom = Normalize(settings.Custom ?? (settings.Preset == CustomPreset ? settings.Bands : null));
        return settings;
    }

    private static double[] Normalize(double[]? gains)
    {
        double[] result = new double[BandCount];
        for (int i = 0; i < Math.Min(BandCount, gains?.Length ?? 0); i++)
            result[i] = double.IsFinite(gains![i]) ? Math.Clamp(gains[i], -12.0, 12.0) : 0.0;
        return result;
    }
}
