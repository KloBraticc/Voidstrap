using System.Numerics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class FrameInterpolator : IDisposable
    {
        private const int MostKeys = 2;
        private const int SumsPerKey = 8;

        private static readonly Int4 Nothing = new(0, 0, 0, 0);

        private readonly FlowSearch _flow;
        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _sceneShader;
        private readonly ID3D11ComputeShader _holdShader;
        private readonly ID3D11ComputeShader _sendShader;
        private readonly ID3D11ComputeShader _landShader;
        private readonly ID3D11ComputeShader _evenShader;
        private readonly ID3D11ComputeShader _judgeShader;
        private readonly ID3D11ComputeShader _shareShader;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _blendShader;
        private readonly ID3D11PixelShader _mergeShader;
        private readonly ID3D11BlendState _mergeBlend;
        private readonly List<GpuImage> _images = [];
        private GpuImage? _scene;
        private GpuImage? _hold;
        private GpuImage? _oldHold;
        private GpuImage? _sums;
        private GpuImage? _landed;
        private GpuImage? _field;
        private GpuImage? _judged;
        private GpuImage? _chosen;
        private GpuImage? _paths;
        private GpuImage? _shares;
        private int _width;
        private int _height;
        private int _keys;
        private int _phase;

        public FrameInterpolator(ID3D11Device device, ID3D11DeviceContext context)
        {
            _flow = new FlowSearch(device, context);
            _gpu = _flow.Gpu;
            try
            {
                _sceneShader = _gpu.Compute(BlendShaders.Blend, "CSScene");
                _holdShader = _gpu.Compute(BlendShaders.Blend, "CSHold");
                _sendShader = _gpu.Compute(BlendShaders.Blend, "CSSend");
                _landShader = _gpu.Compute(BlendShaders.Blend, "CSLand");
                _evenShader = _gpu.Compute(BlendShaders.Blend, "CSEven");
                _judgeShader = _gpu.Compute(BlendShaders.Blend, "CSJudge");
                _shareShader = _gpu.Compute(BlendShaders.Blend, "CSShare");
                _vertexShader = _gpu.Vertex(BlendShaders.Blend, "VSMain");
                _blendShader = _gpu.Pixel(BlendShaders.Blend, "PSBlend");
                _mergeShader = _gpu.Pixel(BlendShaders.Blend, "PSMerge");
                _mergeBlend = device.CreateBlendState(new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.One, Blend.Zero));
            }
            catch
            {
                _flow.Dispose();
                throw;
            }
        }

        public void Resize(int width, int height, int workPixels, int moments)
        {
            ReleaseImages();
            _width = width;
            _height = height;
            _keys = Math.Min(moments, MostKeys);
            _flow.Resize(width, height, workPixels);
            int cellsX = _flow.Forward.Width, cellsY = _flow.Forward.Height, w = _flow.CurrentColor.Width, h = _flow.CurrentColor.Height;
            _scene = Create(1, 1, Format.R16G16_Float);
            _hold = Create(cellsX, cellsY, Format.R8_UNorm);
            _oldHold = Create(cellsX, cellsY, Format.R8_UNorm);
            _sums = Create(cellsX, cellsY, Format.R32_SInt, _keys * SumsPerKey);
            _landed = Create(cellsX, cellsY, Format.R16G16B16A16_Float, _keys * 2);
            _field = Create(cellsX, cellsY, Format.R16G16B16A16_Float, _keys * 2);
            _judged = Create(w, h, Format.R16G16B16A16_Float, _keys * 2);
            _chosen = Create(w, h, Format.R16G16B16A16_Float, _keys);
            _paths = Create(w, h, Format.R16G16B16A16_Float, _keys);
            _shares = Create(w, h, Format.R8G8B8A8_UNorm, _keys * 2);
            Reset();
        }

        public void Reset()
        {
            _flow.Reset();
            _gpu.Context.ClearUnorderedAccessView(_hold!.Write, new Color4(0, 0, 0, 0));
        }

        public void Push(ID3D11ShaderResourceView? previous, ID3D11ShaderResourceView current, Vector4 turn = default)
        {
            if (!_flow.Push(current, turn with { W = turn.W * _gpu.Work.X / _width }))
                return;
            (_oldHold, _hold) = (_hold, _oldHold);
            _phase = (_phase + 1) & 3;
            ID3D11ShaderResourceView forward = _flow.Forward.Read, backward = _flow.Backward.Read;
            _gpu.BeginCompute();
            _gpu.SetParams(_flow.CurrentColor, _flow.Forward, new Vector4(_phase & 1, _phase >> 1, 0, 0));
            _gpu.Run(_sceneShader, _scene!, null, 1, forward, backward);
            _gpu.Run(_holdShader, _hold!, null, 8, forward, backward, previous, current, _oldHold!.Read, _scene!.Read);
            _gpu.EndCompute();
        }

        public void Render(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current, ReadOnlySpan<float> positions, float weight, ID3D11RenderTargetView target)
        {
            int keys = Math.Min(_keys, positions.Length);
            Span<float> places = stackalloc float[MostKeys];
            for (int k = 0; k < keys; k++)
            {
                int from = k * positions.Length / keys, until = (k + 1) * positions.Length / keys;
                places[k] = (positions[from] + positions[until - 1]) / 2;
            }
            FindPaths(places[..keys]);

            _gpu.SetMoments(positions);
            _gpu.SetParams(_flow.CurrentColor, _flow.Forward, new Vector4(positions.Length, weight, keys, 0));
            _gpu.BeginDraw();
            _gpu.Context.OMSetBlendState(weight < 1 ? _mergeBlend : null);
            _gpu.Context.OMSetRenderTargets(target);
            _gpu.Context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
            _gpu.Context.IASetInputLayout(null);
            _gpu.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _gpu.Context.VSSetShader(_vertexShader);
            _gpu.Context.PSSetShader(positions.Length > 1 || weight < 1 ? _mergeShader : _blendShader);
            _gpu.SetPixelInputs(previous, current, _paths!.Read, _shares!.Read);
            _gpu.Context.Draw(3, 0);
            _gpu.SetPixelInputs();
            _gpu.Context.OMSetBlendState(null);
        }

        public void Dispose()
        {
            _mergeBlend.Dispose();
            ReleaseImages();
            _flow.Dispose();
        }

        private void FindPaths(ReadOnlySpan<float> places)
        {
            int keys = places.Length;
            ID3D11ShaderResourceView forward = _flow.Forward.Read, backward = _flow.Backward.Read, past = _flow.PreviousColor.Read, next = _flow.CurrentColor.Read;
            _gpu.BeginCompute();
            _gpu.SetMoments(places);
            _gpu.SetParams(_flow.CurrentColor, _flow.Forward, default);
            _gpu.Context.ClearUnorderedAccessView(_sums!.Write, Nothing);
            Run(_sendShader, _sums, null, keys, forward, backward);
            Run(_landShader, _landed!, null, keys, forward, backward, _sums.Read);
            Run(_evenShader, _field!, null, keys * 2, null, null, _landed!.Read);
            Run(_judgeShader, _judged!, _chosen, keys, forward, backward, _field!.Read, past, next, _hold!.Read);
            Run(_shareShader, _paths!, _shares, keys, null, null, _judged!.Read, _chosen!.Read, null, _scene!.Read);
            _gpu.EndCompute();
        }

        private void Run(ID3D11ComputeShader shader, GpuImage output, GpuImage? output2, int layers, params ReadOnlySpan<ID3D11ShaderResourceView?> inputs) =>
            _gpu.Dispatch(shader, output, output2, (output.Width + 7) / 8, (output.Height + 7) / 8, layers, inputs);

        private GpuImage Create(int width, int height, Format format, int layers = 0)
        {
            var image = new GpuImage(_gpu.Device, width, height, format, layers);
            _images.Add(image);
            return image;
        }

        private void ReleaseImages()
        {
            foreach (GpuImage image in _images)
                image.Dispose();
            _images.Clear();
        }
    }
}
