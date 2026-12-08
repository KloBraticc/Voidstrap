using Voidstrap.Models;

namespace Voidstrap.Integrations.FastFlagPreview;

public static class FastFlagPreviewReader
{
    private static readonly string[] LodLevels = { "L0", "L12", "L23", "L34" };

    private static int? Int(string? value) => int.TryParse(value, out int result) ? result : null;

    private static string? Flag(string name) => App.FastFlags.GetValue(name);

    public static FastFlagPreviewSettings Read()
    {
        int quality = Int(App.FastFlags.GetPreset("Rendering.FRMQualityOverride"))
            ?? Int(App.FastFlags.GetPreset("Rendering.FrmQuality"))
            ?? 21;
        int?[] lod = LodLevels.Select(level => Int(App.FastFlags.GetPreset("Geometry.MeshLOD." + level))).ToArray();
        int[]? meshLod = lod[0] == null ? null : lod.Select(value => Math.Clamp(value ?? 0, 0, 3)).ToArray();
        int texture = Int(App.FastFlags.GetPreset("Rendering.TextureQuality.Level")) ?? 3;
        int msaa = Int(App.FastFlags.GetPreset("Rendering.MSAA1")) ?? 4;
        double shadow = Int(Flag("FIntRenderShadowIntensity")) is int intensity ? Math.Clamp(intensity, 0, 100) / 100.0 : 1.0;
        return new FastFlagPreviewSettings(
            Math.Clamp(quality, 1, 21),
            meshLod,
            App.FastFlags.GetPreset("Rendering.LowPolyMeshes1") == "0",
            Int(App.FastFlags.GetPreset("Rendering.Nograss1")) ?? 100,
            Int(App.FastFlags.GetPreset("Rendering.Nograss2")) ?? 290,
            Int(App.FastFlags.GetPreset("Grass.Movement")) ?? 5,
            Math.Clamp(texture, 0, 3),
            Math.Max(1, msaa),
            App.FastFlags.GetPreset("Graphic.GraySky") == "True",
            shadow);
    }
}
