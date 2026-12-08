namespace Voidstrap.Models;

public sealed record FastFlagPreviewSettings(
    int Quality,
    int[]? MeshLod,
    bool LowPolyMeshes,
    int MinGrassDistance,
    int MaxGrassDistance,
    int GrassMovement,
    int TextureLevel,
    int MsaaSamples,
    bool GraySky,
    double ShadowIntensity)
{
    public string Signature =>
        string.Join("|", Quality, MeshLod == null ? "-" : string.Join(",", MeshLod), LowPolyMeshes, MinGrassDistance, MaxGrassDistance, GrassMovement, TextureLevel, MsaaSamples, GraySky, ShadowIntensity);
}
