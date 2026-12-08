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

    public string Key => Quality + "-" + Detail + "-" + Grass + (GraySky ? "-gray" : "") + (Large ? "-hd" : "");

    public static FastFlagPreviewFrame Current(FastFlagPreviewAspect aspect) => aspect switch
    {
        FastFlagPreviewAspect.Quality => Default with { Quality = Math.Clamp(Int(App.FastFlags.GetPreset("Rendering.FRMQualityOverride")) ?? 21, 1, 21) },
        FastFlagPreviewAspect.TextureQuality => Default with { Detail = DetailFor(Int(App.FastFlags.GetPreset("Rendering.TextureQuality.Level")) ?? 3, 0) },
        FastFlagPreviewAspect.Grass => Default with { Grass = GrassFor(Int(App.FastFlags.GetPreset("Rendering.Nograss2")) ?? 290) },
        FastFlagPreviewAspect.Msaa => Default with { Detail = App.FastFlags.GetPreset("Rendering.MSAA1") == "1" ? "low" : "high" },
        FastFlagPreviewAspect.GraySky => Default with { GraySky = App.FastFlags.GetPreset("Graphic.GraySky") == "True" },
        _ => Default,
    };

    public static IEnumerable<FastFlagPreviewFrame> Variants(FastFlagPreviewAspect aspect) => aspect switch
    {
        FastFlagPreviewAspect.Quality => Enumerable.Range(1, 21).Reverse().Select(quality => Default with { Quality = quality }),
        FastFlagPreviewAspect.Grass => new[] { "off", "reduced" }.Select(grass => Default with { Grass = grass }),
        FastFlagPreviewAspect.GraySky => new[] { Default with { GraySky = true } },
        FastFlagPreviewAspect.Msaa => new[] { Default with { Detail = "low" } },
        _ => new[] { "low", "medium" }.Select(detail => Default with { Detail = detail }),
    };

    private static string DetailFor(int level, int lowest) => level <= lowest ? "low" : level >= 3 ? "high" : level == 2 ? "medium" : "low";

    private static string GrassFor(int distance) => distance <= 0 ? "off" : distance < 200 ? "reduced" : "full";

    private static int? Int(string? value) => int.TryParse(value, out int result) ? result : null;
}
