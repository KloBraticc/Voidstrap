using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.Overlays;

internal sealed class HomepageBackgroundRenderer : IDisposable
{
    private const int BaseTile = 8;
    private const long MissingMediaRetryMs = 1000;

    private static readonly string[] Passes = ["PSTiles", "PSVotes", "PSPages", "PSFades", "PSPatches", "PSCompose"];
    private static readonly ID3D11ShaderResourceView[] NoViews = new ID3D11ShaderResourceView[7];

    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public Vector4 Frame;
        public Vector4 Grid;
        public Vector4 First;
        public Vector4 Second;
        public Vector4 Layout;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader[] _shaders;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _parameters;
    private readonly RenderImage _votes;
    private readonly RenderImage _pages;
    private RenderImage? _tiles;
    private RenderImage? _patches;
    private RenderImage? _fades;

    private HomepageBackgroundSettings _settings;
    private HomepageBackgroundMedia? _media;
    private HomepageVideoDecoder? _video;
    private ID3D11Texture2D? _mediaTexture;
    private ID3D11ShaderResourceView? _mediaView;
    private string _mediaPath = "";
    private long _mediaRetryAt;
    private long _mediaVersion;
    private int _requestedWidth;
    private int _requestedHeight;
    private int _mediaWidth;
    private int _mediaHeight;
    private bool _mediaChanged;

