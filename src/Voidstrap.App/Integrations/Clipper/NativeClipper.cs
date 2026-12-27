using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Clipper;

internal enum ClipperPhase : uint
{
    Off,
    Starting,
    Running,
    Failed,
}

internal enum ClipperError
{
    None,
    Internal,
    NotRunning,
    Empty,
    DiskFull,
    Write,
    BadFile,
    NoCapture,
    NoEncoder,
    MissingMedia,
    Busy,
}

[Flags]
internal enum ClipperCapabilities : uint
{
    None = 0,
    Mp4 = 1,
    Mov = 2,
    M4v = 4,
    AudioOff = 1 << 4,
    AudioDesktop = 1 << 5,
    AudioGame = 1 << 6,
    EncoderAuto = 1 << 7,
    EncoderHardware = 1 << 8,
    EncoderSoftware = 1 << 9,
    H264 = 1 << 10,
    Hevc = 1 << 11,
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ClipperTarget(long Window, int Left, int Top, int Right, int Bottom);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ClipperConfig
{
    public ClipperTarget Target { get; init; }

    public uint Seconds { get; init; }

    public uint Height { get; init; }

    public uint Fps { get; init; }

    public uint Quality { get; init; }

    public uint Hevc { get; init; }

    public uint Sound { get; init; }

    public uint Microphone { get; init; }

    public int Portal { get; init; }

    public uint Node { get; init; }

    public uint SampleRate { get; init; }

    public uint Channels { get; init; }

    public uint AudioBitrate { get; init; }

    public uint EncoderPreference { get; init; }

    public uint AudioSource { get; init; }

    public uint OutputVolume { get; init; }

    public uint MicrophoneVolume { get; init; }

    public uint OutputMuted { get; init; }

    public uint MicrophoneMuted { get; init; }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ClipperStatus
{
    public ClipperPhase Phase { get; init; }

    public ClipperError Error { get; init; }

    public uint Recording { get; init; }

    public uint Width { get; init; }

    public uint Height { get; init; }

    public uint Fps { get; init; }

    public uint Bitrate { get; init; }

    public uint BufferedMs { get; init; }

    public long RecordedMs { get; init; }

    public long RecordedBytes { get; init; }

    public long BufferedBytes { get; init; }
}

internal static partial class NativeClipper
{
    private const string Library = "voidclip";

    private const int TextCapacity = 512;

    private static readonly Lazy<bool> Loaded = new(Load);

    private static bool Active => Loaded.IsValueCreated && Loaded.Value;

    public static ClipperStatus Status
    {
        get
        {
            if (!Active)
                return default;
            vc_status(out ClipperStatus status);
            return status;
        }
    }

    public static ClipperCapabilities Capabilities => Loaded.Value ? (ClipperCapabilities)vc_capabilities() : ClipperCapabilities.None;

    public static string Detail
    {
        get
        {
            if (!Active)
                return string.Empty;
            byte[] text = new byte[TextCapacity];
            vc_detail(text, TextCapacity);
            return Decode(text);
        }
    }

    public static string About
    {
        get
        {
            if (!Active)
                return string.Empty;
            byte[] text = new byte[TextCapacity];
            vc_about(text, TextCapacity);
            return Decode(text);
        }
    }

    public static async Task<bool> PrepareAsync(CancellationToken token)
    {
        if (!Utility.Platform.UsesLinuxHost)
            return true;
        string? ffmpeg = await FfmpegProvisioner.EnsureAsync(token).ConfigureAwait(false);
        string display = Environment.GetEnvironmentVariable("DISPLAY") ?? string.Empty;
        return ffmpeg != null && Loaded.Value && vc_setup(ffmpeg, display) == ClipperError.None;
    }

    public static ClipperError Start(in ClipperConfig config) => Loaded.Value ? vc_start(config) : ClipperError.MissingMedia;

    public static void SetAudioEndpoints(string output, string microphone)
    {
        if (Active)
            _ = vc_audio_endpoints(output, microphone);
    }

    public static void Stop()
    {
        if (Active)
            _ = vc_stop();
    }

    public static void Aim(ClipperTarget target)
    {
        if (Active)
            vc_aim(target);
    }

    public static ClipperError Save(string path, int seconds) =>
        Loaded.Value ? vc_save(path, (uint)seconds) : ClipperError.MissingMedia;

    public static ClipperError StartRecording(string path) => Loaded.Value ? vc_record_start(path) : ClipperError.MissingMedia;

    public static ClipperError StopRecording() => Active ? vc_record_stop() : ClipperError.NotRunning;

    public static ClipperError Trim(string input, string output, long startMs, long endMs) =>
        Loaded.Value ? vc_trim(input, output, startMs, endMs) : ClipperError.MissingMedia;

    public static ClipperError Still(string input, string output, long timeMs, int width) =>
        Loaded.Value ? vc_still(input, output, timeMs, (uint)width) : ClipperError.MissingMedia;

    public static long Length(string path) => Loaded.Value ? Math.Max(0, vc_length(path)) : 0;

    private static bool Load()
    {
        const string LOG_IDENT = "NativeClipper::Load";
        try
        {
            vc_status(out _);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The recorder could not be loaded: " + ex.Message);
            return false;
        }
    }

    private static string Decode(byte[] text)
    {
        int length = Array.IndexOf(text, (byte)0);
        return Encoding.UTF8.GetString(text, 0, length < 0 ? text.Length : length);
    }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial ClipperError vc_setup(string ffmpeg, string display);

    [LibraryImport(Library)]
    private static partial ClipperError vc_start(in ClipperConfig config);

    [LibraryImport(Library)]
    private static partial ClipperError vc_stop();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int vc_audio_endpoints(string output, string microphone);

    [LibraryImport(Library)]
    private static partial void vc_aim(ClipperTarget target);

    [LibraryImport(Library)]
    private static partial void vc_status(out ClipperStatus status);

    [LibraryImport(Library)]
    private static partial uint vc_capabilities();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial ClipperError vc_save(string path, uint seconds);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial ClipperError vc_record_start(string path);

    [LibraryImport(Library)]
    private static partial ClipperError vc_record_stop();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial ClipperError vc_trim(string input, string output, long startMs, long endMs);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial long vc_length(string path);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial ClipperError vc_still(string input, string output, long timeMs, uint width);

    [LibraryImport(Library)]
    private static partial void vc_detail([Out] byte[] text, uint capacity);

    [LibraryImport(Library)]
    private static partial void vc_about([Out] byte[] text, uint capacity);
}
