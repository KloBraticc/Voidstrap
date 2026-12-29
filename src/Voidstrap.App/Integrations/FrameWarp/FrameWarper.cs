using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class FrameWarper : IDisposable
    {
        private const int GuardShare = 8;
        private const int RowWidth = 2;
        private const double FlowNoise = 0.09;
        private const double LiftSpread = 0.15;

        [StructLayout(LayoutKind.Sequential)]
        private struct CameraParams
        {
            public Vector4 Lens;
            public Vector4 Guess;
            public Vector4 Last;
            public Vector4 Full;
            public Vector4 Plate;
            public Vector4 Orbit;
            public Vector4 Drift;
        }

        private readonly MotionEstimator _motion;
        private readonly MotionGpu _gpu;
        private readonly CameraMotion _camera;
        private readonly FrameFill _fill;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11ComputeShader _depthShader;
        private readonly ID3D11ComputeShader _spreadShader;
        private readonly ID3D11ComputeShader _layerShader;
        private readonly ID3D11ComputeShader _frozenShader;
        private readonly ID3D11ComputeShader _rowShader;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _shrinkShader;
        private readonly ID3D11PixelShader _backdropShader;
        private readonly ID3D11PixelShader _maskShader;
        private readonly ID3D11RenderTargetView[] _maskTargets = new ID3D11RenderTargetView[2];
        private RenderImage? _frame;
        private RenderImage? _oldFrame;
        private GpuImage? _depth;
        private GpuImage? _oldDepth;
        private GpuImage? _spread;
        private GpuImage? _oldSpread;
        private GpuImage? _trace;
        private GpuImage? _oldTrace;
        private GpuImage? _plate;
        private GpuImage? _oldPlate;
        private GpuImage? _rows;
        private ID3D11Texture2D? _rowResult;
        private CameraParams _params;
        private Vector2 _scale;
        private int _fullWidth;

        public FrameWarper(ID3D11Device device, ID3D11DeviceContext context)
        {
            _motion = new MotionEstimator(device, context, false);
            _gpu = _motion.Gpu;
            _camera = new CameraMotion(_motion);
            _fill = new FrameFill(_gpu);
            _constants = device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<CameraParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                }
            );
            _depthShader = _gpu.Compute(WarpShaders.Layers, "CSDepth");
            _spreadShader = _gpu.Compute(WarpShaders.Layers, "CSSpread");
            _layerShader = _gpu.Compute(WarpShaders.Layers, "CSLayers");
            _frozenShader = _gpu.Compute(WarpShaders.Layers, "CSFrozen");
            _rowShader = _gpu.Compute(WarpShaders.Layers, "CSRows");
            _vertexShader = _gpu.Vertex(WarpShaders.Layers, "VSMain");
            _shrinkShader = _gpu.Pixel(WarpShaders.Layers, "PSShrink");
            _backdropShader = _gpu.Pixel(WarpShaders.Layers, "PSBackdrop");
            _maskShader = _gpu.Pixel(WarpShaders.Layers, "PSMasks");
        }

        public static int Guard(int size) => size / GuardShare;

        public DepthProfile Profile { get; } = new();

        public int LayerWidth => _frame!.Width;

        public int LayerHeight => _frame!.Height;

        public bool Busy { get; private set; }

        public void Resize(int width, int height, in WarpEffort effort)
        {
            Release();
            double shrink = Math.Max(1, Math.Sqrt((double)width * height / effort.LayerPixels));
            int layerWidth = (int)Math.Round(width / shrink), layerHeight = (int)Math.Round(height / shrink);
            _fullWidth = width;
            _scale = new Vector2(width / (float)layerWidth, height / (float)layerHeight);
            _motion.Resize(layerWidth, layerHeight, effort.WorkPixels);
            _camera.Resize();
            ID3D11Device device = _gpu.Device;
            int cellsX = _motion.Backward.Width, cellsY = _motion.Backward.Height;
            _frame = new RenderImage(device, layerWidth, layerHeight);
            _oldFrame = new RenderImage(device, layerWidth, layerHeight);
            _depth = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _oldDepth = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _spread = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _oldSpread = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _trace = new GpuImage(device, layerWidth, layerHeight, Format.R16G16B16A16_Float);
            _oldTrace = new GpuImage(device, layerWidth, layerHeight, Format.R16G16B16A16_Float);
            _plate = new GpuImage(device, layerWidth + Guard(layerWidth) * 2, layerHeight + Guard(layerHeight) * 2, Format.R8G8B8A8_UNorm);
            _oldPlate = new GpuImage(device, _plate.Width, _plate.Height, Format.R8G8B8A8_UNorm);
            _fill.Resize(layerWidth, layerHeight);
            _rows = new GpuImage(device, RowWidth, cellsY, Format.R32G32B32A32_Float);
            _rowResult = device.CreateTexture2D(
                new Texture2DDescription
                {
                    Width = RowWidth,
                    Height = (uint)cellsY,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.R32G32B32A32_Float,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    CPUAccessFlags = CpuAccessFlags.Read,
                }
            );
            _params.Full = new Vector4(layerWidth, layerHeight, 1f / layerWidth, 1f / layerHeight);
            _params.Plate = new Vector4(_plate.Width, _plate.Height, Guard(layerWidth), Guard(layerHeight));
            Reset();
        }

        public void Reset()
        {
            _motion.Reset();
            Profile.Reset();
            Busy = false;
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[_depth!, _spread!, _trace!, _plate!, _camera.Frozen])
                _gpu.Context.ClearUnorderedAccessView(image.Write, new Color4(0, 0, 0, 0));
        }

        public bool Push(ID3D11ShaderResourceView captured, int left, int top, float focal, in CameraHint hint, bool search, float probe, WarpLayers layers)
        {
            (_frame, _oldFrame) = (_oldFrame, _frame);
            BeginDraw();
            _gpu.SetParams(_motion.CurrentLuma, _motion.Backward, new Vector4(_scale, left, top));
            _gpu.Context.OMSetRenderTargets(_frame!.Target);
            Draw(_shrinkShader, _frame.Width, _frame.Height, captured);
            _gpu.SetPixelInputs();
            SetCamera(
                focal * _frame.Width / _fullWidth,
                new Vector4(hint.Turn, Strength(hint.Along)),
                new Vector4(Strength(hint.Across), Strength(LiftSpread), (float)hint.Lift, Strength(hint.SureAlong)),
                new Vector4(hint.Orbit, Strength(hint.SureAcross)),
                new Vector4(hint.Drift, Strength(hint.Slack))
            );
            _gpu.BeginCompute();
            _gpu.Context.CSSetConstantBuffer(1, _constants);
            if (!_motion.Push(_frame.Read, hint.Along > 0 ? _camera.Foresee(_spread!) : null))
                return false;
            _gpu.BeginCompute();
            _camera.Estimate(_spread!, search);
            if (probe > 0)
                _camera.Probe(probe);
            GpuImage flow = _motion.Backward, luma = _motion.CurrentLuma;
            (_depth, _oldDepth) = (_oldDepth, _depth);
            (_spread, _oldSpread) = (_oldSpread, _spread);
            (_trace, _oldTrace) = (_oldTrace, _trace);
            (_plate, _oldPlate) = (_oldPlate, _plate);
            _gpu.SetParams(luma, flow, default);
            _gpu.Run(_depthShader, _depth!, null, 8, flow.Read, _camera.Tensor.Read, _camera.Fit.Read, _oldDepth!.Read, _camera.Frozen.Read);
            _camera.Refine(_depth!);
            _gpu.SetParams(luma, flow, default);
            _gpu.Run(_spreadShader, _spread!, null, 8, _depth!.Read, luma.Read, _camera.Fit.Read);
            _gpu.Run(_layerShader, _plate!, _trace, 8, _frame.Read, _oldFrame!.Read, _oldPlate!.Read, _oldTrace!.Read, _camera.Fit.Read, _spread!.Read);
            _gpu.Run(_frozenShader, _camera.Frozen, null, 8, _trace!.Read);
            _gpu.Dispatch(_rowShader, _rows!, null, 1, (_rows!.Height + 7) / 8, _spread.Read, _camera.Frozen.Read);
            _fill.Run(_plate!);
            _gpu.EndCompute();
            BeginDraw();
            _gpu.Context.OMSetRenderTargets(layers.Fill.Target);
            Draw(_fill.Shader, FrameFill.Size(_frame.Width), FrameFill.Size(_frame.Height), _fill.Read!);
            _gpu.SetParams(luma, flow, default);
            _gpu.Context.OMSetRenderTargets(layers.Backdrop.Target);
            Draw(_backdropShader, _plate!.Width, _plate.Height, _frame.Read, _plate.Read);
            (_maskTargets[0], _maskTargets[1]) = (layers.World.Target, layers.Front.Target);
            _gpu.Context.OMSetRenderTargets(_maskTargets);
            Draw(_maskShader, _frame.Width, _frame.Height, _frame.Read, _plate.Read, _trace.Read);
            _gpu.SetPixelInputs();
            layers.Present();
            _gpu.Context.CopyResource(_rowResult!, _rows.Texture);
            _camera.Publish(probe > 0);
            Busy = true;
            return true;
        }

        public unsafe bool TryFinish(float focal, out CameraFit fit)
        {
            fit = default;
            if (!Busy || !_camera.TryRead(out fit))
                return false;
            Busy = false;
            MappedSubresource data = _gpu.Context.Map(_rowResult!, 0, MapMode.Read);
            int stride = (int)data.RowPitch / sizeof(float);
            Profile.Read(new ReadOnlySpan<float>((void*)data.DataPointer, stride * _rows!.Height), stride, _rows.Height, _fullWidth / focal);
            _gpu.Context.Unmap(_rowResult!, 0);
            return true;
        }

        public void Dispose()
        {
            Release();
            _camera.Dispose();
            _fill.Dispose();
            _constants.Dispose();
            _motion.Dispose();
        }

        private void BeginDraw()
        {
            _gpu.BeginDraw();
            _gpu.Context.PSSetConstantBuffer(1, _constants);
            _gpu.Context.OMSetBlendState(null);
            _gpu.Context.IASetInputLayout(null);
            _gpu.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _gpu.Context.VSSetShader(_vertexShader);
        }

        private void Draw(ID3D11PixelShader shader, int width, int height, params ReadOnlySpan<ID3D11ShaderResourceView?> inputs)
        {
            _gpu.SetPixelInputs(inputs);
            _gpu.Context.RSSetViewport(new Viewport(0, 0, width, height, 0, 1));
            _gpu.Context.PSSetShader(shader);
            _gpu.Context.Draw(3, 0);
        }

        private void SetCamera(float focal, Vector4 guess, Vector4 last, Vector4 orbit, Vector4 drift)
        {
            float scale = _motion.FlowScale.X;
            _params.Lens = new Vector4(focal / scale, focal, 1 / scale, 0);
            _params.Guess = guess;
            _params.Last = last;
            _params.Orbit = orbit;
            _params.Drift = drift;
            _gpu.Context.UpdateSubresource(_params, _constants);
        }

        private static float Strength(double spread) => spread > 0 ? (float)(CameraFit.Crowd * FlowNoise / (spread * spread)) : 0;

        private void Release()
        {
            _frame?.Dispose();
            _oldFrame?.Dispose();
            _rows?.Dispose();
            _rowResult?.Dispose();
            foreach (GpuImage? image in (ReadOnlySpan<GpuImage?>)[_depth, _oldDepth, _spread, _oldSpread, _trace, _oldTrace, _plate, _oldPlate])
                image?.Dispose();
        }
    }
}
