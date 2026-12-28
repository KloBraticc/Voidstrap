using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class GpuImage : IDisposable
    {
        public GpuImage(ID3D11Device device, int width, int height, Format format)
        {
            Width = width;
            Height = height;
            Texture = device.CreateTexture2D(
                new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = format,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
                }
            );
            Read = device.CreateShaderResourceView(Texture);
            Write = device.CreateUnorderedAccessView(Texture);
        }

        public int Width { get; }

        public int Height { get; }

        public ID3D11Texture2D Texture { get; }

        public ID3D11ShaderResourceView Read { get; }

        public ID3D11UnorderedAccessView Write { get; }

        public void Dispose()
        {
            Write.Dispose();
            Read.Dispose();
            Texture.Dispose();
        }
    }
}
