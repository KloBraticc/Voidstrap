using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class FlowSearch : IDisposable
    {
        private const int PatchSize = 4;
        private const int CellSize = 2;
        private const int LeastSide = 16;
        private const int MostLevels = 5;
        private const int Ways = 2;

        private readonly ID3D11ComputeShader _prepareShader;
        private readonly ID3D11ComputeShader _shrinkShader;
        private readonly ID3D11ComputeShader _courseShader;
        private readonly ID3D11ComputeShader _topShader;
        private readonly ID3D11ComputeShader _seekShader;
        private readonly ID3D11ComputeShader _denseShader;
        private readonly ID3D11ComputeShader _mendShader;
        private readonly ID3D11ComputeShader _calmShader;
        private readonly GpuImage?[] _colors = new GpuImage?[2];
        private readonly List<GpuImage> _images = [];
        private GpuImage[] _luma = [];
        private GpuImage[] _patches = [];
        private GpuImage? _rawTop;
        private GpuImage? _cells;
        private GpuImage? _rawCells;
        private GpuImage? _oldCells;
        private GpuImage? _course;
        private GpuImage? _oldCourse;
        private bool _steered;
        private int _current;
        private int _frames;

        public FlowSearch(ID3D11Device device, ID3D11DeviceContext context)
        {
            Gpu = new MotionGpu(device, context);
            try
            {
                _prepareShader = Gpu.Compute(FlowShaders.Search, "CSPrepare");
                _shrinkShader = Gpu.Compute(FlowShaders.Search, "CSShrink");
                _courseShader = Gpu.Compute(FlowShaders.Search, "CSCourse");
                _topShader = Gpu.Compute(FlowShaders.Search, "CSTop");
                _seekShader = Gpu.Compute(FlowShaders.Search, "CSSeek");
                _denseShader = Gpu.Compute(FlowShaders.Search, "CSDense");
                _mendShader = Gpu.Compute(FlowShaders.Search, "CSMend");
                _calmShader = Gpu.Compute(FlowShaders.Search, "CSCalm");
            }
            catch
            {
                Gpu.Dispose();
                throw;
            }
        }

        public MotionGpu Gpu { get; }

        public GpuImage Flow => _cells!;

        public GpuImage PreviousColor => _colors[_current ^ 1]!;

        public GpuImage CurrentColor => _colors[_current]!;

        private bool HasFlow => _frames > 1;

        private bool HasPreviousFlow => _frames > 2;

        public void Resize(int width, int height, int workPixels)
        {
            ReleaseImages();
            double scale = Math.Max(1, Math.Sqrt((double)width * height / workPixels));
            Gpu.Work = new Vector4((float)(width / scale), (float)(height / scale), (float)(scale / width), (float)(scale / height));
            int w = (int)Math.Ceiling(width / scale - 0.01), h = (int)Math.Ceiling(height / scale - 0.01);
            int levels = Math.Clamp((int)Math.Log2(Math.Min(w, h) / (double)LeastSide) + 1, 1, MostLevels);
            _cells = CreateFlow(w, h, CellSize);
            _rawCells = CreateFlow(w, h, CellSize);
            _oldCells = CreateFlow(w, h, CellSize);
            _course = CreateFlow(w, h, PatchSize);
            _oldCourse = CreateFlow(w, h, PatchSize);
            for (int i = 0; i < _colors.Length; i++)
                _colors[i] = Create(w, h, Format.R8G8B8A8_UNorm);
            _luma = new GpuImage[levels];
            _patches = new GpuImage[levels];
            for (int l = 0; l < levels; l++)
            {
                _luma[l] = Create(w, h, Format.R8_UNorm, _colors.Length);
                _patches[l] = CreateFlow(w, h, PatchSize);
                if (l == levels - 1)
                    _rawTop = CreateFlow(w, h, PatchSize);
                w = (w + 1) / 2;
                h = (h + 1) / 2;
            }
            _steered = false;
            Reset();
        }

        public void Reset() => _frames = 0;

        public bool Push(ID3D11ShaderResourceView picture, Vector4 turn)
        {
            _current ^= 1;
            _frames = Math.Min(_frames + 1, 3);
            Gpu.BeginCompute();
            Gpu.SetParams(_luma[0], _luma[0], new Vector4(0, 0, 0, _current));
            Gpu.Run(_prepareShader, _luma[0], _colors[_current], 8, picture);
            for (int l = 1; l < _luma.Length; l++)
            {
                Gpu.SetParams(_luma[l], _luma[l], new Vector4(1f / _luma[l - 1].Width, 1f / _luma[l - 1].Height, 0, _current));
                Gpu.Run(_shrinkShader, _luma[l], null, 8, _luma[l - 1].Read);
            }
            if (HasFlow)
                Search(turn);
            Gpu.EndCompute();
            return HasFlow;
        }

        public void Dispose()
        {
            ReleaseImages();
            Gpu.Dispose();
        }

        private void Search(Vector4 turn)
        {
            (_oldCells, _cells) = (_cells, _oldCells);
            ID3D11ShaderResourceView? likely = HasPreviousFlow ? _oldCells!.Read : null, course = FindCourse(turn);
            int top = _luma.Length - 1;
            Gpu.SetParams(_luma[top], _patches[top], SearchArgs(top, likely, course));
            Run(_topShader, _rawTop!, 1, _luma[top].Read, null, null, course);
            Run(_mendShader, _patches[top], 8, null, null, null, null, _rawTop!.Read);
            for (int l = top - 1; l >= 0; l--)
            {
                Gpu.SetParams(_luma[l], _patches[l], SearchArgs(l, likely, course));
                Run(_seekShader, _patches[l], 8, _luma[l].Read, _patches[l + 1].Read, likely, course);
            }
            Gpu.SetParams(_luma[0], _cells!, new Vector4(_patches[0].Width, _patches[0].Height, 0, _current));
            Run(_denseShader, _rawCells!, 8, _luma[0].Read, null, null, null, _patches[0].Read);
            Run(_calmShader, _cells!, 8, _luma[0].Read, null, null, null, _rawCells!.Read);
        }

        private Vector4 SearchArgs(int level, ID3D11ShaderResourceView? likely, ID3D11ShaderResourceView? course) =>
            new(1 << level, likely != null ? 1 : 0, course != null ? 1 : 0, _current);

        private ID3D11ShaderResourceView? FindCourse(Vector4 turn)
        {
            bool continued = _steered && HasPreviousFlow;
            _steered = turn.W > 0;
            if (!_steered)
                return null;
            (_course, _oldCourse) = (_oldCourse, _course);
            Gpu.SetParams(_luma[0], _course!, turn);
            Run(_courseShader, _course!, 8, null, null, null, continued ? _oldCourse!.Read : null);
            return _course!.Read;
        }

        private void Run(ID3D11ComputeShader shader, GpuImage output, int groupSize, params ReadOnlySpan<ID3D11ShaderResourceView?> inputs) =>
            Gpu.Dispatch(shader, output, null, (output.Width + groupSize - 1) / groupSize, (output.Height + groupSize - 1) / groupSize, Ways, inputs);

        private GpuImage CreateFlow(int width, int height, int size) =>
            Create((width + size - 1) / size, (height + size - 1) / size, Format.R16G16B16A16_Float, Ways);

        private GpuImage Create(int width, int height, Format format, int layers = 0)
        {
            var image = new GpuImage(Gpu.Device, width, height, format, layers);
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
