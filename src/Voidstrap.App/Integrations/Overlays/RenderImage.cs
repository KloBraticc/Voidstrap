using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed class RenderImage : IDisposable
    {
        public RenderImage(ID3D11Device device, int width, int height, Format format = Format.B8G8R8A8_UNorm)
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
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                }
            );
            Read = device.CreateShaderResourceView(Texture);
            Target = device.CreateRenderTargetView(Texture);
        }

        public int Width { get; }

        public int Height { get; }

        public ID3D11Texture2D Texture { get; }

        public ID3D11ShaderResourceView Read { get; }

        public ID3D11RenderTargetView Target { get; }

        public double CapturedMs { get; set; }

        public void Dispose()
        {
            Target.Dispose();
            Read.Dispose();
            Texture.Dispose();
        }
    }
}
