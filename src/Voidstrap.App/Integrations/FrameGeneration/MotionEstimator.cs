using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class MotionEstimator : IDisposable
    {
        private const int CellSize = 4;

        private readonly ID3D11ComputeShader _lumaShader;
        private readonly ID3D11ComputeShader _downShader;
        private readonly ID3D11ComputeShader _topShader;
        private readonly ID3D11ComputeShader _flowShader;
        private readonly ID3D11ComputeShader _smoothShader;
        private readonly ID3D11ComputeShader _courseShader;
        private readonly Direction[] _directions;
        private readonly GpuImage[][] _luma = [[], []];
        private GpuImage[] _spare = [];
        private int _current;
        private int _frames;

        public MotionEstimator(ID3D11Device device, ID3D11DeviceContext context, bool forward)
        {
            Gpu = new MotionGpu(device, context);
            try
            {
                _lumaShader = Gpu.Compute(MotionShaders.Flow, "CSLuma");
                _downShader = Gpu.Compute(MotionShaders.Flow, "CSDown");
                _topShader = Gpu.Compute(MotionShaders.Flow, "CSFlowTop");
                _flowShader = Gpu.Compute(MotionShaders.Flow, "CSFlow");
                _smoothShader = Gpu.Compute(MotionShaders.Flow, "CSSmooth");
                _courseShader = Gpu.Compute(MotionShaders.Flow, "CSCourse");
            }
            catch
            {
                Gpu.Dispose();
                throw;
            }
            _directions = forward ? [new Direction(), new Direction()] : [new Direction()];
        }

        public MotionGpu Gpu { get; }

        public bool Faint { get; init; }

        public GpuImage Backward => _directions[0].Result!;

        public GpuImage PreviousBackward => _directions[0].Previous!;

        public GpuImage Forward => _directions[1].Result!;

        public GpuImage PreviousLuma => _luma[_current ^ 1][0];

        public GpuImage CurrentLuma => _luma[_current][0];

        public Vector4 FlowScale { get; private set; }

        public bool HasFlow => _frames > 1;

        public bool HasPreviousFlow => _frames > 2;

        public void Resize(int width, int height, int workPixels)
        {
            ReleaseImages();
            double scale = Math.Max(1, Math.Sqrt((double)width * height / workPixels));
            Gpu.Work = new Vector4((float)(width / scale), (float)(height / scale), (float)(scale / width), (float)(scale / height));
            int w = (int)Math.Ceiling(width / scale - 0.01), h = (int)Math.Ceiling(height / scale - 0.01);
            int levels = Math.Clamp((int)Math.Log2(Math.Min(w, h) / 32.0) + 1, 1, 5);
            foreach (Direction direction in _directions)
            {
                direction.Levels = new GpuImage[levels];
                direction.Result = CreateFlow(w, h);
                direction.Previous = CreateFlow(w, h);
                direction.Course = CreateFlow(w, h);
                direction.OldCourse = CreateFlow(w, h);
                direction.Steered = false;
            }
            _luma[0] = new GpuImage[levels];
            _luma[1] = new GpuImage[levels];
            _spare = new GpuImage[levels];
            for (int l = 0; l < levels; l++)
            {
                _luma[0][l] = new GpuImage(Gpu.Device, w, h, Format.R8_UNorm);
                _luma[1][l] = new GpuImage(Gpu.Device, w, h, Format.R8_UNorm);
                _spare[l] = CreateFlow(w, h);
                foreach (Direction direction in _directions)
                    direction.Levels[l] = CreateFlow(w, h);
                w = (w + 1) / 2;
                h = (h + 1) / 2;
            }
            FlowScale = new Vector4(
                (float)scale,
                (float)scale,
                Gpu.Work.X / (Backward.Width * CellSize),
                Gpu.Work.Y / (Backward.Height * CellSize)
            );
            Reset();
        }

        public void Reset() => _frames = 0;

        public bool Push(ID3D11ShaderResourceView frame, GpuImage? foreseen = null, Vector4 turn = default)
        {
            _current ^= 1;
            _frames = Math.Min(_frames + 1, 3);
            GpuImage[] luma = _luma[_current];
            Gpu.BeginCompute();
            Gpu.SetParams(luma[0], luma[0], default);
            Gpu.Run(_lumaShader, luma[0], null, 8, frame);
            for (int l = 1; l < luma.Length; l++)
            {
                Gpu.SetParams(luma[l], luma[l], new Vector4(1f / luma[l - 1].Width, 1f / luma[l - 1].Height, 0, 0));
                Gpu.Run(_downShader, luma[l], null, 8, luma[l - 1].Read);
            }
            if (HasFlow)
            {
                for (int d = 0; d < _directions.Length; d++)
                    Estimate(_directions[d], _luma[_current ^ d], _luma[_current ^ d ^ 1], foreseen, d == 0 ? turn : turn * new Vector4(-1, -1, -1, 1));
            }
            Gpu.EndCompute();
            return HasFlow;
        }

        public void Dispose()
        {
            ReleaseImages();
            Gpu.Dispose();
        }

        private void Estimate(Direction direction, GpuImage[] from, GpuImage[] to, GpuImage? foreseen, Vector4 turn)
        {
            (direction.Previous, direction.Result) = (direction.Result, direction.Previous);
            GpuImage? likely = foreseen ?? (HasPreviousFlow ? direction.Previous : null), course = null;
            if (turn.W > 0)
            {
                (direction.Course, direction.OldCourse) = (direction.OldCourse, direction.Course);
                course = direction.Course;
                Gpu.SetParams(from[0], course!, turn);
                Gpu.Run(_courseShader, course!, null, 8, null, null, null, null, direction.Steered && HasPreviousFlow ? direction.OldCourse!.Read : null);
            }
            direction.Steered = turn.W > 0;
            for (int l = from.Length - 1; l >= 0; l--)
            {
                GpuImage flow = direction.Levels[l];
                Gpu.SetParams(from[l], flow, new Vector4(1 << l, likely != null ? 1 : 0, course != null ? 1 : 0, Faint ? 1 : 0));
                if (l == from.Length - 1)
                {
                    Gpu.Run(_topShader, flow, null, 1, from[l].Read, to[l].Read, null, null, course?.Read);
                    Gpu.Run(_smoothShader, _spare[l], null, 8, from[l].Read, to[l].Read, flow.Read);
                }
                else
                    Gpu.Run(_flowShader, _spare[l], null, 8, from[l].Read, to[l].Read, direction.Levels[l + 1].Read, likely?.Read, course?.Read);
                Gpu.Run(_smoothShader, l == 0 ? direction.Result! : flow, null, 8, from[l].Read, to[l].Read, _spare[l].Read);
            }
        }

        private GpuImage CreateFlow(int width, int height) =>
            new(Gpu.Device, (width + CellSize - 1) / CellSize, (height + CellSize - 1) / CellSize, Format.R16G16B16A16_Float);

        private void ReleaseImages()
        {
            foreach (GpuImage? image in _luma[0].Concat(_luma[1]).Concat(_spare))
                image?.Dispose();
            foreach (Direction direction in _directions)
                direction.Release();
            _luma[0] = [];
            _luma[1] = [];
            _spare = [];
        }

        private sealed class Direction
        {
            public GpuImage[] Levels = [];
            public GpuImage? Result;
            public GpuImage? Previous;
            public GpuImage? Course;
            public GpuImage? OldCourse;
            public bool Steered;

            public void Release()
            {
                foreach (GpuImage? image in Levels)
                    image?.Dispose();
                Result?.Dispose();
                Previous?.Dispose();
                Course?.Dispose();
                OldCourse?.Dispose();
                Levels = [];
                Result = null;
                Previous = null;
                Course = null;
                OldCourse = null;
            }
        }
    }
}
