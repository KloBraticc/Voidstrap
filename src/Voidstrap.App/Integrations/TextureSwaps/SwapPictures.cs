using Voidstrap.Utility;

namespace Voidstrap.Integrations.TextureSwaps;

// Lets the user pick their own pictures. Only small gray copies are kept, where bright means high.
internal sealed partial class SwapPictures(string title, string description, string folderName, int most) : SwapOption(title, description)
{
    public const string Filter = "Images|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.tga;*.qoi|All files|*.*";

    private const int Side = 256;

    private const int MaxSide = 4096;

    private const long MaxFileBytes = 64L * 1024 * 1024;

    private const int MaxAnimationPictures = 600;

    public string Folder => Path.Combine(TextureSwaps.Root, folderName);

    public bool HasPictures => FindFiles().Length > 0;

    public override string Describe(AppSettings settings) =>
        string.Join(' ', FindFiles().Select(static file => new FileInfo(file)).Select(static file => file.Length + "@" + file.LastWriteTimeUtc.Ticks));

    public IReadOnlyList<NormalMap> Load(int width, int height) =>
        [.. FindFiles().Select(file => NormalMap.FromHeights(ToHeights(Raster.Load(file).Resize(width, height)), width, height))];

    // Throws an InvalidDataException that can be shown to the user
    public void Import(IReadOnlyList<string> paths)
    {
        List<byte[]> pictures = [];
        // Numbers count as numbers, so picture 2 comes before picture 10
        foreach (string path in paths.OrderBy(static path => NumberPattern.Replace(path, static number => number.Value.PadLeft(12, '0')), StringComparer.OrdinalIgnoreCase))
            if (pictures.Count < most)
                pictures.AddRange(Read(path, most - pictures.Count));
        if (pictures.Count == 0)
            throw new InvalidDataException("No images were chosen.");

        string staging = Folder + ".new";
        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        for (int index = 0; index < pictures.Count; index++)
            ToPicture(pictures[index]).SavePng(Path.Combine(staging, "frame_" + index.ToString("00", CultureInfo.InvariantCulture) + ".png"));
        Clear();
        Directory.Move(staging, Folder);
    }

    public void Clear()
    {
        if (Directory.Exists(Folder))
            Directory.Delete(Folder, true);
    }

    private string[] FindFiles() =>
        Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder, "frame_*.png").Order(StringComparer.Ordinal).Take(most)] : [];

    private static byte[][] Read(string path, int count)
    {
        FileInfo file = new(path);
        if (!file.Exists || file.Length == 0)
            throw new InvalidDataException(file.Name + " is empty or no longer there.");
        if (file.Length > MaxFileBytes)
            throw new InvalidDataException("Choose images smaller than 64 MB.");
        byte[] bytes = File.ReadAllBytes(path);
        if (!Raster.TryIdentify(bytes, out int sourceWidth, out int sourceHeight))
            throw new InvalidDataException(file.Name + " is not an image format that can be used.");
        if (sourceWidth > MaxSide || sourceHeight > MaxSide)
            throw new InvalidDataException("Use images that are 4096 pixels or smaller on each side.");
        using NativeAnimation? animation = NativeAnimation.TryOpen(bytes, Side, Side);
        if (animation == null)
            return [ToHeights(Raster.Decode(bytes).Resize(Side, Side))];

        // The animation starts over at its end. A long one is thinned out, so all of it still plays.
        List<byte[]> pictures = [];
        byte[] pixels = new byte[animation.Width * animation.Height * 4];
        while (pictures.Count < MaxAnimationPictures && animation.TryReadFrame(pixels, out _, out int index) && index == pictures.Count)
            pictures.Add(ToHeights(new Raster(animation.Width, animation.Height, pixels).Resize(Side, Side)));
        int kept = Math.Min(count, pictures.Count);
        return [.. Enumerable.Range(0, kept).Select(index => pictures[index * pictures.Count / kept])];
    }

    private static byte[] ToHeights(Raster picture)
    {
        byte[] heights = new byte[picture.Width * picture.Height];
        for (int index = 0; index < heights.Length; index++)
        {
            ReadOnlySpan<byte> pixel = picture.Pixels.AsSpan(index * 4, 4);
            heights[index] = (byte)(pixel[2] * 0.2126f + pixel[1] * 0.7152f + pixel[0] * 0.0722f + 0.5f);
        }
        return heights;
    }

    private static Raster ToPicture(byte[] heights)
    {
        Raster picture = Raster.Blank(Side, Side);
        for (int index = 0; index < heights.Length; index++)
        {
            Span<byte> pixel = picture.Pixels.AsSpan(index * 4, 4);
            pixel[..3].Fill(heights[index]);
            pixel[3] = 255;
        }
        return picture;
    }

    [GeneratedRegex("[0-9]+")]
    private static partial Regex NumberPattern { get; }
}
