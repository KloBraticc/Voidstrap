using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class FlowSearch : IDisposable
    {
        private const int PatchSize = 4;
        private const int CellSize = 2;
        private const int LeastSide = 32;
        private const int MostLevels = 5;

        private static readonly int[] FineReaches = [1, 2];
        private static readonly int[] CoarseReaches = [1, 2, 4];

        private readonly ID3D11ComputeShader _lumaShader;
        private readonly ID3D11ComputeShader _downShader;
        private readonly ID3D11ComputeShader _courseShader;
        private readonly ID3D11ComputeShader _colorShader;
        private readonly ID3D11ComputeShader _topShader;
        private readonly ID3D11ComputeShader _seekShader;
        private readonly ID3D11ComputeShader _spreadShader;
        private readonly ID3D11ComputeShader _denseShader;
        private readonly ID3D11ComputeShader _calmShader;
        private readonly Direction[] _directions = [new Direction(), new Direction()];
        private readonly Frame[] _framesSeen = [new Frame(), new Frame()];
        private GpuImage[] _sparePatches = [];
        private GpuImage[] _spareCells = [];
        private int _current;
        private int _frames;

        public FlowSearch(ID3D11Device device, ID3D11DeviceContext context)
        {
            Gpu = new MotionGpu(device, context);
            try
            {
                _lumaShader = Gpu.Compute(MotionShaders.Flow, "CSLuma");
                _downShader = Gpu.Compute(MotionShaders.Flow, "CSDown");
                _courseShader = Gpu.Compute(MotionShaders.Flow, "CSCourse");
                _colorShader = Gpu.Compute(FlowShaders.Search, "CSColor");
                _topShader = Gpu.Compute(FlowShaders.Search, "CSTop");
                _seekShader = Gpu.Compute(FlowShaders.Search, "CSSeek");
                _spreadShader = Gpu.Compute(FlowShaders.Search, "CSSpread");
                _denseShader = Gpu.Compute(FlowShaders.Search, "CSDense");
                _calmShader = Gpu.Compute(FlowShaders.Search, "CSCalm");
            }
            catch
            {
                Gpu.Dispose();
                throw;
            }
        }

        public MotionGpu Gpu { get; }

        public GpuImage Backward => _directions[0].Cells[0];

        public GpuImage Forward => _directions[1].Cells[0];

        public GpuImage PreviousColor => _framesSeen[_current ^ 1].Color!;

        public GpuImage CurrentColor => _framesSeen[_current].Color!;

        private bool HasFlow => _frames > 1;

        private bool HasPreviousFlow => _frames > 2;

        public void Resize(int width, int height, int workPixels)
        {
            ReleaseImages();
            double scale = Math.Max(1, Math.Sqrt((double)width * height / workPixels));
            Gpu.Work = new Vector4((float)(width / scale), (float)(height / scale), (float)(scale / width), (float)(scale / height));
            int w = (int)Math.Ceiling(width / scale - 0.01), h = (int)Math.Ceiling(height / scale - 0.01);
            int levels = Math.Clamp((int)Math.Log2(Math.Min(w, h) / (double)LeastSide) + 1, 1, MostLevels);
            foreach (Frame frame in _framesSeen)
            {
                frame.Color = new GpuImage(Gpu.Device, w, h, Format.R8G8B8A8_UNorm);
                frame.Luma = new GpuImage[levels];
            }
            foreach (Direction direction in _directions)
            {
                direction.Patches = new GpuImage[levels];
                direction.Cells = new GpuImage[levels];
                direction.Previous = CreateFlow(w, h, CellSize);
                direction.Course = CreateFlow(w, h, PatchSize);
                direction.OldCourse = CreateFlow(w, h, PatchSize);
                direction.Steered = false;
            }
            _sparePatches = new GpuImage[levels];
            _spareCells = new GpuImage[levels];
            for (int l = 0; l < levels; l++)
            {
                foreach (Frame frame in _framesSeen)
                    frame.Luma[l] = new GpuImage(Gpu.Device, w, h, Format.R8_UNorm);
                foreach (Direction direction in _directions)
                {
                    direction.Patches[l] = CreateFlow(w, h, PatchSize);
                    direction.Cells[l] = CreateFlow(w, h, CellSize);
                }
                _sparePatches[l] = CreateFlow(w, h, PatchSize);
                _spareCells[l] = CreateFlow(w, h, CellSize);
                w = (w + 1) / 2;
                h = (h + 1) / 2;
            }
            Reset();
        }

        public void Reset() => _frames = 0;

        public bool Push(ID3D11ShaderResourceView picture, Vector4 turn)
        {
            _current ^= 1;
            _frames = Math.Min(_frames + 1, 3);
            Frame frame = _framesSeen[_current];
            GpuImage[] luma = frame.Luma;
            Gpu.BeginCompute();
            Gpu.SetParams(luma[0], luma[0], default);
            Gpu.Run(_lumaShader, luma[0], null, 8, picture);
            Gpu.Run(_colorShader, frame.Color!, null, 8, picture);
            for (int l = 1; l < luma.Length; l++)
            {
                Gpu.SetParams(luma[l], luma[l], new Vector4(1f / luma[l - 1].Width, 1f / luma[l - 1].Height, 0, 0));
                Gpu.Run(_downShader, luma[l], null, 8, luma[l - 1].Read);
            }
            if (HasFlow)
            {
                for (int d = 0; d < _directions.Length; d++)
                    Search(_directions[d], _framesSeen[_current ^ d].Luma, _framesSeen[_current ^ d ^ 1].Luma, d == 0 ? turn : turn * new Vector4(-1, -1, -1, 1));
            }
            Gpu.EndCompute();
            return HasFlow;
        }

        public void Dispose()
        {
            ReleaseImages();
            Gpu.Dispose();
        }

        private void Search(Direction direction, GpuImage[] from, GpuImage[] to, Vector4 turn)
        {
            (direction.Previous, direction.Cells[0]) = (direction.Cells[0], direction.Previous!);
            ID3D11ShaderResourceView? likely = HasPreviousFlow ? direction.Previous.Read : null, course = FindCourse(direction, from[0], turn);
            for (int l = from.Length - 1; l >= 0; l--)
            {
                bool top = l == from.Length - 1;
                ID3D11ShaderResourceView reference = from[l].Read, other = to[l].Read;
                Gpu.SetParams(from[l], direction.Patches[l], new Vector4(1 << l, likely != null ? 1 : 0, course != null ? 1 : 0, 0));
                Gpu.Run(top ? _topShader : _seekShader, direction.Patches[l], null, top ? 1 : 8, reference, other, top ? null : direction.Cells[l + 1].Read, likely, course);
                Gpu.Run(_spreadShader, _sparePatches[l], null, 8, reference, other, null, null, null, direction.Patches[l].Read);
                (direction.Patches[l], _sparePatches[l]) = (_sparePatches[l], direction.Patches[l]);
                Gpu.SetParams(from[l], direction.Cells[l], new Vector4(1 << l, direction.Patches[l].Width, direction.Patches[l].Height, 0));
                Gpu.Run(_denseShader, direction.Cells[l], null, 8, reference, other, null, null, null, direction.Patches[l].Read);
                foreach (int reach in l == 0 ? FineReaches : CoarseReaches)
                {
                    Gpu.SetParams(from[l], direction.Cells[l], new Vector4(1 << l, 0, 0, reach));
                    Gpu.Run(_calmShader, _spareCells[l], null, 8, reference, null, null, null, null, direction.Cells[l].Read);
                    (direction.Cells[l], _spareCells[l]) = (_spareCells[l], direction.Cells[l]);
                }
            }
        }

        private ID3D11ShaderResourceView? FindCourse(Direction direction, GpuImage luma, Vector4 turn)
        {
            bool continued = direction.Steered && HasPreviousFlow;
            direction.Steered = turn.W > 0;
            if (!direction.Steered)
                return null;
            (direction.Course, direction.OldCourse) = (direction.OldCourse, direction.Course);
            Gpu.SetParams(luma, direction.Course!, turn);
            Gpu.Run(_courseShader, direction.Course!, null, 8, null, null, null, null, continued ? direction.OldCourse!.Read : null);
            return direction.Course!.Read;
        }

        private GpuImage CreateFlow(int width, int height, int size) =>
            new(Gpu.Device, (width + size - 1) / size, (height + size - 1) / size, Format.R16G16B16A16_Float);

        private void ReleaseImages()
        {
            foreach (Frame frame in _framesSeen)
                frame.Release();
            foreach (Direction direction in _directions)
                direction.Release();
            foreach (GpuImage? image in _sparePatches.Concat(_spareCells))
                image?.Dispose();
            _sparePatches = [];
            _spareCells = [];
        }

        private sealed class Frame
        {
            public GpuImage? Color;
            public GpuImage[] Luma = [];

            public void Release()
            {
                foreach (GpuImage? image in Luma)
                    image?.Dispose();
                Color?.Dispose();
                Luma = [];
                Color = null;
            }
        }

        private sealed class Direction
        {
            public GpuImage[] Patches = [];
            public GpuImage[] Cells = [];
            public GpuImage? Previous;
            public GpuImage? Course;
            public GpuImage? OldCourse;
            public bool Steered;

            public void Release()
            {
                foreach (GpuImage? image in Patches.Concat(Cells))
                    image?.Dispose();
                Previous?.Dispose();
                Course?.Dispose();
                OldCourse?.Dispose();
                Patches = [];
                Cells = [];
                Previous = null;
                Course = null;
                OldCourse = null;
            }
        }
    }
}
