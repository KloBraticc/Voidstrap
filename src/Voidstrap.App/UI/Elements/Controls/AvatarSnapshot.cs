using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

internal static class AvatarSnapshot
{
    private const int Magic = 0x31505641;

    private const int MaxSide = 2048;

    public static BitmapSource? Read(string? path)
    {
        const string LOG_IDENT = "AvatarSnapshot::Read";
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        try
        {
            using FileStream file = File.OpenRead(path);
            using BinaryReader reader = new(file);
            if (reader.ReadInt32() != Magic)
                return null;
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            if (width is <= 0 or > MaxSide || height is <= 0 or > MaxSide)
                return null;
            byte[] pixels = new byte[width * height * 4];
            using DeflateStream packed = new(file, CompressionMode.Decompress);
            packed.ReadExactly(pixels);
            BitmapSource picture = BitmapSource.Create(width, height, 96.0, 96.0, PixelFormats.Pbgra32, null, pixels, width * 4);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The last avatar picture could not be read: " + ex.Message);
            return null;
        }
    }

    public static Task WriteAsync(string path, int[] frame, int width, int height)
    {
        using MemoryStream output = new();
        using (BinaryWriter writer = new(output, Encoding.UTF8, true))
        {
            writer.Write(Magic);
            writer.Write(width);
            writer.Write(height);
        }
        using (DeflateStream packed = new(output, CompressionLevel.Fastest, true))
            packed.Write(MemoryMarshal.AsBytes(frame.AsSpan(0, width * height)));
        return RobloxAvatar.SaveCacheAsync(path, output.ToArray());
    }
}
