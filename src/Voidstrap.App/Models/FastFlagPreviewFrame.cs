namespace Voidstrap.Models;

public enum FastFlagPreviewAspect
{
    Quality,
    MeshDetail,
    TextureQuality,
    Grass,
}

public enum FastFlagPreviewStage
{
    Downloading,
    Preparing,
    Rendering,
}

public sealed record FastFlagPreviewProgress(FastFlagPreviewStage Stage, double? Percent);

public sealed record FastFlagPreviewFrame(int Quality, string Detail, string Grass)
{
    public static FastFlagPreviewFrame Default { get; } = new(21, "high", "full");

    public string Key => Quality + "-" + Detail + "-" + Grass;

    public static FastFlagPreviewFrame Current(FastFlagPreviewAspect aspect) => aspect switch
    {
        FastFlagPreviewAspect.Quality => Default with { Quality = Math.Clamp(Int(App.FastFlags.GetPreset("Rendering.FRMQualityOverride")) ?? 21, 1, 21) },
        FastFlagPreviewAspect.MeshDetail => Default with { Detail = DetailFor(Int(App.FastFlags.GetPreset("Geometry.MeshLOD.L0")) ?? 3, 1) },
        FastFlagPreviewAspect.TextureQuality => Default with { Detail = DetailFor(Int(App.FastFlags.GetPreset("Rendering.TextureQuality.Level")) ?? 3, 0) },
        FastFlagPreviewAspect.Grass => Default with { Grass = GrassFor(Int(App.FastFlags.GetPreset("Rendering.Nograss2")) ?? 290) },
        _ => Default,
    };

    private static string DetailFor(int level, int lowest) => level <= lowest ? "low" : level >= 3 ? "high" : level == 2 ? "medium" : "low";

    private static string GrassFor(int distance) => distance <= 0 ? "off" : distance < 200 ? "reduced" : "full";

    private static int? Int(string? value) => int.TryParse(value, out int result) ? result : null;
}
