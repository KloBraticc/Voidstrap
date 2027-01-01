using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidstrap.Core;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.Integrations.Overlays;

internal sealed class HomepageBackgroundMedia : IDisposable
{
    private const string LOG_IDENT = "HomepageBackgroundMedia";
    private const long MaxFileBytes = 64L * 1024 * 1024;
    private const long MaxDecodedBytes = 256L * 1024 * 1024;
    private const int MaxImageEdge = 8192;
    private const double MaxFrameRate = 30;
    private const double ResyncLateMs = 250;
    private static readonly bool LowEndCpu = Environment.ProcessorCount <= 4;

    private readonly string _path;
    private readonly int _targetWidth;
    private readonly int _targetHeight;
    private readonly int _videoWidth;
    private readonly int _videoHeight;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _consumed = new(true);
    private readonly Stopwatch _clock = new();
    private Process? _process;
    private byte[]? _pixels;
    private int _width;
    private int _height;
    private long _version;
    private double _lateMs;
    private bool _finished;
    private bool _disposed;
    private volatile bool _animated;
    private volatile bool _reduced;
    private volatile string? _failure;

    public HomepageBackgroundMedia(string path, int targetWidth, int targetHeight)
    {
        _path = path;
        _targetWidth = targetWidth;
        _targetHeight = targetHeight;
        _videoWidth = Math.Min(targetWidth, LowEndCpu ? 960 : 1280);
        _videoHeight = Math.Min(targetHeight, LowEndCpu ? 540 : 720);
        new Thread(Run)
        {
            IsBackground = true,
            Name = "Homepage Background Media",
            Priority = ThreadPriority.BelowNormal,
        }.Start();
    }

    public bool IsAnimated => _animated;

    public bool IsReduced => _reduced;

    public string? Failure => _failure;

    public bool IsFinished
    {
        get
        {
            lock (_gate)
                return _finished;
        }
    }

    public bool TryReadFrame(long previousVersion, Action<byte[], int, int, long> reader)
    {
        lock (_gate)
        {
            if (_disposed || _pixels == null || _version == previousVersion)
                return false;
            reader(_pixels, _width, _height, _version);
            if (!_finished)
                _consumed.Set();
            return true;
        }
    }

    private void Run()
    {
        try
        {
            CancellationToken token = _stop.SafeToken();
            if (!OverlaySettings.IsHomepageVideo(_path))
                ShowImage(token);
            else if (Voidstrap.Utility.Platform.IsMacOS)
                PlayMacVideo(token);
            else if (Voidstrap.Utility.Platform.UsesLinuxHost)
                PlayLinuxVideo(token);
        }
        catch (Exception ex) when (!Volatile.Read(ref _disposed))
        {
            _failure = ex.Message;
            App.Logger.WriteWarning(LOG_IDENT, "The background media could not be shown: " + ex.Message);
        }
        catch { }
        finally
        {
            lock (_gate)
            {
                _finished = true;
                if (_disposed)
                    ReleaseHandles();
            }
        }
    }

    private void ShowImage(CancellationToken token)
    {
        FileInfo file = new(_path);
        if (file.Length is 0 or > MaxFileBytes)
            throw new InvalidDataException("The file is empty or too large");
        byte[] bytes = File.ReadAllBytes(_path);
        if (IsAnimation(bytes) && PlayAnimation(bytes, token))
            return;
        int limit = _targetWidth;
        if (Raster.TryIdentify(bytes, out int sourceWidth, out int sourceHeight))
        {
            limit = Math.Clamp((int)Math.Ceiling(Math.Max(_targetWidth, (double)_targetHeight * sourceWidth / sourceHeight)), 1, MaxImageEdge);
            _reduced = sourceWidth > limit;
        }
        if (!NativeImaging.TryDecodeBgra(bytes, limit, MaxDecodedBytes, out int width, out int height, out byte[] pixels))
            pixels = Decode(bytes, limit, out width, out height);
        Publish(pixels, width, height);
    }

