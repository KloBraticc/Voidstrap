using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Voidstrap.Integrations.Overlays;

internal sealed class HomepageVideoDecoder : IDisposable
{
    private readonly record struct QueuedFrame(IMFSample Sample, double DueMs);

    private const string LOG_IDENT = "HomepageVideoDecoder";
    private const int QueueDepth = 3;
    private const double ResyncLateMs = 250;
    private const int IdleWaitMs = 500;
    private const int MaxStages = 8;
    private static readonly Lazy<bool> MediaFoundation = new(StartMediaFoundation);

    private readonly IMFDXGIDeviceManager? _manager;
    private readonly IMFSourceReader _reader;
    private readonly ID3D11Texture2D _texture;
    private readonly int _stride;
    private readonly Thread _thread;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _consumed = new(false);
    private readonly Lock _gate = new();
    private readonly Queue<QueuedFrame> _queue = new();
    private readonly Stopwatch _clock = new();
    private double _lateMs;
    private volatile bool _failed;

    public HomepageVideoDecoder(ID3D11Device device, string path, bool hardware)
    {
        _ = MediaFoundation.Value;
        try
        {
            if (hardware)
            {
                using (ID3D11Multithread multithread = device.QueryInterface<ID3D11Multithread>())
                    multithread.SetMultithreadProtected(true);
                _manager = MediaFactory.MFCreateDXGIDeviceManager();
                _manager.ResetDevice(device).CheckError();
            }
            using (IMFAttributes attributes = MediaFactory.MFCreateAttributes(3))
            {
                if (_manager != null)
                {
                    attributes.Set(SourceReaderAttributeKeys.D3DManager, _manager);
                    attributes.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, true);
                    attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, true);
                }
                else
                {
                    attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, true);
                }
                _reader = MediaFactory.MFCreateSourceReaderFromURL(path, attributes);
            }
            _reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            _reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            using (IMFMediaType type = MediaFactory.MFCreateMediaType())
            {
                type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                type.Set(MediaTypeAttributeKeys.Subtype, hardware ? VideoFormatGuids.Argb32 : VideoFormatGuids.Rgb32);
                _reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
            }
            if (hardware)
                KeepEveryFrame(_reader);
            using (IMFMediaType current = _reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                ulong size = current.GetUInt64(MediaTypeAttributeKeys.FrameSize);
                Width = (int)(size >> 32);
                Height = (int)(size & uint.MaxValue);
                _stride = hardware ? 0 : (int)current.GetUInt32(MediaTypeAttributeKeys.DefaultStride);
            }
            _texture = device.CreateTexture2D(
                new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.ShaderResource)
            );
            View = device.CreateShaderResourceView(_texture);
        }
        catch
        {
            _texture?.Dispose();
            _reader?.Dispose();
            _manager?.Dispose();
            throw;
        }
        _thread = new Thread(Decode)
        {
            IsBackground = true,
            Name = "Homepage Video Decode",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    public int Width { get; }

    public int Height { get; }

    public ID3D11ShaderResourceView View { get; }

    public bool IsHardware => _manager != null;

    public bool Failed => _failed;

    private static bool StartMediaFoundation()
    {
        MediaFactory.MFStartup(false).CheckError();
        return true;
    }

    private static void KeepEveryFrame(IMFSourceReader reader)
    {
        using IMFSourceReaderEx? stages = reader.QueryInterfaceOrNull<IMFSourceReaderEx>();
        for (int index = 0; stages != null && index < MaxStages; index++)
        {
            if (stages.GetTransformForStream((int)SourceReaderIndex.FirstVideoStream, index, out Guid category, out IMFTransform stage).Failure)
                return;
            using (stage)
            {
                if (category != TransformCategoryGuids.VideoProcessor)
                    continue;
                using IMFAttributes attributes = stage.Attributes;
                attributes.Set(MediaAttributeKeys.XvpDisableFrcGuid, true);
                return;
            }
        }
    }

    private void Decode()
    {
        CancellationToken token = _stop.SafeToken();
        double loop = 0;
        double due = 0;
        long first = -1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                bool full;
                lock (_gate)
                    full = _queue.Count >= QueueDepth;
                if (full)
                {
                    _consumed.WaitOne(IdleWaitMs);
                    continue;
                }

                IMFSample? sample = _reader.ReadSample(
                    SourceReaderIndex.FirstVideoStream,
                    0,
                    out _,
                    out SourceReaderFlag flags,
                    out long timestamp
                );
                bool ended = (flags & SourceReaderFlag.EndOfStream) != 0;
                if ((flags & SourceReaderFlag.Error) != 0 || ended && first < 0)
                {
                    sample?.Dispose();
                    throw new InvalidDataException("the video produced no frames");
                }
                if (ended)
                {
                    sample?.Dispose();
                    loop = due;
                    first = -1;
                    _reader.SetCurrentPosition(0);
                    continue;
                }
                if (sample == null)
                    continue;
                if (first < 0)
                    first = timestamp;
                double start = loop + (timestamp - first) / 10000.0;
                due = start + Math.Max(sample.SampleDuration, 1) / 10000.0;
                lock (_gate)
                {
                    _clock.Start();
                    _queue.Enqueue(new QueuedFrame(sample, start));
                }
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"{(IsHardware ? "Hardware" : "Software")} video decoding stopped: {ex.Message}");
            _failed = true;
        }
        catch { }
    }

    public bool Update(ID3D11DeviceContext context)
    {
        IMFSample? next = null;
        lock (_gate)
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            while (_queue.TryPeek(out QueuedFrame frame) && frame.DueMs + _lateMs <= now)
            {
                _queue.Dequeue();
                next?.Dispose();
                next = frame.Sample;
                if (now - (frame.DueMs + _lateMs) > ResyncLateMs)
                    _lateMs = now - frame.DueMs;
            }
        }
        if (next == null)
            return false;
        _consumed.Set();
        using (next)
            Copy(next, context);
        return true;
    }

    private void Copy(IMFSample sample, ID3D11DeviceContext context)
    {
        if (IsHardware)
        {
            using IMFMediaBuffer buffer = sample.GetBufferByIndex(0);
            using IMFDXGIBuffer surface = buffer.QueryInterface<IMFDXGIBuffer>();
            using ID3D11Texture2D source = new(surface.GetResource(typeof(ID3D11Texture2D).GUID));
            context.CopySubresourceRegion(_texture, 0, 0, 0, 0, source, surface.SubresourceIndex, new Vortice.Mathematics.Box(0, 0, 0, Width, Height, 1));
            return;
        }
        using IMFMediaBuffer memory = sample.ConvertToContiguousBuffer();
        memory.Lock(out IntPtr pixels, out _, out _);
        try
        {
            if (_stride > 0)
            {
                context.UpdateSubresource(_texture, 0, null, pixels, (uint)_stride, 0);
                return;
            }
            int stride = -_stride;
            for (int row = 0; row < Height; row++)
                context.UpdateSubresource(
                    _texture,
                    0,
                    new Vortice.Mathematics.Box(0, row, 0, Width, row + 1, 1),
                    pixels + (Height - 1 - row) * stride,
                    (uint)stride,
                    0
                );
        }
        finally
        {
            memory.Unlock();
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested)
            return;
        _stop.Cancel();
        _consumed.Set();
        _thread.Join();
        while (_queue.TryDequeue(out QueuedFrame frame))
            frame.Sample.Dispose();
        _reader.Dispose();
        View.Dispose();
        _texture.Dispose();
        _manager?.Dispose();
        _consumed.Dispose();
        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
