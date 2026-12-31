using Voidstrap.Integrations;

namespace Voidstrap.Utility;

internal static partial class FileReplacement
{
    private const int JpegQuality = 95;

    private const long MaxSourceBytes = 256L * 1024 * 1024;

    public static string PathFor(string relative) => Path.Combine(Paths.Mods, relative);

    public static string ScaleGroupOf(string relative) => ScaleSuffix.Replace(relative, "");

    public static async Task ReplaceAsync(RobloxClientFile file, string source, bool keepSize, CancellationToken token = default)
    {
        await ModsFolder.Gate.WaitAsync(token);
        try
        {
            await Task.Run(() => Write(file, source, keepSize, token), token);
        }
        finally
        {
            ModsFolder.Gate.Release();
        }
    }

    public static async Task RestoreAsync(string relative)
    {
        string path = PathFor(relative);
        await ModsFolder.Gate.WaitAsync();
        try
        {
            if (File.Exists(path))
                await RecycleBin.SendAsync(path);
            RemoveEmptyFolders(Path.GetDirectoryName(path));
        }
        finally
        {
            ModsFolder.Gate.Release();
        }
    }

    public static void WriteImage(string relative, Raster image)
    {
        byte[] content = Path.GetExtension(relative).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => image.EncodeJpeg(JpegQuality),
            ".bmp" => image.EncodeBmp(),
            _ => image.EncodePng(),
        };
        AtomicFile.Write(PathFor(relative), content);
    }

    private static void Write(RobloxClientFile file, string source, bool keepSize, CancellationToken token)
    {
        if (new FileInfo(source).Length is 0 or > MaxSourceBytes)
            throw WrongType(file);
        string extension = Path.GetExtension(source).ToLowerInvariant();
        if (file.IsEditableImage)
        {
            WriteImage(file, source, extension, keepSize);
            return;
        }
        if (file.Kind == RobloxFileKind.Font)
        {
            byte[] font = File.ReadAllBytes(source);
            if (!FontFile.IsReadable(font))
                throw WrongType(file);
            AtomicFile.Write(PathFor(file.Relative), font);
            return;
        }
        if (extension == file.Extension)
        {
            AtomicFile.Write(PathFor(file.Relative), File.ReadAllBytes(source));
            return;
        }
        if (file.Kind != RobloxFileKind.Sound || file.Extension != ".ogg")
            throw WrongType(file);
        string target = PathFor(file.Relative);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".ogg";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            if (!AudioGain.TryApplyGain(source, temporary, 1.0, token, out string error))
                throw new InvalidDataException(error);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void WriteImage(RobloxClientFile file, string source, string extension, bool keepSize)
    {
        byte[] content = File.ReadAllBytes(source);
        if (!Raster.TryIdentify(content, out int width, out int height))
            throw WrongType(file);
        bool resize = ReadSize(file.InstalledPath) is { } size && keepSize && (size.Width != width || size.Height != height);
        if (!resize && extension == file.Extension)
        {
            AtomicFile.Write(PathFor(file.Relative), content);
            return;
        }
        Raster image = Raster.Decode(content);
        if (resize && ReadSize(file.InstalledPath) is { } wanted)
            image = image.ResizeToPad(wanted.Width, wanted.Height, RasterFilter.Lanczos3);
        WriteImage(file.Relative, image);
    }

    public static (int Width, int Height)? ReadSize(string path)
    {
        try
        {
            return Raster.TryIdentify(File.ReadAllBytes(path), out int width, out int height) ? (width, height) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static InvalidDataException WrongType(RobloxClientFile file) =>
        new(string.Format(Strings.Ui_ModExplorer_WrongType, file.Kind == RobloxFileKind.Font ? "TTF, OTF, TTC" : file.Extension.TrimStart('.').ToUpperInvariant()));

    private static void RemoveEmptyFolders(string? folder)
    {
        string root = Path.GetFullPath(Paths.Mods);
        while (folder != null && folder.Length > root.Length && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder);
        }
    }

    [GeneratedRegex("@[23]x(?=\\.[^.]+$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScaleSuffix { get; }
}
