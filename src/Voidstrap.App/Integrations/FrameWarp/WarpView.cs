using System.Numerics;
using Voidstrap.Integrations.FrameGeneration;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpView(ID3D11Device device, int pictureWidth, int pictureHeight, int width, int height, int rimX, int rimY, int cellsX, int cellsY) : IDisposable
    {
        public const int Sights = 64;

        public GpuImage Clean { get; } = new(device, pictureWidth, pictureHeight, Format.R8G8B8A8_UNorm);

        public GpuImage Matte { get; } = new(device, width, height, Format.R8G8_UNorm);

        public GpuImage Near { get; } = new(device, cellsX, cellsY, Format.R16G16_Float);

        public GpuImage Flow { get; } = new(device, cellsX, cellsY, Format.R16G16B16A16_Float);

        public GpuImage Plate { get; } = new(device, width + rimX * 2, height + rimY * 2, Format.R16G16B16A16_Float);

        public GpuImage Around { get; } = new(device, Sights, 4, Format.R16_Float);

        public GpuImage Fill { get; } = new(device, FrameFill.Size(width + rimX * 2), FrameFill.Size(height + rimY * 2), Format.R16G16B16A16_Float);

        public double FrameMs { get; set; }

        public double OldMs { get; set; }

        public double Focal { get; set; }

        public Vector4 Turn { get; set; }

        public Vector3 Step { get; set; }

        public bool Cut { get; set; }

        public void Dispose()
        {
            Clean.Dispose();
            Matte.Dispose();
            Near.Dispose();
            Flow.Dispose();
            Plate.Dispose();
            Fill.Dispose();
            Around.Dispose();
        }
    }
}
