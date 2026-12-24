using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class GpuImage : IDisposable
    {
        private readonly ID3D11Texture2D _texture;

        public GpuImage(ID3D11Device device, int width, int height, Format format)
        {
            Width = width;
            Height = height;
            _texture = device.CreateTexture2D(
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
            Read = device.CreateShaderResourceView(_texture);
            Write = device.CreateUnorderedAccessView(_texture);
        }

        public int Width { get; }

        public int Height { get; }

        public ID3D11ShaderResourceView Read { get; }

        public ID3D11UnorderedAccessView Write { get; }

        public void Dispose()
        {
            Write.Dispose();
            Read.Dispose();
            _texture.Dispose();
        }
    }
}