    private static byte[] Decode(byte[] bytes, int limit, out int width, out int height)
    {
        BitmapSource image = SafeImaging.FromBytes(bytes, limit) ?? throw new InvalidDataException("The image format is not supported");
        FormatConvertedBitmap converted = new(image, PixelFormats.Bgra32, null, 0);
        width = converted.PixelWidth;
        height = converted.PixelHeight;
        byte[] pixels = new byte[checked(width * height * 4)];
        converted.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    internal static bool IsAnimation(byte[] bytes)
    {
        ReadOnlySpan<byte> header = bytes.AsSpan(0, Math.Min(bytes.Length, 4096));
        return header.StartsWith("GIF8"u8)
            || header.StartsWith("RIFF"u8) && header.IndexOf("ANIM"u8) >= 0
            || header[1..].StartsWith("PNG"u8) && header.IndexOf("acTL"u8) >= 0;
    }

    private bool PlayAnimation(byte[] bytes, CancellationToken token)
    {
        using NativeAnimation? animation = NativeAnimation.TryOpen(bytes, Math.Min(_targetWidth, 1920), Math.Min(_targetHeight, 1080));
        if (animation == null)
            return false;
        byte[] pixels = new byte[checked(animation.Width * animation.Height * 4)];
        double due = 0;
        for (int frame = 0; animation.TryReadFrame(pixels, out int delay, out int index); frame++)
        {
            if (frame == 1 && index == 0)
                return true;
            _animated = frame > 0;
            if (!Present(ref pixels, animation.Width, animation.Height, due, token))
                return true;
            due += delay <= 10 ? 100 : delay;
        }
        return _version > 0;
    }

    private void PlayMacVideo(CancellationToken token)
    {
        _animated = true;
        byte[] pixels = [];
        double loop = 0;
        while (true)
        {
            using MacOSVideoReader reader = new(_path, _videoWidth, _videoHeight, (int)MaxFrameRate);
            double first = double.NaN;
            double due = loop;
            while (reader.ReadFrame(ref pixels, out int width, out int height, out double seconds))
            {
                if (double.IsNaN(first))
                    first = seconds;
                due = loop + (seconds - first) * 1000;
                if (!Present(ref pixels, width, height, due, token))
                    return;
            }
            if (double.IsNaN(first))
                throw new InvalidDataException("macOS could not decode any frames from this video");
            loop = due + 1000 / MaxFrameRate;
        }
    }

    private void PlayLinuxVideo(CancellationToken token)
    {
        string player =
            new SystemProcessService().FindExecutable("gst-launch-1.0")
            ?? throw new InvalidOperationException("GStreamer is not installed, so videos cannot be decoded");
        (int width, int height, string rate, double frameMs) = ProbeLinuxVideo(player, token);
        _animated = true;
        byte[] pixels = new byte[checked(width * height * 4)];
        double due = 0;
        while (true)
        {
            double started = due;
            using Process process = StartLinuxPlayer(
                player,
                $"video/x-raw,format=BGRA,width={width},height={height},framerate={rate},pixel-aspect-ratio=1/1",
                ["fdsink", "fd=1", "sync=false"]
            );
            process.ErrorDataReceived += OnLinuxPlayerError;
            process.BeginErrorReadLine();
            try
            {
                while (process.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false) == pixels.Length)
                {
                    if (!Present(ref pixels, width, height, due, token))
                        return;
                    due += frameMs;
                }
            }
            finally
            {
                StopLinuxPlayer(process);
                process.ErrorDataReceived -= OnLinuxPlayerError;
            }
            token.ThrowIfCancellationRequested();
            if (due == started)
                throw new InvalidDataException("GStreamer could not decode this video");
        }
    }

    private (int Width, int Height, string Rate, double FrameMs) ProbeLinuxVideo(string player, CancellationToken token)
    {
        using Process process = StartLinuxPlayer(
            player,
            $"video/x-raw,format=BGRA,width=[1,{_videoWidth}],height=[1,{_videoHeight}],framerate=[1/1,{(int)MaxFrameRate}/1],pixel-aspect-ratio=1/1",
            ["fakesink", "name=probe", "num-buffers=1", "sync=false"]
        );
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(8000);
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            string output = process.StandardOutput.ReadToEndAsync(timeout.Token).GetAwaiter().GetResult();
            string caps =
                output.Split('\n').LastOrDefault(line => line.Contains("GstFakeSink:probe.GstPad:sink: caps", StringComparison.Ordinal))
                ?? throw new InvalidDataException("GStreamer could not read this video: " + errors.GetAwaiter().GetResult().Split('\n')[0]);
            string rate = Regex.Match(caps, @"framerate=\(fraction\)(\d+/\d+)").Groups[1].Value;
            string[] fraction = rate.Split('/');
            return (ReadCap(caps, "width"), ReadCap(caps, "height"), rate, 1000d * int.Parse(fraction[1]) / int.Parse(fraction[0]));
        }
        finally
        {
            StopLinuxPlayer(process);
        }
    }

    private static int ReadCap(string caps, string name) => int.Parse(Regex.Match(caps, name + @"=\(int\)(\d+)").Groups[1].ValueSpan);

    private Process StartLinuxPlayer(string player, string caps, string[] sink)
    {
        string[] decode = ["filesrc", "location=" + _path, "!", "decodebin", "!", "videoconvert", "!", "videoscale", "add-borders=false"];
        ProcessStartInfo start = new(player, ["-v", .. decode, "!", "videorate", "!", caps, "!", .. sink])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (sink[0] == "fdsink")
            start.ArgumentList[0] = "-q";
        Process process = new() { StartInfo = start };
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            process.Start();
            _process = process;
        }
        return process;
    }

    private void StopLinuxPlayer(Process process)
    {
        lock (_gate)
            _process = null;
        Kill(process);
        process.WaitForExit(2000);
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (InvalidOperationException) { }
    }

    private static void OnLinuxPlayerError(object sender, DataReceivedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.Data))
            App.Logger.WriteLine(LOG_IDENT, "GStreamer: " + e.Data);
    }

    private bool Present(ref byte[] pixels, int width, int height, double dueMs, CancellationToken token)
    {
        if (WaitHandle.WaitAny([token.WaitHandle, _consumed]) == 0)
            return false;
        _clock.Start();
        double wait = dueMs + _lateMs - _clock.Elapsed.TotalMilliseconds;
        if (wait < -ResyncLateMs)
            _lateMs -= wait;
        else if (wait > 0 && token.WaitHandle.WaitOne((int)Math.Ceiling(wait)))
            return false;
        byte[]? spare = Publish(pixels, width, height);
        pixels = spare?.Length == pixels.Length ? spare : new byte[pixels.Length];
        return true;
    }

    private byte[]? Publish(byte[] pixels, int width, int height)
    {
        lock (_gate)
        {
            byte[]? previous = _pixels;
            _pixels = _disposed ? null : pixels;
            _width = width;
            _height = height;
            _version++;
            return previous;
        }
    }

    private void ReleaseHandles()
    {
        _stop.Dispose();
        _consumed.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _pixels = null;
            _stop.Cancel();
            if (_process != null)
                Kill(_process);
            if (_finished)
                ReleaseHandles();
        }
        GC.SuppressFinalize(this);
    }
}
