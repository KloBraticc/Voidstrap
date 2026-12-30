using System.Numerics;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class PanelFinder : IDisposable
    {
        private const int Reaches = 7;

        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _traceShader;
        private readonly ID3D11ComputeShader _besideShader;
        private readonly ID3D11ComputeShader _reachShader;
        private readonly ID3D11ComputeShader _enclosedShader;
        private readonly ID3D11ComputeShader _panelShader;
        private GpuImage? _trace;
        private GpuImage? _oldTrace;
        private GpuImage? _reach;
        private GpuImage? _oldReach;
        private GpuImage? _enclosed;
        private GpuImage? _found;

        public PanelFinder(MotionGpu gpu)
        {
            _gpu = gpu;
            _traceShader = gpu.Compute(PanelShaders.Source, "CSTrace");
            _besideShader = gpu.Compute(PanelShaders.Source, "CSBeside");
            _reachShader = gpu.Compute(PanelShaders.Source, "CSReach");
            _enclosedShader = gpu.Compute(PanelShaders.Source, "CSEnclosed");
            _panelShader = gpu.Compute(PanelShaders.Source, "CSPanel");
        }

        public GpuImage Found => _found!;

        public GpuImage Trace => _trace!;

        public void Resize(int width, int height)
        {
            Release();
            _trace = new GpuImage(_gpu.Device, width, height, Format.R16G16B16A16_Float);
            _oldTrace = new GpuImage(_gpu.Device, width, height, Format.R16G16B16A16_Float);
            _reach = new GpuImage(_gpu.Device, width, height, Format.R16G16B16A16_Float);
            _oldReach = new GpuImage(_gpu.Device, width, height, Format.R16G16B16A16_Float);
            _enclosed = new GpuImage(_gpu.Device, width, height, Format.R16_Float);
            _found = new GpuImage(_gpu.Device, width, height, Format.R16G16_Float);
        }

        public void Reset()
        {
            _gpu.Context.ClearUnorderedAccessView(_trace!.Write, new Color4(0, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(_found!.Write, new Color4(0, 0, 0, 0));
        }

        public void Run(RenderImage frame, GpuImage near, GpuImage fit, GpuImage luma, GpuImage lowPlate, GpuImage highPlate, double frameMs, double oldMs)
        {
            (_trace, _oldTrace) = (_oldTrace, _trace);
            _gpu.SetParams(luma, near, new Vector4((float)Math.Min((frameMs - oldMs) / 1000, 1), 0, 0, 0));
            _gpu.Run(_traceShader, _trace!, null, 8, frame.Read, _oldTrace!.Read, near.Read, fit.Read, _found!.Read, lowPlate.Read, highPlate.Read);
            _gpu.Run(_besideShader, _reach!, null, 8, _trace!.Read);
            for (int i = 0; i < Reaches; i++)
            {
                (_reach, _oldReach) = (_oldReach, _reach);
                _gpu.SetParams(luma, near, new Vector4(1 << i, 0, 0, 0));
                _gpu.Run(_reachShader, _reach!, null, 8, _oldReach!.Read);
            }
            _gpu.Run(_enclosedShader, _enclosed!, null, 8, _reach!.Read);
            _gpu.Run(_panelShader, _found!, null, 8, _enclosed!.Read, _trace!.Read);
        }

        public void Dispose() => Release();

        private void Release()
        {
            foreach (GpuImage? image in (ReadOnlySpan<GpuImage?>)[_trace, _oldTrace, _reach, _oldReach, _enclosed, _found])
                image?.Dispose();
        }
    }
}
