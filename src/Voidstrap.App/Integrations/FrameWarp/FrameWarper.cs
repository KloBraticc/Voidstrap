using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.FrameGeneration;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class FrameWarper : IDisposable
    {
        private const int GuardShare = 8;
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
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11ComputeShader _depthShader;
        private readonly ID3D11ComputeShader _spreadShader;
        private readonly ID3D11ComputeShader _layerShader;
        private readonly ID3D11ComputeShader _frozenShader;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _worldShader;
        private readonly ID3D11PixelShader _frontShader;
        private GpuImage? _depth;
        private GpuImage? _oldDepth;
        private GpuImage? _spread;
        private GpuImage? _oldSpread;
        private GpuImage? _trace;
        private GpuImage? _oldTrace;
        private GpuImage? _plate;
        private GpuImage? _oldPlate;
        private CameraParams _params;
        private int _width;
        private int _height;

        public FrameWarper(ID3D11Device device, ID3D11DeviceContext context)
        {
            _motion = new MotionEstimator(device, context, false);
            _gpu = _motion.Gpu;
            _camera = new CameraMotion(_motion);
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
            _vertexShader = _gpu.Vertex(WarpShaders.Layers, "VSMain");
            _worldShader = _gpu.Pixel(WarpShaders.Layers, "PSWorld");
            _frontShader = _gpu.Pixel(WarpShaders.Layers, "PSFront");
        }

        public static int Guard(int size) => size / GuardShare;

        public bool Busy { get; private set; }

        public void Resize(int width, int height, int workPixels)
        {
            Release();
            _width = width;
            _height = height;
            _motion.Resize(width, height, workPixels);
            _camera.Resize();
            ID3D11Device device = _gpu.Device;
            int cellsX = _motion.Backward.Width, cellsY = _motion.Backward.Height;
            _depth = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _oldDepth = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _spread = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _oldSpread = new GpuImage(device, cellsX, cellsY, Format.R16G16_Float);
            _trace = new GpuImage(device, width, height, Format.R16G16B16A16_Float);
            _oldTrace = new GpuImage(device, width, height, Format.R16G16B16A16_Float);
            _plate = new GpuImage(device, width + Guard(width) * 2, height + Guard(height) * 2, Format.R8G8B8A8_UNorm);
            _oldPlate = new GpuImage(device, _plate.Width, _plate.Height, Format.R8G8B8A8_UNorm);
            _params.Full = new Vector4(width, height, 1f / width, 1f / height);
            _params.Plate = new Vector4(_plate.Width, _plate.Height, Guard(width), Guard(height));
            Reset();
        }

        public void Reset()
        {
            _motion.Reset();
            Busy = false;
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[_depth!, _spread!, _trace!, _plate!, _camera.Frozen])
                _gpu.Context.ClearUnorderedAccessView(image.Write, new Color4(0, 0, 0, 0));
        }

        public bool Push(ID3D11ShaderResourceView? previous, ID3D11ShaderResourceView current, float focal, in CameraHint hint, bool search, float probe)
        {
            bool ready = _motion.Push(current);
            if (!ready || previous == null)
                return false;
            SetCamera(
                focal,
                new Vector4(hint.Turn, Strength(hint.Along)),
                new Vector4(Strength(hint.Across), Strength(LiftSpread), (float)hint.Lift, 0),
                hint.Orbit,
                new Vector4(hint.Drift, Strength(hint.Slack))
            );
            _gpu.BeginCompute();
            _gpu.Context.CSSetConstantBuffer(1, _constants);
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
            _gpu.Run(_layerShader, _plate!, _trace, 8, current, previous, _oldPlate!.Read, _oldTrace!.Read, _camera.Fit.Read, _spread!.Read);
            _gpu.Run(_frozenShader, _camera.Frozen, null, 8, _trace!.Read);
            _gpu.EndCompute();
            _camera.Publish(probe > 0);
            Busy = true;
            return true;
        }

        public bool TryFinish(out CameraFit fit)
        {
            fit = default;
            if (!Busy || !_camera.TryRead(out fit))
                return false;
            Busy = false;
            return true;
        }

        public void Render(ID3D11ShaderResourceView frame, float focal, Vector3 shift, Vector3 orbit, Vector4 newer, WarpPicture picture)
        {
            SetCamera(focal, new Vector4(-shift, 0), new Vector4(shift, 0), orbit, newer);
            _gpu.SetParams(_motion.CurrentLuma, _motion.Backward, default);
            _gpu.BeginDraw();
            _gpu.Context.PSSetConstantBuffer(1, _constants);
            _gpu.Context.OMSetBlendState(null);
            _gpu.Context.IASetInputLayout(null);
            _gpu.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _gpu.Context.VSSetShader(_vertexShader);
            Draw(_worldShader, picture.World.Target, _plate!.Width, _plate.Height, frame);
            Draw(_frontShader, picture.Front.Target, _width, _height, frame);
            _gpu.SetPixelInputs();
        }

        public void Dispose()
        {
            Release();
            _camera.Dispose();
            _constants.Dispose();
            _motion.Dispose();
        }

        private void Draw(ID3D11PixelShader shader, ID3D11RenderTargetView target, int width, int height, ID3D11ShaderResourceView frame)
        {
            _gpu.Context.OMSetRenderTargets(target);
            _gpu.SetPixelInputs(frame, _plate!.Read, _trace!.Read, _spread!.Read);
            _gpu.Context.RSSetViewport(new Viewport(0, 0, width, height, 0, 1));
            _gpu.Context.PSSetShader(shader);
            _gpu.Context.Draw(3, 0);
        }

        private void SetCamera(float focal, Vector4 guess, Vector4 last, Vector3 orbit, Vector4 drift)
        {
            float scale = _motion.FlowScale.X;
            _params.Lens = new Vector4(focal / scale, focal, 1 / scale, 0);
            _params.Guess = guess;
            _params.Last = last;
            _params.Orbit = new Vector4(orbit, 0);
            _params.Drift = drift;
            _gpu.Context.UpdateSubresource(_params, _constants);
        }

        private static float Strength(double spread) => spread > 0 ? (float)(CameraFit.Crowd * FlowNoise / (spread * spread)) : 0;

        private void Release()
        {
            foreach (GpuImage? image in (ReadOnlySpan<GpuImage?>)[_depth, _oldDepth, _spread, _oldSpread, _trace, _oldTrace, _plate, _oldPlate])
                image?.Dispose();
        }
    }
}
