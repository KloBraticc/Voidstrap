using System.Numerics;
using Voidstrap.Integrations.FrameGeneration;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class CameraMotion : IDisposable
    {
        private const int Parts = 12;
        private const int FitWidth = 5;
        private const int Refinements = 3;
        private const int Tracked = 2;
        private const int Searches = 2;
        private const int Probes = 3;
        private const int FarShare = 8;

        private readonly MotionEstimator _motion;
        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _foreseeShader;
        private readonly ID3D11ComputeShader _tensorShader;
        private readonly ID3D11ComputeShader _searchShader;
        private readonly ID3D11ComputeShader _fitShader;
        private readonly ID3D11ComputeShader _pickShader;
        private readonly ID3D11ComputeShader _alignShader;
        private readonly ID3D11ComputeShader _solveShader;
        private GpuImage? _foreseen;
        private GpuImage? _tensor;
        private GpuImage? _tiles;
        private GpuImage? _fit;
        private GpuImage? _spareFit;
        private GpuImage? _seeds;
        private GpuImage? _choices;
        private GpuImage? _frozen;
        private GpuImage? _carried;
        private readonly ID3D11Texture2D _result;
        private bool _probed;

        public CameraMotion(MotionEstimator motion)
        {
            _motion = motion;
            _gpu = motion.Gpu;
            _foreseeShader = _gpu.Compute(WarpShaders.Motion, "CSForesee");
            _tensorShader = _gpu.Compute(WarpShaders.Motion, "CSTensor");
            _searchShader = _gpu.Compute(WarpShaders.Motion, "CSSearch");
            _fitShader = _gpu.Compute(WarpShaders.Motion, "CSFit");
            _pickShader = _gpu.Compute(WarpShaders.Motion, "CSPick");
            _alignShader = _gpu.Compute(WarpShaders.Motion, "CSAlign");
            _solveShader = _gpu.Compute(WarpShaders.Motion, "CSSolve");
            _result = _gpu.Device.CreateTexture2D(
                new Texture2DDescription
                {
                    Width = FitWidth,
                    Height = 1 + Probes,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.R32G32B32A32_Float,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    CPUAccessFlags = CpuAccessFlags.Read,
                }
            );
        }

        public GpuImage Fit => _fit!;

        public GpuImage Tensor => _tensor!;

        public GpuImage Frozen => _frozen!;

        public void Reset()
        {
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[_fit!, _spareFit!, _seeds!, _choices!, _carried!])
                _gpu.Context.ClearUnorderedAccessView(image.Write, new Color4(0, 0, 0, 0));
            _probed = false;
        }

        public void Resize()
        {
            Release();
            GpuImage flow = _motion.Backward, luma = _motion.CurrentLuma;
            _foreseen = new GpuImage(_gpu.Device, flow.Width, flow.Height, Format.R16G16B16A16_Float);
            _tensor = new GpuImage(_gpu.Device, flow.Width, flow.Height, Format.R16G16B16A16_Float);
            _frozen = new GpuImage(_gpu.Device, flow.Width, flow.Height, Format.R8_UNorm);
            _carried = new GpuImage(_gpu.Device, flow.Width, flow.Height, Format.R16G16_Float);
            _tiles = new GpuImage(_gpu.Device, (luma.Width + 7) / 8 * Parts, (luma.Height + 7) / 8, Format.R32G32B32A32_Float);
            _fit = new GpuImage(_gpu.Device, FitWidth, 1, Format.R32G32B32A32_Float);
            _seeds = new GpuImage(_gpu.Device, 2, Searches, Format.R32G32B32A32_Float);
            _choices = new GpuImage(_gpu.Device, FitWidth, Tracked + Searches + Probes, Format.R32G32B32A32_Float);
            _spareFit = new GpuImage(_gpu.Device, FitWidth, 1, Format.R32G32B32A32_Float);
        }

        public GpuImage Foresee(GpuImage near)
        {
            _gpu.SetParams(_motion.CurrentLuma, _foreseen!, default);
            _gpu.Run(_foreseeShader, _foreseen!, null, 8, null, null, near.Read);
            return _foreseen!;
        }

        public void Estimate(GpuImage near, bool search)
        {
            GpuImage flow = _motion.Backward, luma = _motion.CurrentLuma;
            int choices = search ? Tracked + Searches : Tracked;
            _gpu.SetParams(luma, flow, new Vector4(choices, 0, 0, 0));
            _gpu.Run(_tensorShader, _tensor!, _carried, 8, luma.Read, flow.Read, near.Read);
            if (search)
                _gpu.Dispatch(_searchShader, _seeds!, null, Searches, 1, flow.Read, _tensor!.Read, _frozen!.Read, _carried!.Read, _fit!.Read);
            _gpu.Dispatch(_fitShader, _choices!, null, choices, 1, flow.Read, _tensor!.Read, _frozen!.Read, _carried!.Read, _fit!.Read, _seeds!.Read);
            RunSingle(_pickShader, _fit!, _choices!.Read);
        }

        public void Probe(float share)
        {
            GpuImage flow = _motion.Backward;
            _gpu.SetParams(_motion.CurrentLuma, flow, new Vector4(0, Tracked + Searches, share, 0));
            _gpu.Dispatch(_fitShader, _choices!, null, Probes, 1, flow.Read, _tensor!.Read, _frozen!.Read, _carried!.Read, _fit!.Read, _seeds!.Read);
        }

        public void Refine(GpuImage depth, bool whole)
        {
            GpuImage flow = _motion.Backward, luma = _motion.CurrentLuma;
            int rows = whole ? _tiles!.Height : (_tiles!.Height + FarShare - 1) / FarShare;
            if (!whole)
                _gpu.Context.ClearUnorderedAccessView(_tiles.Write, new Color4(0, 0, 0, 0));
            for (int i = 0; i < Refinements; i++)
            {
                _gpu.SetParams(luma, flow, new Vector4(i == 0 ? 0.7f : 0.35f, 0, 0, 0));
                _gpu.Dispatch(_alignShader, _tiles, null, _tiles.Width / Parts, rows, luma.Read, _motion.PreviousLuma.Read, _fit!.Read, _frozen!.Read, depth.Read);
                (_fit, _spareFit) = (_spareFit, _fit);
                RunSingle(_solveShader, _fit!, _tiles.Read, null, _spareFit!.Read);
            }
        }

        public void Publish(bool probed)
        {
            _probed = probed;
            _gpu.Context.CopySubresourceRegion(_result, 0, 0, 0, 0, _fit!.Texture, 0);
            if (probed)
                _gpu.Context.CopySubresourceRegion(_result, 0, 0, 1, 0, _choices!.Texture, 0, new Box(0, Tracked + Searches, 0, FitWidth, Tracked + Searches + Probes, 1));
        }

        public unsafe bool TryRead(out CameraFit fit)
        {
            fit = default;
            if (_gpu.Context.Map(_result, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource data).Failure)
                return false;
            float* values = (float*)data.DataPointer;
            int row = (int)data.RowPitch / sizeof(float);
            fit = CameraFit.Read(new ReadOnlySpan<float>(values, CameraFit.Values));
            if (_probed)
            {
                float shorter = MathF.Log(values[row + 8] / values[row * 2 + 8]), longer = MathF.Log(values[row * 3 + 8] / values[row * 2 + 8]);
                if (float.IsFinite(shorter + longer))
                    fit = fit with { Shorter = shorter, Longer = longer };
            }
            _gpu.Context.Unmap(_result, 0);
            return true;
        }

        public void Dispose()
        {
            Release();
            _result.Dispose();
        }

        private void RunSingle(ID3D11ComputeShader shader, GpuImage output, params ReadOnlySpan<ID3D11ShaderResourceView?> inputs) =>
            _gpu.Run(shader, output, null, output.Width, inputs);

        private void Release()
        {
            _foreseen?.Dispose();
            _tensor?.Dispose();
            _tiles?.Dispose();
            _fit?.Dispose();
            _spareFit?.Dispose();
            _seeds?.Dispose();
            _choices?.Dispose();
            _frozen?.Dispose();
            _carried?.Dispose();
            _foreseen = null;
            _tensor = null;
            _tiles = null;
            _fit = null;
            _spareFit = null;
            _seeds = null;
            _choices = null;
            _frozen = null;
            _carried = null;
        }
    }
}
