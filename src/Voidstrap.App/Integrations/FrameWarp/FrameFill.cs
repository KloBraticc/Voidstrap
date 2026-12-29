using System.Numerics;
using Voidstrap.Integrations.FrameGeneration;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class FrameFill : IDisposable
    {
        private const int Shrink = 4;
        private const int LeastSize = 2;

        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _gatherShader;
        private readonly ID3D11ComputeShader _downShader;
        private readonly ID3D11ComputeShader _upShader;
        private readonly List<GpuImage> _known = [];
        private readonly List<GpuImage> _filled = [];
        private Vector4 _picture;

        public FrameFill(MotionGpu gpu)
        {
            _gpu = gpu;
            _gatherShader = gpu.Compute(WarpShaders.Fill, "CSGather");
            _downShader = gpu.Compute(WarpShaders.Fill, "CSDown");
            _upShader = gpu.Compute(WarpShaders.Fill, "CSUp");
        }

        public static int Size(int size) => size / Shrink;

        public void Resize(int width, int height)
        {
            Release();
            int wide = Size(width), tall = Size(height);
            _picture = new Vector4(width / (float)wide, height / (float)tall, 0, 0);
            while (true)
            {
                _known.Add(new GpuImage(_gpu.Device, wide, tall, Format.R16G16B16A16_Float));
                if (Math.Min(wide, tall) <= LeastSize)
                    break;
                wide = (wide + 1) / 2;
                tall = (tall + 1) / 2;
                _filled.Add(new GpuImage(_gpu.Device, wide, tall, Format.R16G16B16A16_Float));
            }
        }

        public void Run(GpuImage plate, GpuImage result)
        {
            _gpu.SetParams(_known[0], plate, _picture);
            _gpu.Run(_gatherShader, _known[0], null, 8, plate.Read);
            for (int i = 1; i < _known.Count; i++)
            {
                _gpu.SetParams(_known[i], _known[i - 1], default);
                _gpu.Run(_downShader, _known[i], null, 8, _known[i - 1].Read);
            }
            for (int i = _known.Count - 1; i >= 0; i--)
            {
                bool last = i == _known.Count - 1;
                GpuImage above = last ? _known[i] : _filled[i];
                _gpu.SetParams(_known[i], above, default);
                _gpu.Run(_upShader, i == 0 ? result : _filled[i - 1], null, 8, _known[i].Read, above.Read);
            }
        }

        public void Dispose() => Release();

        private void Release()
        {
            foreach (GpuImage image in _known)
                image.Dispose();
            foreach (GpuImage image in _filled)
                image.Dispose();
            _known.Clear();
            _filled.Clear();
        }
    }
}
