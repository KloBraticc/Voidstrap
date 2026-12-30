using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LayerGauge : IDisposable
    {
        private const int Size = 512;
        private const int Draws = 16;
        private const double PeriodMs = 10000;
        private const double SafeCost = 2;
        private const double MostShare = 0.06;
        private const double MostCostMs = 0.25;

        private readonly ID3D11DeviceContext _context;
        private readonly GpuBatches _batches;
        private readonly RenderImage _source;
        private readonly RenderImage _target;
        private readonly ID3D11BlendState _blend;
        private double _nextMs;
        private double _pixelsPerMs;

        public LayerGauge(ID3D11Device device, ID3D11DeviceContext context)
        {
            _context = context;
            _batches = new GpuBatches(device, context);
            _source = new RenderImage(device, Size, Size);
            _target = new RenderImage(device, Size, Size);
            _blend = device.CreateBlendState(new BlendDescription(Blend.BlendFactor, Blend.InverseBlendFactor, Blend.One, Blend.Zero));
        }

        public int Fitting(int width, int height, double refreshMs) =>
            _pixelsPerMs == 0 ? 1 : (int)Math.Clamp(Math.Min(refreshMs * MostShare, MostCostMs) * _pixelsPerMs / ((double)width * height * SafeCost), 1, Moments.Most);

        public void Measure(double nowMs, ID3D11VertexShader vertexShader, ID3D11PixelShader pixelShader, ID3D11SamplerState sampler)
        {
            if (_batches.TryFinish(out double busyMs, out _) && busyMs > 0)
                _pixelsPerMs = (double)Size * Size * Draws / busyMs;
            if (nowMs < _nextMs || _batches.Sent != _batches.Finished)
                return;
            _nextMs = nowMs + PeriodMs;
            _context.OMSetRenderTargets(_target.Target);
            _context.OMSetBlendState(_blend, new Color4(0.5f, 0.5f, 0.5f, 0.5f));
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewport(new Viewport(0, 0, Size, Size, 0, 1));
            _context.VSSetShader(vertexShader);
            _context.PSSetShader(pixelShader);
            _context.PSSetSampler(0, sampler);
            _context.PSSetShaderResource(0, _source.Read);
            _batches.Begin();
            for (int i = 0; i < Draws; i++)
                _context.Draw(3, 0);
            _batches.End(double.NaN);
            _context.OMSetBlendState(null);
            _context.PSSetShaderResource(0, null!);
        }

        public void Dispose()
        {
            _blend.Dispose();
            _target.Dispose();
            _source.Dispose();
            _batches.Dispose();
        }
    }
}