    public HomepageBackgroundRenderer(ID3D11Device device, ID3D11DeviceContext context)
    {
        _device = device;
        _context = context;
        _vertexShader = device.CreateVertexShader(OverlayShaderCompiler.Compile(OverlayShaders.Source, "VSMain", "vs_4_0"));
        _shaders = [.. Passes.Select(pass => device.CreatePixelShader(OverlayShaderCompiler.Compile(HomepageShader.Direct3D, pass, "ps_4_0")))];
        _sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
        _parameters = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Parameters>(), BindFlags.ConstantBuffer));
        _votes = new RenderImage(device, HomepageShader.VoteColumns, HomepageShader.VoteRows, Format.R8G8B8A8_UNorm);
        _pages = new RenderImage(device, 2, 1, Format.R8G8B8A8_UNorm);
    }

    public static void Prepare() => Parallel.ForEach(Passes, pass => OverlayShaderCompiler.Compile(HomepageShader.Direct3D, pass, "ps_4_0"));

    public bool IsAnimated => _video != null || _media?.IsAnimated == true;

    public bool Update(int width, int height)
    {
        const string LOG_IDENT = "HomepageBackgroundRenderer::Update";
        HomepageBackgroundSettings settings = HomepageBackgroundSettings.Read();
        bool changed = settings != _settings;
        _settings = settings;
        try
        {
            SelectMedia(settings.MediaPath, width, height);
            changed |= ReadMedia();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The background media failed, continuing without it: " + ex.Message);
            ReleaseMedia();
            _mediaPath = settings.MediaPath;
            _mediaRetryAt = long.MaxValue;
            changed = true;
        }
        return changed;
    }

    public void Render(ID3D11ShaderResourceView source, ID3D11RenderTargetView target, int width, int height)
    {
        int tile = BaseTile * Math.Max(1, (int)MathF.Round(height / 1080f));
        int columns = (width + tile - 1) / tile;
        int rows = (height + tile - 1) / tile;
        if (_tiles?.Width != columns || _tiles.Height != rows)
            Resize(columns, rows);

        _context.UpdateSubresource(DescribeFrame(width, height, columns, rows, tile), _parameters);
        _context.VSSetShader(_vertexShader);
        _context.PSSetConstantBuffer(0, _parameters);
        _context.PSSetSampler(0, _sampler);
        _context.IASetInputLayout(null);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        Draw("PSTiles", _tiles!.Target, columns, rows, source);
        Draw("PSVotes", _votes.Target, _votes.Width, _votes.Height, null, _tiles.Read);
        Draw("PSPages", _pages.Target, _pages.Width, _pages.Height, null, null, _votes.Read);
        Draw("PSFades", _fades!.Target, 1, rows, null, _tiles.Read, null, _pages.Read);
        Draw("PSPatches", _patches!.Target, columns, rows, null, _tiles.Read, null, _pages.Read, _fades.Read);
        Draw("PSCompose", target, width, height, source, null, null, _pages.Read, null, _patches.Read, _mediaView);
    }

    private void Resize(int columns, int rows)
    {
        ReleaseGrid();
        _tiles = new RenderImage(_device, columns, rows, Format.R8G8B8A8_UNorm);
        _patches = new RenderImage(_device, columns, rows, Format.R8G8B8A8_UNorm);
        _fades = new RenderImage(_device, 1, rows, Format.R16G16B16A16_Float);
    }

    private Parameters DescribeFrame(int width, int height, int columns, int rows, int tile)
    {
        bool media = _mediaView != null;
        float mediaAspect = media ? (float)_mediaWidth / _mediaHeight : 1f;
        float aspect = (float)width / height;
        float angle = (float)(_settings.Angle * Math.PI / 180.0);
        return new Parameters
        {
            Frame = new Vector4(width, height, 0f, 0f),
            Grid = new Vector4(columns, rows, tile, 0f),
            First = ToVector(_settings.First, media ? 2f : _settings.Mode == "Gradient" ? 1f : 0f),
            Second = ToVector(_settings.Second, _video != null ? 1f : 0f),
            Layout = media
                ? new Vector4(Math.Min(1f, aspect / mediaAspect), Math.Min(1f, mediaAspect / aspect), 1f / _mediaWidth, 1f / _mediaHeight)
                : new Vector4(MathF.Cos(angle), MathF.Sin(angle), 0f, 0f),
        };
    }

    private static Vector4 ToVector(uint color, float alpha) =>
        new((color >> 16 & 255) / 255f, (color >> 8 & 255) / 255f, (color & 255) / 255f, alpha);

    private void Draw(string pass, ID3D11RenderTargetView target, int width, int height, params ReadOnlySpan<ID3D11ShaderResourceView?> inputs)
    {
        _context.PSSetShaderResources(0, NoViews);
        _context.OMSetRenderTargets(target);
        _context.RSSetViewport(new Viewport(0, 0, width, height, 0, 1));
        _context.PSSetShader(_shaders[Array.IndexOf(Passes, pass)]);
        for (int slot = 0; slot < inputs.Length; slot++)
            if (inputs[slot] is { } input)
                _context.PSSetShaderResource((uint)slot, input);
        _context.Draw(3, 0);
        _context.PSSetShaderResources(0, NoViews);
    }

    private void SelectMedia(string path, int width, int height)
    {
        bool grown = _media is { IsReduced: true } && (width > _requestedWidth || height > _requestedHeight);
        if (path == _mediaPath && !grown && (path.Length == 0 || _media != null || _video != null))
            return;
        if (path != _mediaPath)
            _mediaRetryAt = 0;
        long now = Environment.TickCount64;
        if (now < _mediaRetryAt)
            return;
        _mediaRetryAt = now + MissingMediaRetryMs;
        ReleaseMedia();
        _mediaPath = path;
        if (path.Length == 0 || !File.Exists(path))
            return;
        if (OverlaySettings.IsHomepageVideo(path))
        {
            using ID3D11VideoDevice? decoder = _device.QueryInterfaceOrNull<ID3D11VideoDevice>();
            OpenVideo(decoder != null);
            return;
        }
        _requestedWidth = width;
        _requestedHeight = height;
        _media = new HomepageBackgroundMedia(path, width, height);
    }

    private void OpenVideo(bool hardware)
    {
        const string LOG_IDENT = "HomepageBackgroundRenderer::OpenVideo";
        try
        {
            _video = new HomepageVideoDecoder(_device, _mediaPath, hardware);
        }
        catch (Exception ex) when (hardware)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The video cannot be decoded on the GPU: " + ex.Message);
            _video = new HomepageVideoDecoder(_device, _mediaPath, false);
        }
        _mediaWidth = _video.Width;
        _mediaHeight = _video.Height;
        App.Logger.WriteLine(LOG_IDENT, $"The background video plays at {_mediaWidth}x{_mediaHeight}, GPU decoding {_video.IsHardware}");
    }

    private bool ReadMedia()
    {
        if (_video is { Failed: true, IsHardware: var hardware })
        {
            string path = _mediaPath;
            ReleaseMedia();
            if (!hardware)
                throw new InvalidDataException("the video format is not supported");
            _mediaPath = path;
            OpenVideo(false);
        }
        if (_video != null)
        {
            if (!_video.Update(_context))
                return false;
            _mediaView = _video.View;
            return true;
        }
        _mediaChanged = false;
        _media?.TryReadFrame(_mediaVersion, Upload);
        return _mediaChanged;
    }

    private unsafe void Upload(byte[] pixels, int width, int height, long version)
    {
        if (_mediaTexture == null || width != _mediaWidth || height != _mediaHeight)
        {
            _mediaView?.Dispose();
            _mediaTexture?.Dispose();
            _mediaTexture = _device.CreateTexture2D(
                new Texture2DDescription(
                    Format.B8G8R8A8_UNorm,
                    (uint)width,
                    (uint)height,
                    1,
                    1,
                    BindFlags.ShaderResource,
                    ResourceUsage.Dynamic,
                    CpuAccessFlags.Write
                )
            );
            _mediaView = _device.CreateShaderResourceView(_mediaTexture);
            _mediaWidth = width;
            _mediaHeight = height;
        }
        MappedSubresource mapped = _context.Map(_mediaTexture, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            for (int y = 0; y < height; y++)
                pixels.AsSpan(y * width * 4, width * 4).CopyTo(new Span<byte>((byte*)mapped.DataPointer + (long)y * mapped.RowPitch, width * 4));
        }
        finally
        {
            _context.Unmap(_mediaTexture, 0);
        }
        _mediaVersion = version;
        _mediaChanged = true;
    }

    private void ReleaseMedia()
    {
        if (_video == null)
            _mediaView?.Dispose();
        _mediaView = null;
        _video?.Dispose();
        _video = null;
        _media?.Dispose();
        _media = null;
        _mediaTexture?.Dispose();
        _mediaTexture = null;
        _mediaPath = "";
        _mediaVersion = 0;
        _mediaWidth = 0;
        _mediaHeight = 0;
    }

    private void ReleaseGrid()
    {
        _tiles?.Dispose();
        _patches?.Dispose();
        _fades?.Dispose();
    }

    public void Dispose()
    {
        _context.PSSetShaderResources(0, NoViews);
        _context.PSSetShader(null);
        ReleaseMedia();
        ReleaseGrid();
        _votes.Dispose();
        _pages.Dispose();
        _parameters.Dispose();
        _sampler.Dispose();
        foreach (ID3D11PixelShader shader in _shaders)
            shader.Dispose();
        _vertexShader.Dispose();
    }
}
