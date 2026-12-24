namespace Voidstrap.Utility;

internal static class SkyboxPreviewLoader
{
    private const int FaceLimit = 768;

    private const int DecodeLimit = 805306368;

    public static async Task<Raster[]> LoadAsync(string packName, CancellationToken token)
    {
        string folder = packName == SkyboxImageConverter.CustomPackName
            ? SkyboxImageConverter.CustomPackDirectory
            : await SkyboxCatalog.EnsurePackAsync(packName, token).ConfigureAwait(false);
        Raster[] faces = new Raster[App.SkyboxFileNames.Length];
        await Parallel.ForAsync(
            0,
            faces.Length,
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token },
            async (index, faceToken) =>
                faces[index] = Decode(await File.ReadAllBytesAsync(Path.Combine(folder, App.SkyboxFileNames[index]), faceToken).ConfigureAwait(false))
        ).ConfigureAwait(false);
        return faces;
    }

    private static Raster Decode(byte[] bytes)
    {
        Raster face;
        if (!bytes.AsSpan().StartsWith("DDS "u8))
            face = Raster.Decode(bytes, DecodeLimit);
        else if (DdsDecoder.TryDecode(bytes, FaceLimit, out int width, out int height, out byte[] pixels))
            face = new Raster(width, height, pixels);
        else
            throw new InvalidDataException("The skybox uses a DDS format that cannot be previewed");
        return face.Width > FaceLimit || face.Height > FaceLimit
            ? face.ResizeToCover(FaceLimit, FaceLimit, RasterFilter.Bicubic)
            : face;
    }
}
