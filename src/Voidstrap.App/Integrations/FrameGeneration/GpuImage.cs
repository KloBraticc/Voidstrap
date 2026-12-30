using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class GpuImage : IDisposable
    {
        public GpuImage(ID3D11Device device, int width, int height, Format format, int layers = 0)
        {
            Width = width;
            Height = height;
            Texture = device.CreateTexture2D(
                new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = (uint)Math.Max(1, layers),
                    Format = format,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
                }
            );
            Read = device.CreateShaderResourceView(
                Texture,
                layers == 0 ? null : new ShaderResourceViewDescription(Texture, ShaderResourceViewDimension.Texture2DArray, format)
            );
            Write = device.CreateUnorderedAccessView(
                Texture,
                layers == 0 ? null : new UnorderedAccessViewDescription(Texture, UnorderedAccessViewDimension.Texture2DArray, format)
            );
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
