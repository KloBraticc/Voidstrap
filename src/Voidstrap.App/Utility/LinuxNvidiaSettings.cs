using Voidstrap.Integrations.Nvidia;

namespace Voidstrap.Utility;

internal static class LinuxNvidiaSettings
{
    public const int OverlayOff = 0;

    public const int OverlayFps = 1;

    public const int OverlayGraph = 4;

    public const int OverlayFull = 511;

    public sealed record Choices(int FrameRateLimit, int Overlay, bool LowLatency, bool Fxaa)
    {
        public static Choices None { get; } = new(0, OverlayOff, false, false);
    }

    public static bool Applies => Platform.UsesLinuxHost && GpuInventory.HasNvidia;

    public static Choices Read()
    {
        if (!Applies)
            return Choices.None;

        try
        {
            List<NvidiaEditorEntry> entries = NvidiaNip.LoadDefault();
            return new Choices(
                Math.Clamp(ReadInt(entries, NvidiaSettingId.FrameRateLimit), 0, 1000),
                NormalizeOverlay(ReadInt(entries, NvidiaSettingId.BenchmarkOverlay)),
                ReadInt(entries, NvidiaSettingId.LowLatencyState) > 0,
                ReadInt(entries, NvidiaSettingId.Fxaa) == 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            App.Logger.WriteWarning("LinuxNvidiaSettings", "The NVIDIA settings could not be read: " + ex.Message);
            return Choices.None;
        }
    }

    public static int NormalizeOverlay(int value)
    {
        return value switch
        {
            OverlayOff => OverlayOff,
            OverlayFull => OverlayFull,
            1 or 2 => OverlayFps,
            < 0 => OverlayOff,
            _ => OverlayGraph
        };
    }

    public static string? OverlayConfiguration(int overlay)
    {
        return NormalizeOverlay(overlay) switch
        {
            OverlayFps => "fps_only",
            OverlayGraph => "gpu_stats=0,cpu_stats=0,fps,frametime,frame_timing",
            OverlayFull => "full",
            _ => null
        };
    }

    public static IReadOnlyList<string> BuildLaunchArguments(Choices choices, bool overlayLayerInstalled)
    {
        List<string> arguments = [];
        string? overlay = OverlayConfiguration(choices.Overlay);
        if (overlay is not null && overlayLayerInstalled)
        {
            arguments.Add("--env=MANGOHUD=1");
            arguments.Add("--env=MANGOHUD_CONFIG=" + overlay);
        }

        if (choices.LowLatency)
            arguments.Add("--env=__GL_MaxFramesAllowed=1");

        return arguments;
    }

    public static Dictionary<string, string> BuildNativeLaunchEnvironment(Choices choices, bool overlayLayerInstalled)
    {
        Dictionary<string, string> environment = new(StringComparer.Ordinal);
        string? overlay = OverlayConfiguration(choices.Overlay);
        if (overlay is not null && overlayLayerInstalled)
        {
            environment["MANGOHUD"] = "1";
            environment["MANGOHUD_CONFIG"] = overlay;
        }

        if (choices.LowLatency)
            environment["__GL_MaxFramesAllowed"] = "1";

        return environment;
    }

    public static void ApplyFrameRateLimit(Choices choices)
    {
        if (choices.FrameRateLimit <= 0)
            return;

        try
        {
            App.GlobalSettings.Load();
            if (App.GlobalSettings.GetInt("FramerateCap", 0) == choices.FrameRateLimit)
                return;
            if (App.Settings.Prop.FpsUnlockerEnabled != null)
            {
                App.Settings.Prop.FpsUnlockerEnabled = choices.FrameRateLimit > 240;
                App.Settings.SaveDeferred();
            }
            if (App.GlobalSettings.SetInt("FramerateCap", choices.FrameRateLimit) && App.GlobalSettings.Save())
                App.Logger.WriteLine("LinuxNvidiaSettings", "Roblox frame rate limited to " + choices.FrameRateLimit.ToString(CultureInfo.InvariantCulture));
            else
                App.Logger.WriteWarning("LinuxNvidiaSettings", "The Roblox frame rate limit could not be saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            App.Logger.WriteWarning("LinuxNvidiaSettings", "The Roblox frame rate limit could not be saved: " + ex.Message);
        }
    }

    private static int ReadInt(List<NvidiaEditorEntry> entries, uint id)
    {
        string settingId = id.ToString(CultureInfo.InvariantCulture);
        string? raw = entries.Find(entry => entry.SettingId == settingId)?.Value;
        return uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value) ? unchecked((int)value) : 0;
    }
}
