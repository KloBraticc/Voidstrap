using Vortice.Direct3D11;

namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct WarpPicture(WarpView View, ID3D11ShaderResourceView? Image, int Left, int Top, int Width, int Height);
}
