using Voidstrap.Integrations.Nvidia;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class NvidiaFastFlagsViewModel : NotifyPropertyChangedViewModel
{
    private const int MinDriverFrameRateLimit = 20;

    private const int MaxFrameRateLimit = 1000;

    private const string Off = "Off";

    private const string On = "On";

    private const string Ultra = "Ultra";

    private static readonly bool IsLinux = Voidstrap.Utility.Platform.UsesLinuxHost;

    private static readonly Dictionary<string, int> BenchmarkOverlays = IsLinux
        ? new()
        {
            { "Disabled", LinuxNvidiaSettings.OverlayOff },
            { "FPS counter", LinuxNvidiaSettings.OverlayFps },
            { "FPS and frame time graph", LinuxNvidiaSettings.OverlayGraph },
            { "Full performance overlay", LinuxNvidiaSettings.OverlayFull },
        }
        : new()
        {
            { "Disabled", 0 },
            { "GRAPH_FLIP_FPS - FPS graph, measured on display hw flip", 1 },
            { "GRAPH_PRESENT_FPS - FPS graph, measured when the user mode driver starts processing present", 2 },
            { "GRAPH_APP_PRESENT_FPS - FPS graph, measured on app present", 4 },
            { "DISPLAY_PAGING - Add red paging indicator bars to the GRAPH_PRESENT_FPS graph", 8 },
            { "DISPLAY_APP_THREAD_WAIT - Add app thread wait time indiator bars to the GRAPH_APP_PRESENT_FPS graph", 16 },
            { "Enabled - Enable everything", 511 },
        };

    private List<NvidiaEditorEntry> _entries = NvidiaNip.LoadDefault();

    public IReadOnlyList<NvidiaEditorEntry> Entries => _entries;

    public IReadOnlyList<string> CplLowLatencyModes { get; } = IsLinux ? [Off, On] : [Off, On, Ultra];

    public IReadOnlyList<string> BenchMarkOverlayModes { get; } = [.. BenchmarkOverlays.Keys];

    public IReadOnlyList<string> SilkSmoothnessModes { get; } = [Off, "Low", "Medium", "High", Ultra];

    public string SelectedCplLowLatencyMode
    {
        get
        {
            int mode = Read(NvidiaSettingId.UltraLowLatency) == 1 ? 2 : Read(NvidiaSettingId.LowLatencyState);
            return CplLowLatencyModes[Math.Clamp(mode, 0, CplLowLatencyModes.Count - 1)];
        }
        set
        {
            if (value is null || value == SelectedCplLowLatencyMode)
                return;
            bool enabled = value != Off;
            Write(
                (NvidiaSettingId.LowLatencyState, "Ultra Low Latency - CPL State", enabled ? (value == Ultra ? 2 : 1) : null),
                (NvidiaSettingId.PreRenderedFrames, "Maximum pre-rendered frames", enabled ? 1 : null),
                (NvidiaSettingId.UltraLowLatency, "Ultra Low Latency - Enabled", value == Ultra ? 1 : null)
            );
        }
    }

    public string BenchMarkOverlayMode
    {
        get
        {
            int overlay = Read(NvidiaSettingId.BenchmarkOverlay);
            if (IsLinux)
                overlay = LinuxNvidiaSettings.NormalizeOverlay(overlay);
            return BenchmarkOverlays.FirstOrDefault(item => item.Value == overlay).Key ?? BenchMarkOverlayModes[0];
        }
        set
        {
            if (value is not null && value != BenchMarkOverlayMode)
                Write((NvidiaSettingId.BenchmarkOverlay, "Benchmark Overlay", NullIfZero(BenchmarkOverlays[value])));
        }
    }

    public string SelectedSilkSmoothness
    {
        get => SilkSmoothnessModes[Math.Clamp(Read(NvidiaSettingId.Silk), 0, SilkSmoothnessModes.Count - 1)];
        set
        {
            if (value is not null && value != SelectedSilkSmoothness)
                Write((NvidiaSettingId.Silk, "SILK Smoothness", NullIfZero(SilkSmoothnessModes.ToList().IndexOf(value))));
        }
    }

    public bool EnableRbar
    {
        get => Read(NvidiaSettingId.ResizableBar) == 2;
        set => Write((NvidiaSettingId.ResizableBar, "Resizable BAR", value ? 2 : null));
    }

    public bool EnableGamma
    {
        get => Find(NvidiaSettingId.GammaCorrection)?.Value != "0";
        set => Write(
            (NvidiaSettingId.GammaCorrection, "Antialiasing - Gamma correction", value ? null : 0),
            (NvidiaSettingId.LineGamma, "Antialiasing - Line gamma", value ? null : 16)
        );
    }

    public bool EnableMFAA
    {
        get => Read(NvidiaSettingId.Mfaa) == 1;
        set => Write((NvidiaSettingId.Mfaa, "MFAA", value ? 1 : null));
    }

    public bool EnableFXAA
    {
        get => Read(NvidiaSettingId.Fxaa) == 1;
        set => Write((NvidiaSettingId.Fxaa, "Enable FXAA", value ? 1 : null));
    }

    public int FrameRateLimit
    {
        get => Read(NvidiaSettingId.FrameRateLimit);
        set => Write((NvidiaSettingId.FrameRateLimit, "Frame Rate Limiter", ClampFrameRate(value, IsLinux ? 1 : MinDriverFrameRateLimit)));
    }

    public int BackgroundFrameRateLimit
    {
        get => Read(NvidiaSettingId.BackgroundFrameRateLimit);
        set => Write((NvidiaSettingId.BackgroundFrameRateLimit, "Background Application Max Frame Rate", ClampFrameRate(value, 5)));
    }

    public int TextureLodBias
    {
        get => Read(NvidiaSettingId.LodBias);
        set
        {
            if (value == TextureLodBias)
                return;
            int? bias = NullIfZero(Math.Clamp(value, -32, 120));
            Write(
                (NvidiaSettingId.LodBias, "Texture filtering - LOD Bias", bias),
                (NvidiaSettingId.TextureQuality, "Texture filtering - Quality", bias is null ? null : 20),
                (NvidiaSettingId.AnisotropicMode, "Anisotropic filtering mode", bias is null ? null : 1),
                (NvidiaSettingId.TransparencySupersampling, "Antialiasing - Transparency Supersampling", bias is null ? null : 8)
            );
            OnPropertyChanged(nameof(TextureLodBiasLabel));
        }
    }

    public string TextureLodBiasLabel =>
        TextureLodBias == 0
            ? "Default (Driver Controlled)"
            : string.Format(CultureInfo.InvariantCulture, "LOD Bias Override: {0:0.###}", TextureLodBias / 8.0);

    public string ApplyDescription =>
        IsLinux
            ? "Save the NVIDIA settings. They apply the next time Roblox starts."
            : "Apply only the modified NVIDIA FastFlags to the driver.";

    public string FxaaDescription =>
        IsLinux
            ? "Smooths jagged edges across the entire frame with minimal performance impact through the vkBasalt layer. Used when no other anti aliasing method is selected."
            : "Smooths jagged edges (jaggies) across the entire frame with minimal performance impact. FXAA can make edges and fine details appear slightly blurry.";

    public string BenchmarkOverlayDescription =>
        IsLinux
            ? "Shows a performance overlay with FPS and frame time graphs through the MangoHud layer. Roblox runs slightly slower while it is shown."
            : "Displays NVIDIA driver-level performance overlays such as FPS graphs and present timing data.";

    public string FrameRateLimitDescription =>
        IsLinux
            ? "Limits the maximum frames per second through Roblox's own frame cap each time Roblox starts. 0 leaves the cap unchanged."
            : "Limits the maximum frames per second using the NVIDIA driver. This does not uncap Roblox FPS use the FPS Unlocker on the Integrations page instead.";

    public string CplLowLatencyDescription =>
        IsLinux
            ? "Makes the NVIDIA driver queue only one frame. Works when Roblox uses the OpenGL renderer."
            : "Limits CPU-rendered frames queued by the NVIDIA Control Panel.";

    public void Reload()
    {
        _entries = NvidiaNip.LoadDefault();
        OnPropertyChanged(string.Empty);
    }

    private static int? NullIfZero(int value) => value == 0 ? null : value;

    private static int? ClampFrameRate(int value, int minimum) => value <= 0 ? null : Math.Clamp(value, minimum, MaxFrameRateLimit);

    private NvidiaEditorEntry? Find(uint id)
    {
        string settingId = id.ToString(CultureInfo.InvariantCulture);
        return _entries.Find(entry => entry.SettingId == settingId);
    }

    private int Read(uint id) =>
        uint.TryParse(Find(id)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint value) ? unchecked((int)value) : 0;

    private void Write(params (uint Id, string Name, int? Value)[] changes)
    {
        const string LOG_IDENT = "NvidiaFastFlagsViewModel::Write";
        foreach ((uint id, string name, int? value) in changes)
        {
            NvidiaEditorEntry? existing = Find(id);
            if (existing is not null)
                _entries.Remove(existing);
            if (value is int number)
                _entries.Add(NvidiaNip.CreateEntry(existing?.Name ?? name, id, number.ToString(CultureInfo.InvariantCulture), nameof(NvSettingType.Dword)));
        }
        try
        {
            NvidiaNip.Save(NvidiaNip.DefaultPath, _entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not save the NVIDIA choices: " + ex.Message);
        }
    }
}
