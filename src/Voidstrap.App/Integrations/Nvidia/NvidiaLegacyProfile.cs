namespace Voidstrap.Integrations.Nvidia;

internal static class NvidiaLegacyProfile
{
    private const string LineGammaName = "Line gamma";

    private const uint DlssSuperResolution = 0x10E41E01;

    private const uint DlssFrameGeneration = 0x10E41E03;

    private static readonly uint[] AlwaysWritten =
    [
        NvidiaSettingId.LowLatencyState,
        NvidiaSettingId.UltraLowLatency,
        NvidiaSettingId.FrameRateLimit,
        NvidiaSettingId.BackgroundFrameRateLimit,
        NvidiaSettingId.BenchmarkOverlay,
        NvidiaSettingId.Silk,
        NvidiaSettingId.Mfaa,
        NvidiaSettingId.Fxaa,
        NvidiaSettingId.LodBias,
        DlssSuperResolution,
        DlssFrameGeneration,
    ];

    public static bool TryUpgrade(List<NvidiaEditorEntry> entries)
    {
        NvidiaEditorEntry? marker = Find(entries, NvidiaSettingId.LineGamma);
        if (marker is not { Name: LineGammaName, Value: "0" or "1" })
            return false;

        bool gammaOff = marker.Value == "1";
        bool resizableBar = Find(entries, NvidiaSettingId.VulkanRayTracing)?.Value == "1";
        Remove(entries, NvidiaSettingId.LineGamma, NvidiaSettingId.GammaCorrection, NvidiaSettingId.VulkanRayTracing, NvidiaSettingId.AntialiasingMode);
        if (Find(entries, NvidiaSettingId.LodBias)?.Value == "0")
            Remove(entries, NvidiaSettingId.TextureQuality, NvidiaSettingId.AnisotropicMode, NvidiaSettingId.TransparencySupersampling);
        foreach (uint id in AlwaysWritten)
        {
            if (Find(entries, id)?.Value == "0")
                Remove(entries, id);
        }

        if (gammaOff)
        {
            entries.Add(NvidiaNip.CreateEntry("Antialiasing - Gamma correction", NvidiaSettingId.GammaCorrection, "0", "Dword"));
            entries.Add(NvidiaNip.CreateEntry("Antialiasing - Line gamma", NvidiaSettingId.LineGamma, "16", "Dword"));
        }
        if (resizableBar)
            entries.Add(NvidiaNip.CreateEntry("Resizable BAR", NvidiaSettingId.ResizableBar, "2", "Dword"));
        return true;
    }

    private static NvidiaEditorEntry? Find(List<NvidiaEditorEntry> entries, uint id) =>
        entries.Find(entry => NvidiaNip.TryParseId(entry.SettingId, out uint parsed) && parsed == id);

    private static void Remove(List<NvidiaEditorEntry> entries, params uint[] ids) =>
        entries.RemoveAll(entry => NvidiaNip.TryParseId(entry.SettingId, out uint parsed) && ids.Contains(parsed));
}
