using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voidstrap.Integrations;

internal sealed class WindowControlMarkers
{
    private const string PresenceFile = "enabled.png";
    private const int PermissionCount = 6;

    private readonly string? _folder;

    public WindowControlMarkers(int processId)
    {
        string? root = Path.GetDirectoryName(RobloxPlayerGuard.ReadExecutablePath(processId));
        if (root != null && Directory.Exists(Path.Combine(root, "content")))
            _folder = Path.Combine(root, "content", "bloxstrap");
    }

    public void Publish(long universeId, bool move, bool title, bool transparency)
    {
        if (_folder == null)
            return;
        Directory.CreateDirectory(_folder);
        string permissionFile = universeId > 0 ? universeId.ToString(CultureInfo.InvariantCulture) + ".png" : PresenceFile;
        foreach (string file in OwnFiles(_folder))
        {
            string name = Path.GetFileName(file);
            if (!name.Equals(PresenceFile, StringComparison.OrdinalIgnoreCase) && !name.Equals(permissionFile, StringComparison.OrdinalIgnoreCase))
                File.Delete(file);
        }
        File.WriteAllBytes(Path.Combine(_folder, PresenceFile), Encode(true));
        if (universeId > 0)
            File.WriteAllBytes(Path.Combine(_folder, permissionFile), Encode(move, title, transparency, false, false, false));
    }

    public void Remove()
    {
        if (_folder == null || !Directory.Exists(_folder))
            return;
        foreach (string file in OwnFiles(_folder))
            File.Delete(file);
        if (!Directory.EnumerateFileSystemEntries(_folder).Any())
            Directory.Delete(_folder);
    }

    private static string[] OwnFiles(string folder)
    {
        return
        [
            .. Directory
                .GetFiles(folder, "*.png")
                .Where(static file =>
                    Path.GetFileName(file).Equals(PresenceFile, StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileNameWithoutExtension(file).All(char.IsAsciiDigit)
                ),
        ];
    }

    private static byte[] Encode(params ReadOnlySpan<bool> flags)
    {
        byte[] pixels = new byte[Math.Min(flags.Length, PermissionCount) * 4];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = flags[i / 4] ? byte.MaxValue : byte.MinValue;
        BitmapSource image = BitmapSource.Create(pixels.Length / 4, 1, 96, 96, PixelFormats.Bgra32, null, pixels, pixels.Length);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
