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
        private const int Blurs = 6;
        private const double GuardShare = 0.4;

        private readonly MotionGpu _gpu;
        private readonly ID3D11ComputeShader _gatherShader;
        private readonly ID3D11ComputeShader _downShader;
        private readonly ID3D11ComputeShader _upShader;
        private readonly List<GpuImage> _known = [];
        private readonly List<GpuImage> _filled = [];
        private readonly ID3D11ShaderResourceView[] _blurs = new ID3D11ShaderResourceView[Blurs];
        private Vector4 _picture;
        private Vector4 _place;

        public FrameFill(MotionGpu gpu)
        {
            _gpu = gpu;
            _gatherShader = gpu.Compute(WarpShaders.Fill, "CSGather");
            _downShader = gpu.Compute(WarpShaders.Fill, "CSDown");
            _upShader = gpu.Compute(WarpShaders.Fill, "CSUp");
            Shader = gpu.Pixel(WarpShaders.Fill, "PSFill");
        }

        public ID3D11PixelShader Shader { get; }

        public ReadOnlySpan<ID3D11ShaderResourceView?> Read => _blurs;

        public static int Guard(int size) => (int)(size * GuardShare);

        public static int Size(int size) => (size + Guard(size) * 2) / Shrink;

        public void Resize(int width, int height)
        {
            Release();
            int wide = width / Shrink, tall = height / Shrink;
            _picture = new Vector4(width / (float)wide, height / (float)tall, FrameWarper.Guard(width), FrameWarper.Guard(height));
            _place = new Vector4(
                (width + Guard(width) * 2) / (Size(width) * _picture.X),
                (height + Guard(height) * 2) / (Size(height) * _picture.Y),
                Guard(width) / _picture.X,
                Guard(height) / _picture.Y
            );
            while (true)
            {
                _known.Add(new GpuImage(_gpu.Device, wide, tall, Format.R16G16B16A16_Float));
                _filled.Add(new GpuImage(_gpu.Device, wide, tall, Format.R16G16B16A16_Float));
                if (Math.Min(wide, tall) <= LeastSize)
                    break;
                wide = (wide + 1) / 2;
                tall = (tall + 1) / 2;
            }
            for (int i = 0; i < Blurs; i++)
                _blurs[i] = _filled[Math.Min(i, _filled.Count - 1)].Read;
        }

        public void Run(GpuImage plate)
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
                GpuImage above = _known[last ? i : i + 1];
                _gpu.SetParams(_known[i], above, default);
                _gpu.Run(_upShader, _filled[i], null, 8, _known[i].Read, last ? above.Read : _filled[i + 1].Read);
            }
            _gpu.SetParams(_known[0], _known[0], _place);
        }

        public static Matrix4x4 Cover(ReadOnlySpan<Matrix4x4> strips, int width, int height)
        {
            Matrix4x4 first = strips[0], last = strips[^1];
            Vector2 centre = new Vector2(width, height) / 2, shift = Moved(strips[strips.Length / 2], centre) - centre;
            float side = shift.X > 0 ? 0 : width, level = shift.Y > 0 ? 0 : height;
            Vector2 top = Moved(first, new Vector2(side, 0)), bottom = Moved(last, new Vector2(side, height)), corner = level == 0 ? top : bottom;
            Vector2 across = (corner - Moved(level == 0 ? first : last, new Vector2(centre.X, level))) / (side - centre.X), down = (bottom - top) / height;
            float beside = side == 0 ? Math.Max(top.X, bottom.X) : width - Math.Min(top.X, bottom.X);
            float rise = across.Y / across.X, far = corner.Y + rise * (width - side - corner.X), over = level == 0 ? Math.Max(corner.Y, far) : height - Math.Min(corner.Y, far);
            across *= Math.Max(1, beside / (across.X * Guard(width)));
            down *= Math.Max(1, over / (down.Y * Guard(height)));
            Vector2 origin = corner - across * side - down * level;
            return new Matrix4x4(across.X, across.Y, 0, 0, down.X, down.Y, 0, 0, 0, 0, 1, 0, origin.X, origin.Y, 0, 1);
        }

        public void Dispose() => Release();

        private static Vector2 Moved(in Matrix4x4 m, Vector2 at) =>
            new Vector2(at.X * m.M11 + at.Y * m.M21 + m.M41, at.X * m.M12 + at.Y * m.M22 + m.M42) / (at.X * m.M14 + at.Y * m.M24 + m.M44);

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
