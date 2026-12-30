using System.Numerics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class FrameInterpolator : IDisposable
    {
        private static readonly Int4 EmptyCell = new(-1, -1, -1, -1);

        private readonly MotionEstimator _motion;
        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _projectShader;
        private readonly ID3D11ComputeShader _selectShader;
        private readonly ID3D11ComputeShader _voteShader;
        private readonly ID3D11ComputeShader _planShader;
        private readonly ID3D11ComputeShader _holdShader;
        private readonly ID3D11ComputeShader _sceneShader;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _pixelShader;
        private GpuImage? _splats;
        private GpuImage? _pairs;
        private GpuImage? _leads;
        private GpuImage? _vectors;
        private GpuImage? _plan;
        private GpuImage? _hold;
        private GpuImage? _oldHold;
        private GpuImage? _scene;
        private int _width;
        private int _height;
        private int _phase;

        public FrameInterpolator(ID3D11Device device, ID3D11DeviceContext context)
        {
            _motion = new MotionEstimator(device, context, true);
            _gpu = _motion.Gpu;
            try
            {
                _projectShader = _gpu.Compute(MotionShaders.Interpolation, "CSProject");
                _selectShader = _gpu.Compute(MotionShaders.Interpolation, "CSSelect");
                _voteShader = _gpu.Compute(MotionShaders.Interpolation, "CSVote");
                _planShader = _gpu.Compute(MotionShaders.Interpolation, "CSPlan");
                _holdShader = _gpu.Compute(MotionShaders.Interpolation, "CSHold");
                _sceneShader = _gpu.Compute(MotionShaders.Interpolation, "CSScene");
                _vertexShader = _gpu.Vertex(MotionShaders.Interpolation, "VSMain");
                _pixelShader = _gpu.Pixel(MotionShaders.Interpolation, "PSInterpolate");
            }
            catch
            {
                _motion.Dispose();
                throw;
            }
        }

        public void Resize(int width, int height, int workPixels)
        {
            ReleaseImages();
            _width = width;
            _height = height;
            _motion.Resize(width, height, workPixels);
            int w = _motion.Forward.Width, h = _motion.Forward.Height;
            _splats = new GpuImage(_gpu.Device, w * 2, h, Format.R32_UInt);
            _pairs = new GpuImage(_gpu.Device, w, h, Format.R16G16B16A16_Float);
            _leads = new GpuImage(_gpu.Device, w, h, Format.R16_Float);
            _vectors = new GpuImage(_gpu.Device, w, h, Format.R16G16_Float);
            _plan = new GpuImage(_gpu.Device, w, h, Format.R16G16B16A16_Float);
            _hold = new GpuImage(_gpu.Device, w, h, Format.R8_UNorm);
            _oldHold = new GpuImage(_gpu.Device, w, h, Format.R8_UNorm);
            _scene = new GpuImage(_gpu.Device, 1, 1, Format.R16G16_Float);
            Reset();
        }

        public void Reset()
        {
            _motion.Reset();
            _gpu.Context.ClearUnorderedAccessView(_hold!.Write, new Color4(0, 0, 0, 0));
        }

        public void Push(ID3D11ShaderResourceView? previous, ID3D11ShaderResourceView current, Vector4 turn = default)
        {
            if (!_motion.Push(current, null, turn with { W = turn.W * _gpu.Work.X / _width }))
                return;
            (_oldHold, _hold) = (_hold, _oldHold);
            _phase = (_phase + 1) & 3;
            ID3D11ShaderResourceView forward = _motion.Forward.Read, backward = _motion.Backward.Read;
            _gpu.BeginCompute();
            _gpu.SetParams(_motion.CurrentLuma, _motion.Forward, new Vector4(_phase & 1, _phase >> 1, 0, 0));
            _gpu.Run(_sceneShader, _scene!, null, 1, forward, backward);
            _gpu.Run(_holdShader, _hold!, null, 8, forward, backward, previous, current, _oldHold!.Read, null, _scene!.Read);
            _gpu.EndCompute();
        }

        public void Render(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current, float position, ID3D11RenderTargetView target)
        {
            ID3D11ShaderResourceView forward = _motion.Forward.Read, backward = _motion.Backward.Read;
            _gpu.BeginCompute();
            _gpu.SetParams(_motion.CurrentLuma, _motion.Forward, new Vector4(position, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(_splats!.Write, EmptyCell);
            _gpu.Run(_projectShader, _splats, null, 8, forward, backward);
            _gpu.Run(_selectShader, _pairs!, _leads, 8, forward, backward, _motion.PreviousLuma.Read, _motion.CurrentLuma.Read, _splats.Read);
            _gpu.Run(_voteShader, _vectors!, null, 8, _pairs!.Read, _leads!.Read);
            _gpu.Run(_planShader, _plan!, null, 8, forward, backward, null, null, _vectors!.Read, _hold!.Read, _scene!.Read);
            _gpu.EndCompute();

            _gpu.BeginDraw();
            _gpu.Context.OMSetRenderTargets(target);
            _gpu.Context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
            _gpu.Context.IASetInputLayout(null);
            _gpu.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _gpu.Context.VSSetShader(_vertexShader);
            _gpu.Context.PSSetShader(_pixelShader);
            _gpu.SetPixelInputs(forward, backward, previous, current, _plan!.Read, _hold!.Read);
            _gpu.Context.Draw(3, 0);
            _gpu.SetPixelInputs();
        }

        public void Dispose()
        {
            ReleaseImages();
            _motion.Dispose();
        }

        private void ReleaseImages()
        {
            _splats?.Dispose();
            _pairs?.Dispose();
            _leads?.Dispose();
            _vectors?.Dispose();
            _plan?.Dispose();
            _hold?.Dispose();
            _oldHold?.Dispose();
            _scene?.Dispose();
            _splats = null;
            _pairs = null;
            _leads = null;
            _vectors = null;
            _plan = null;
            _hold = null;
            _oldHold = null;
            _scene = null;
        }
    }
}
