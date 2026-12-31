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
        return ToPicture(new Raster(width, height, pixels));
    }

    public static BitmapSource ToPicture(Raster raster)
    {
        BitmapSource picture = BitmapSource.Create(raster.Width, raster.Height, 96, 96, PixelFormats.Bgra32, null, raster.Pixels, raster.Width * 4);
        picture.Freeze();
        return picture;
    }
}
