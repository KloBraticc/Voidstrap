using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voidstrap.Integrations;

internal static class AssetImage
{
    private static readonly byte[] DdsMagic = "DDS "u8.ToArray();

    public static bool IsDds(byte[] data) => data.AsSpan().StartsWith(DdsMagic);

    public static BitmapSource? Decode(byte[] data, int maxWidth = 0)
    {
        if (KtxDecoder.IsKtx(data))
            return KtxDecoder.DecodeToBitmap(data);
        if (!IsDds(data))
            return SafeImaging.FromBytes(data, maxWidth);
        if (!DdsDecoder.TryDecode(data, maxWidth > 0 ? maxWidth : int.MaxValue, out int width, out int height, out byte[] pixels))
            return null;
        BitmapSource picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        picture.Freeze();
        return picture;
    }
}
