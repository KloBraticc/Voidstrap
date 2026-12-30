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
        private const double FlowNoise = 0.09;
        private const double LiftSpread = 0.15;
        private const float CutCost = 3;
        private const float NearOrbit = 0.1f;
        private static readonly int[] PlaneStrides = [0, 6, 2];

        [StructLayout(LayoutKind.Sequential)]
        private struct CameraParams
        {
            public Vector4 Lens;
            public Vector4 Guess;
            public Vector4 Last;
            public Vector4 Full;
            public Vector4 Orbit;
            public Vector4 Drift;
            public Vector4 Beyond;
            public Vector4 Widening;
        }

        private readonly MotionEstimator _motion;
        private readonly MotionGpu _gpu;
        private readonly CameraMotion _camera;
        private readonly FrameMatte _matte;
        private readonly FrameFill _fill;
        private readonly PanelFinder _panels;
        private readonly HudLayer _hud;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11ComputeShader _depthShader;
        private readonly ID3D11ComputeShader _planeShader;
        private readonly ID3D11ComputeShader _spreadShader;
        private readonly ID3D11ComputeShader _plateShader;
        private readonly ID3D11ComputeShader _frozenShader;
        private readonly ID3D11ComputeShader _aroundShader;
        private readonly ID3D11ComputeShader _calmShader;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _shrinkShader;
        private RenderImage? _frame;
        private WarpView? _view;
        private GpuImage? _depth;
        private GpuImage? _oldDepth;
        private GpuImage? _planes;
        private GpuImage? _oldPlanes;
        private GpuImage? _habit;
        private GpuImage? _oldHabit;
        private GpuImage? _around;
        private CameraParams _params;
        private Vector2 _scale;
        private int _fullWidth;
        private int _fullHeight;
        private int _rimX;
        private int _rimY;

        public FrameWarper(ID3D11Device device, ID3D11DeviceContext context)
        {
            _motion = new MotionEstimator(device, context, false) { Faint = true };
            _gpu = _motion.Gpu;
            _camera = new CameraMotion(_motion);
            _matte = new FrameMatte(_gpu);
            _fill = new FrameFill(_gpu);
            _panels = new PanelFinder(_gpu);
            _hud = new HudLayer(_gpu);
            _constants = device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<CameraParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                }
            );
            _depthShader = _gpu.Compute(DepthShaders.Source, "CSDepth");
            _planeShader = _gpu.Compute(DepthShaders.Source, "CSPlane");
            _spreadShader = _gpu.Compute(DepthShaders.Source, "CSSpread");
            _plateShader = _gpu.Compute(WarpShaders.Layers, "CSPlate");
            _frozenShader = _gpu.Compute(WarpShaders.Layers, "CSFrozen");
            _aroundShader = _gpu.Compute(WarpShaders.Layers, "CSAround");
            _calmShader = _gpu.Compute(WarpShaders.Layers, "CSCalm");
            _vertexShader = _gpu.Vertex(WarpShaders.Layers, "VSMain");
            _shrinkShader = _gpu.Pixel(WarpShaders.Layers, "PSShrink");
        }

        public MotionGpu Gpu => _gpu;

        public Vector2 Cells => new(_motion.FlowScale.Z, _motion.FlowScale.W);

        public Vector2 FlowPixels => new Vector2(_motion.FlowScale.X, _motion.FlowScale.Y) * _scale;

        public int LayerWidth => _frame!.Width;

        public int LayerHeight => _frame!.Height;

        public bool Busy { get; private set; }

        public void Resize(int width, int height, in WarpEffort effort)
        {
            Release();
            double shrink = Math.Max(1, Math.Sqrt((double)width * height / effort.LayerPixels));
            int layerWidth = (int)Math.Round(width / shrink), layerHeight = (int)Math.Round(height / shrink);
            (_fullWidth, _fullHeight) = (width, height);
            _scale = new Vector2(width / (float)layerWidth, height / (float)layerHeight);
            _motion.Resize(layerWidth, layerHeight, effort.WorkPixels);
            _camera.Resize();
            _matte.Resize(layerWidth, layerHeight, _motion.Backward.Width, _motion.Backward.Height);
            _rimX = layerWidth / 16 * 4;
            _rimY = layerHeight / 32 * 4;
            _fill.Resize(layerWidth + _rimX * 2, layerHeight + _rimY * 2);
            _panels.Resize(layerWidth, layerHeight);
            _hud.Resize(width, height, layerWidth, layerHeight);
            ID3D11Device device = _gpu.Device;
            _frame = new RenderImage(device, layerWidth, layerHeight);
            _planes = new GpuImage(device, _motion.Backward.Width, _motion.Backward.Height, Format.R16G16B16A16_Float);
            _oldPlanes = new GpuImage(device, _motion.Backward.Width, _motion.Backward.Height, Format.R16G16B16A16_Float);
            _depth = new GpuImage(device, _motion.Backward.Width, _motion.Backward.Height, Format.R16G16_Float);
            _oldDepth = new GpuImage(device, _motion.Backward.Width, _motion.Backward.Height, Format.R16G16_Float);
            _habit = new GpuImage(device, _motion.Backward.Width, _motion.Backward.Height, Format.R16G16_Float);
            _oldHabit = new GpuImage(device, _motion.Backward.Width, _motion.Backward.Height, Format.R16G16_Float);
            _around = new GpuImage(device, WarpView.Sights, 4, Format.R16_Float);
            _params.Full = new Vector4(layerWidth, layerHeight, 1f / layerWidth, 1f / layerHeight);
            _params.Beyond = new Vector4(_rimX, _rimY, 1f / (layerWidth + _rimX * 2), 1f / (layerHeight + _rimY * 2));
            Reset();
        }

        public WarpView CreateView() => new(_gpu.Device, _fullWidth, _fullHeight, LayerWidth, LayerHeight, _rimX, _rimY, _motion.Backward.Width, _motion.Backward.Height);

        public void Reset()
        {
            _motion.Reset();
            _camera.Reset();
            _matte.Reset();
            _panels.Reset();
            Busy = false;
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[_depth!, _habit!, _oldHabit!, _camera.Frozen])
                _gpu.Context.ClearUnorderedAccessView(image.Write, new Color4(0, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(_planes!.Write, new Color4(1, 0, 0, 0));
        }

        public void Clear(WarpView view)
        {
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[view.Matte, view.Near, view.Flow, view.Plate, view.Fill, view.Around])
                _gpu.Context.ClearUnorderedAccessView(image.Write, new Color4(0, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(view.Clean.Write, new Color4(0, 0, 0, 1));
        }

        public bool Push(in WarpPicture captured, float focal, in CameraHint hint, bool search, float probe, WarpView view, WarpView old)
        {
            _gpu.BeginDraw();
            _gpu.Context.OMSetBlendState(null);
            _gpu.Context.IASetInputLayout(null);
            _gpu.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _gpu.Context.VSSetShader(_vertexShader);
            _gpu.SetParams(_motion.CurrentLuma, _motion.Backward, new Vector4(_scale, captured.Left, captured.Top));
            _gpu.Context.OMSetRenderTargets(_frame!.Target);
            _gpu.SetPixelInputs(captured.Image);
            _gpu.Context.RSSetViewport(new Viewport(0, 0, _frame.Width, _frame.Height, 0, 1));
            _gpu.Context.PSSetShader(_shrinkShader);
            _gpu.Context.Draw(3, 0);
            _gpu.SetPixelInputs();
            SetCamera(
                focal * _frame.Width / _fullWidth,
                new Vector4(hint.Turn, Strength(hint.Along)),
                new Vector4(Strength(hint.Across), Strength(LiftSpread), (float)hint.Lift, Strength(hint.SureAlong)),
                new Vector4(hint.Orbit, Strength(hint.SureAcross)),
                new Vector4(hint.Drift, Strength(hint.Slack)),
                new Vector4((float)hint.Zoom, Strength(hint.ZoomDoubt), 0, 0)
            );
            _gpu.BeginCompute();
            _gpu.Context.CSSetConstantBuffer(1, _constants);
            bool moving = _motion.Push(_frame.Read, hint.Along > 0 ? _camera.Foresee(old.Near) : null);
            _gpu.BeginCompute();
            if (!moving)
            {
                _matte.Look(_frame);
                _gpu.EndCompute();
                return false;
            }
            _camera.Estimate(old.Near, search, probe);
            GpuImage flow = _motion.Backward, luma = _motion.CurrentLuma;
            _gpu.Context.CopyResource(view.Flow.Texture, flow.Texture);
            (_depth, _oldDepth) = (_oldDepth, _depth);
            _gpu.SetParams(luma, flow, default);
            _gpu.Run(_depthShader, _depth!, null, 8, flow.Read, _camera.Tensor.Read, _camera.Fit.Read, _oldDepth!.Read, _camera.Frozen.Read, luma.Read, _motion.PreviousLuma.Read, _planes!.Read);
            _camera.Refine(_depth!, hint.Orbit.Length() < NearOrbit);
            foreach (int stride in PlaneStrides)
            {
                (_planes, _oldPlanes) = (_oldPlanes, _planes);
                _gpu.SetParams(luma, flow, new Vector4(stride, 0, 0, 0));
                _gpu.Run(_planeShader, _planes!, null, 8, _depth!.Read, luma.Read, _camera.Fit.Read, _camera.Frozen.Read, _oldPlanes!.Read);
            }
            _gpu.Run(_spreadShader, view.Near, null, 8, _depth!.Read, luma.Read, _camera.Fit.Read, _camera.Frozen.Read, _planes!.Read);
            _matte.Expect(old);
            _panels.Run(_frame, view.Near, _camera.Fit, luma, _matte.LowPlate, _matte.HighPlate, view.FrameMs, view.OldMs);
            _hud.Learn(captured, view, old, _camera.Fit, _matte.LowPlate, _matte.HighPlate, _panels.Found);
            _hud.Settle(view, _frame, _constants);
            _gpu.BeginCompute();
            _hud.Hand(view, _panels.Found);
            _matte.Look(_frame);
            _matte.Run(_frame, view.Near, _camera.Fit, old, view.Matte, luma, _habit!, _hud.Left, flow);
            _gpu.SetParams(luma, flow, default);
            _gpu.Run(_plateShader, view.Plate, null, 8, _frame.Read, view.Matte.Read, old.Plate.Read, view.Near.Read, _camera.Fit.Read, _matte.Belief.Read, _matte.Judged.Read, _hud.Left.Read, _matte.Palette.Read, _matte.Zone.Read);
            double seconds = Math.Clamp((view.FrameMs - view.OldMs) / 1000, 0, 1);
            _matte.Learn(_frame, view.Near, view.Matte, luma, seconds);
            (_habit, _oldHabit) = (_oldHabit, _habit);
            _gpu.SetParams(luma, flow, new Vector4((float)seconds, 0, 0, 0));
            _gpu.Run(_frozenShader, _camera.Frozen, _habit, 8, _oldHabit!.Read, view.Matte.Read, view.Clean.Read, null, null, _matte.Belief.Read, null, null, _matte.Coarse.Read, _matte.FirstZone.Read);
            _gpu.SetParams(luma, flow, new Vector4(WarpView.Sights, 0, 0, 0));
            _gpu.Run(_aroundShader, _around!, null, 8, view.Plate.Read);
            _gpu.Run(_calmShader, view.Around, null, 8, _around!.Read);
            _fill.Run(view.Plate, view.Fill);
            _gpu.EndCompute();
            _camera.Publish();
            _view = view;
            Busy = true;
            return true;
        }

        public bool TryFinish(out CameraFit fit, out CameraGauge gauge, out LensProbe probe)
        {
            (fit, gauge, probe) = (default, default, default);
            if (!Busy || !_camera.TryRead(out fit, out gauge, out probe))
                return false;
            _view!.Cut = !(fit.Cost <= CutCost);
            Busy = false;
            return true;
        }

        public void Dispose()
        {
            Release();
            _camera.Dispose();
            _matte.Dispose();
            _fill.Dispose();
            _panels.Dispose();
            _hud.Dispose();
            _constants.Dispose();
            _motion.Dispose();
        }

        private void SetCamera(float focal, Vector4 guess, Vector4 last, Vector4 orbit, Vector4 drift, Vector4 widening)
        {
            float scale = _motion.FlowScale.X;
            _params.Lens = new Vector4(focal / scale, focal, 1 / scale, 0);
            _params.Guess = guess;
            _params.Last = last;
            _params.Orbit = orbit;
            _params.Drift = drift;
            _params.Widening = widening;
            _gpu.Context.UpdateSubresource(_params, _constants);
        }

        private static float Strength(double spread) => spread > 0 ? (float)(CameraFit.Crowd * FlowNoise / (spread * spread)) : 0;

        private void Release()
        {
            _frame?.Dispose();
            _planes?.Dispose();
            _oldPlanes?.Dispose();
            _depth?.Dispose();
            _oldDepth?.Dispose();
            _habit?.Dispose();
            _oldHabit?.Dispose();
            _around?.Dispose();
        }
    }
}
