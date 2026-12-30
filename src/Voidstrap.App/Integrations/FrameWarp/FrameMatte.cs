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
        private const int Votes = 5;
        private const int ShelfWidth = 128;
        private const int ShelfHeight = 64;
        private const double PaletteSeconds = 2;

        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _rangeShader;
        private readonly ID3D11ComputeShader _expectShader;
        private readonly ID3D11ComputeShader _judgeShader;
        private readonly ID3D11ComputeShader _halveShader;
        private readonly ID3D11ComputeShader _voteShader;
        private readonly ID3D11ComputeShader _coarseShader;
        private readonly ID3D11ComputeShader _zoneShader;
        private readonly ID3D11ComputeShader _growShader;
        private readonly ID3D11ComputeShader _countShader;
        private readonly ID3D11ComputeShader _learnShader;
        private readonly ID3D11ComputeShader _paletteShader;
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
        private GpuImage? _firstVotes;
        private GpuImage? _less;
        private GpuImage? _coarse;
        private GpuImage? _zone;
        private GpuImage? _firstZone;
        private GpuImage? _oldZone;
        private GpuImage? _counts;
        private GpuImage? _learned;
        private GpuImage? _oldLearned;
        private GpuImage? _palette;
        private int _looks;

        public FrameMatte(MotionGpu gpu)
        {
            _gpu = gpu;
            _rangeShader = gpu.Compute(WarpShaders.Layers, "CSRange");
            _expectShader = gpu.Compute(WarpShaders.Layers, "CSExpect");
            _judgeShader = gpu.Compute(WarpShaders.Layers, "CSJudge");
            _halveShader = gpu.Compute(WarpShaders.Layers, "CSHalve");
            _voteShader = gpu.Compute(WarpShaders.Layers, "CSVote");
            _coarseShader = gpu.Compute(WarpShaders.Layers, "CSCoarse");
            _zoneShader = gpu.Compute(WarpShaders.Layers, "CSZone");
            _growShader = gpu.Compute(WarpShaders.Layers, "CSGrow");
            _countShader = gpu.Compute(WarpShaders.Layers, "CSCount");
            _learnShader = gpu.Compute(WarpShaders.Layers, "CSLearn");
            _paletteShader = gpu.Compute(WarpShaders.Layers, "CSPalette");
            _beliefShader = gpu.Compute(WarpShaders.Layers, "CSBelief");
            _matteShader = gpu.Compute(WarpShaders.Layers, "CSMatte");
        }

        public GpuImage Belief => _belief!;

        public GpuImage Judged => _judged!;

        public GpuImage LowPlate => _lowPlate!;

        public GpuImage HighPlate => _highPlate!;

        public GpuImage Zone => _zone!;

        public GpuImage FirstZone => _firstZone!;

        public GpuImage Coarse => _coarse!;

        public GpuImage Palette => _palette!;

        public void Resize(int width, int height, int cellsX, int cellsY)
        {
            Release();
            GpuImage Half(Format format) => new(_gpu.Device, (width + 1) / 2, (height + 1) / 2, format);
            GpuImage Shelf(Format format) => new(_gpu.Device, ShelfWidth, ShelfHeight, format);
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
            _votes = Half(Format.R16G16_Float);
            _spareVotes = Half(Format.R16G16_Float);
            _firstVotes = Half(Format.R16G16B16A16_Float);
            _less = Half(Format.R8G8B8A8_UNorm);
            _coarse = new GpuImage(_gpu.Device, cellsX, cellsY, Format.R16G16B16A16_Float);
            _zone = new GpuImage(_gpu.Device, cellsX, cellsY, Format.R16G16B16A16_Float);
            _oldZone = new GpuImage(_gpu.Device, cellsX, cellsY, Format.R16G16B16A16_Float);
            _firstZone = new GpuImage(_gpu.Device, cellsX, cellsY, Format.R16G16B16A16_Float);
            _counts = Shelf(Format.R32_UInt);
            _learned = Shelf(Format.R32G32_Float);
            _oldLearned = Shelf(Format.R32G32_Float);
            _palette = Shelf(Format.R16G16B16A16_Float);
        }

        public void Reset()
        {
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[_judged!, _zone!, _learned!, _palette!])
                _gpu.Context.ClearUnorderedAccessView(image.Write, new Color4(0, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(_counts!.Write, new Int4(0, 0, 0, 0));
        }

        public void Look(RenderImage frame)
        {
            (_low, _oldLow) = (_oldLow, _low);
            (_high, _oldHigh) = (_oldHigh, _high);
            _gpu.Run(_rangeShader, _low!, _high, 8, frame.Read);
        }

        public void Expect(WarpView old) => _gpu.Run(_expectShader, _lowPlate!, _highPlate, 8, old.Plate.Read, old.Fill.Read);

        public void Run(RenderImage frame, GpuImage near, GpuImage fit, WarpView old, GpuImage matte, GpuImage luma, GpuImage habit, GpuImage panels, GpuImage flow)
        {
            (_judged, _oldJudged) = (_oldJudged, _judged);
            _gpu.SetParams(luma, near, default);
            _gpu.Run(_judgeShader, _judged!, null, 8, frame.Read, _oldLow!.Read, _oldHigh!.Read, _oldJudged!.Read, old.Matte.Read, near.Read, fit.Read, _lowPlate!.Read, _highPlate!.Read, _low!.Read, _high!.Read, habit.Read, panels.Read, _zone!.Read, flow.Read, _palette!.Read);
            _gpu.Run(_halveShader, _firstVotes!, _less, 8, frame.Read, _judged!.Read);
            GpuImage from = _firstVotes!;
            for (int i = 0; i < Votes; i++)
            {
                _gpu.SetParams(luma, near, new Vector4(1 << i, _less!.Width, _less.Height, 0));
                _gpu.Run(_voteShader, _votes!, null, 8, _less.Read, from.Read, _firstVotes!.Read);
                from = _votes!;
                (_votes, _spareVotes) = (_spareVotes, _votes);
            }
            _gpu.Run(_coarseShader, _coarse!, null, 8, null, from.Read, _judged!.Read, _less!.Read, _palette!.Read);
            _gpu.Run(_zoneShader, _firstZone!, null, 8, _coarse!.Read, habit.Read);
            (_zone, _oldZone) = (_oldZone, _zone);
            _gpu.Run(_growShader, _zone!, null, 8, _firstZone!.Read, _oldZone!.Read, _coarse!.Read);
            _gpu.Run(_beliefShader, _belief!, null, 8, frame.Read, from.Read, _palette!.Read, _zone!.Read, _less!.Read, panels.Read, _judged!.Read);
            _gpu.Run(_matteShader, matte, null, 8, frame.Read, _belief!.Read, _palette!.Read, _zone!.Read, _judged!.Read, habit.Read);
        }

        public void Learn(RenderImage frame, GpuImage near, GpuImage matte, GpuImage luma, double seconds)
        {
            _looks++;
            (_learned, _oldLearned) = (_oldLearned, _learned);
            _gpu.SetParams(luma, near, new Vector4(_looks % 4, _looks / 4 % 4, 0, 0));
            _gpu.Dispatch(_countShader, _counts!, null, (frame.Width + 31) / 32, (frame.Height + 31) / 32, frame.Read, _judged!.Read, matte.Read, _zone!.Read);
            _gpu.SetParams(luma, near, new Vector4((float)Math.Exp(-seconds / PaletteSeconds), 0, 0, 0));
            _gpu.Run(_learnShader, _learned!, _counts, 8, _oldLearned!.Read);
            _gpu.Run(_paletteShader, _palette!, null, 8, _learned!.Read);
        }

        public void Dispose() => Release();

        private void Release()
        {
            foreach (GpuImage? image in (ReadOnlySpan<GpuImage?>)[_low, _oldLow, _high, _oldHigh, _lowPlate, _highPlate, _belief, _judged, _oldJudged, _votes, _spareVotes, _firstVotes, _less, _coarse, _zone, _firstZone, _oldZone, _counts, _learned, _oldLearned, _palette])
                image?.Dispose();
        }
    }
}
