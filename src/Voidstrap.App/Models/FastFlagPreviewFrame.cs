namespace Voidstrap.Models;

public enum FastFlagPreviewAspect
{
    Quality,
    TextureQuality,
    Grass,
    Msaa,
    GraySky,
}

public enum FastFlagPreviewStage
{
    Downloading,
    Preparing,
    Rendering,
}

public sealed record FastFlagPreviewProgress(FastFlagPreviewStage Stage, double? Percent);

public sealed record FastFlagPreviewFrame(int Quality, string Detail, string Grass, bool GraySky)
{
    public static FastFlagPreviewFrame Default { get; } = new(21, "high", "full", false);

    public bool Large { get; init; }

    public int AliasScale { get; init; } = 100;

    public bool GrassMap { get; init; }

    public int GrassMin { get; init; } = DefaultGrassMin;

    public int GrassMax { get; init; } = DefaultGrassMax;

    public const int DefaultGrassMin = 100;

    public const int DefaultGrassMax = 290;

    public static FastFlagPreviewFrame GrassDefault { get; } = Default with { GrassMap = true };

    public string Key => Quality + "-" + Detail + "-" + Grass + (GraySky ? "-gray" : "") + (AliasScale < 100 ? "-aa" + AliasScale : "") + (GrassMap ? "-map" + GrassMin + "_" + GrassMax : "") + (Large ? "-hd" : "");

    public static FastFlagPreviewFrame Before(FastFlagPreviewAspect aspect) => aspect == FastFlagPreviewAspect.Grass ? GrassDefault : Default;

    public static FastFlagPreviewFrame Current(FastFlagPreviewAspect aspect) => aspect switch
    {
        FastFlagPreviewAspect.Quality => Default with { Quality = Math.Clamp(Int(App.FastFlags.GetPreset("Rendering.FRMQualityOverride")) ?? 21, 1, 21) },
        FastFlagPreviewAspect.TextureQuality => Default with { Detail = DetailFor(Int(App.FastFlags.GetPreset("Rendering.TextureQuality.Level")) ?? 3, 0) },
        FastFlagPreviewAspect.Grass => CurrentGrass(),
        FastFlagPreviewAspect.Msaa => Default with { AliasScale = App.FastFlags.GetPreset("Rendering.MSAA1") switch { "1" => 50, "2" => 75, _ => 100 } },
        FastFlagPreviewAspect.GraySky => Default with { GraySky = App.FastFlags.GetPreset("Graphic.GraySky") == "True" },
        _ => Default,
    };

    public static IEnumerable<FastFlagPreviewFrame> Variants(FastFlagPreviewAspect aspect) => aspect switch
    {
        FastFlagPreviewAspect.Quality => Enumerable.Range(1, 21).Reverse().Select(quality => Default with { Quality = quality }),
        FastFlagPreviewAspect.Grass => new[] { GrassDefault with { Grass = "off", GrassMin = 0, GrassMax = 0 }, GrassDefault with { Grass = "reduced", GrassMin = 20, GrassMax = 60 } },
        FastFlagPreviewAspect.GraySky => new[] { Default with { GraySky = true } },
        FastFlagPreviewAspect.Msaa => new[] { Default with { AliasScale = 50 }, Default with { AliasScale = 75 } },
        _ => new[] { "low", "medium" }.Select(detail => Default with { Detail = detail }),
    };

    private static string DetailFor(int level, int lowest) => level <= lowest ? "low" : level >= 3 ? "high" : level == 2 ? "medium" : "low";

    private static FastFlagPreviewFrame CurrentGrass()
    {
        int min = Math.Max(0, Int(App.FastFlags.GetPreset("Rendering.Nograss1")) ?? DefaultGrassMin);
        int max = Math.Max(0, Int(App.FastFlags.GetPreset("Rendering.Nograss2")) ?? DefaultGrassMax);
        if (min == 0 && max == 0)
            return GrassDefault with { Grass = "off", GrassMin = 0, GrassMax = 0 };
        return GrassDefault with { Grass = GrassFor(max), GrassMin = Math.Min(min, max), GrassMax = max };
    }

    private static string GrassFor(int distance) => distance <= 0 ? "off" : distance < 200 ? "reduced" : "full";

    private static int? Int(string? value) => int.TryParse(value, out int result) ? result : null;
}
