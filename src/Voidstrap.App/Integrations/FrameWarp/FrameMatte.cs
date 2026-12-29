using System.Numerics;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class FrameMatte : IDisposable
    {
        private const int Votes = 6;

        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _rangeShader;
        private readonly ID3D11ComputeShader _expectShader;
        private readonly ID3D11ComputeShader _judgeShader;
        private readonly ID3D11ComputeShader _voteShader;
        private readonly ID3D11ComputeShader _beliefShader;
        private readonly ID3D11ComputeShader _matteShader;
        private GpuImage? _low;
        private GpuImage? _oldLow;
        private GpuImage? _high;
        private GpuImage? _oldHigh;
        private GpuImage? _lowPlate;
        private GpuImage? _highPlate;
        private GpuImage? _belief;
        private GpuImage? _judged;
        private GpuImage? _oldJudged;
        private GpuImage? _votes;
        private GpuImage? _spareVotes;

        public FrameMatte(MotionGpu gpu)
        {
            _gpu = gpu;
            _rangeShader = gpu.Compute(WarpShaders.Layers, "CSRange");
            _expectShader = gpu.Compute(WarpShaders.Layers, "CSExpect");
            _judgeShader = gpu.Compute(WarpShaders.Layers, "CSJudge");
            _voteShader = gpu.Compute(WarpShaders.Layers, "CSVote");
            _beliefShader = gpu.Compute(WarpShaders.Layers, "CSBelief");
            _matteShader = gpu.Compute(WarpShaders.Layers, "CSMatte");
        }

        public GpuImage Belief => _belief!;

        public GpuImage Judged => _judged!;

        public GpuImage LowPlate => _lowPlate!;

        public GpuImage HighPlate => _highPlate!;

        public void Resize(int width, int height)
        {
            Release();
            GpuImage Image(Format format) => new(_gpu.Device, width, height, format);
            _low = Image(Format.R8G8B8A8_UNorm);
            _oldLow = Image(Format.R8G8B8A8_UNorm);
            _high = Image(Format.R8G8B8A8_UNorm);
            _oldHigh = Image(Format.R8G8B8A8_UNorm);
            _lowPlate = Image(Format.R8G8B8A8_UNorm);
            _highPlate = Image(Format.R8G8B8A8_UNorm);
            _belief = Image(Format.R16_Float);
            _judged = Image(Format.R16G16B16A16_Float);
            _oldJudged = Image(Format.R16G16B16A16_Float);
            _votes = Image(Format.R16G16_Float);
            _spareVotes = Image(Format.R16G16_Float);
        }

        public void Reset() => _gpu.Context.ClearUnorderedAccessView(_judged!.Write, new Color4(0, 0, 0, 0));

        public void Look(RenderImage frame)
        {
            (_low, _oldLow) = (_oldLow, _low);
            (_high, _oldHigh) = (_oldHigh, _high);
            _gpu.Run(_rangeShader, _low!, _high, 8, frame.Read);
        }

        public void Expect(WarpView old) => _gpu.Run(_expectShader, _lowPlate!, _highPlate, 8, old.Plate.Read, old.Fill.Read);

        public void Run(RenderImage frame, GpuImage near, GpuImage fit, WarpView old, GpuImage matte, GpuImage luma, GpuImage habit, GpuImage panels)
        {
            (_judged, _oldJudged) = (_oldJudged, _judged);
            _gpu.SetParams(luma, near, default);
            _gpu.Run(_judgeShader, _judged!, null, 8, frame.Read, _oldLow!.Read, _oldHigh!.Read, _oldJudged!.Read, old.Matte.Read, near.Read, fit.Read, _lowPlate!.Read, _highPlate!.Read, _low!.Read, _high!.Read, habit.Read, panels.Read);
            GpuImage from = _judged!;
            for (int i = 0; i < Votes; i++)
            {
                _gpu.SetParams(luma, near, new Vector4(1 << i, 0, 0, 0));
                _gpu.Run(_voteShader, _votes!, null, 8, frame.Read, from.Read, _judged!.Read);
                from = _votes!;
                (_votes, _spareVotes) = (_spareVotes, _votes);
            }
            _gpu.Run(_beliefShader, _belief!, null, 8, null, from.Read, _judged!.Read, panels.Read);
            _gpu.Run(_matteShader, matte, null, 8, frame.Read, _belief!.Read, habit.Read);
        }

        public void Dispose() => Release();

        private void Release()
        {
            foreach (GpuImage? image in (ReadOnlySpan<GpuImage?>)[_low, _oldLow, _high, _oldHigh, _lowPlate, _highPlate, _belief, _judged, _oldJudged, _votes, _spareVotes])
                image?.Dispose();
        }
    }
}
