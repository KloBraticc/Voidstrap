using System.Buffers.Binary;
using System.Security.Cryptography;
using Voidstrap.Utility;

namespace Voidstrap.Integrations.TextureSwaps;

// Older versions of Voidstrap put these textures into the user's mods folder. This takes back exactly those files, once.
internal static class LegacyTextureMods
{
    private const string LogIdent = "LegacyTextureMods";

    private const string BackupSuffix = ".bak2";

    private const int PlaceholderBytes = 384;

    private static readonly string[] PlaceholderFiles =
    [
        "PlatformContent/pc/textures/studs.dds",
        "PlatformContent/pc/textures/brdfLUT.dds",
        "PlatformContent/pc/textures/wangIndex.dds",
        "content/textures/particles/fire_main.dds",
        "content/textures/particles/fire_sparks_main.dds",
        "content/textures/particles/explosion01_core_main.dds",
        "content/textures/particles/explosion01_implosion_main.dds",
        "content/textures/particles/explosion01_shockwave_main.dds",
        "content/textures/particles/explosion01_smoke_main.dds",
        "content/textures/particles/forcefield_glow_main.dds",
        "content/textures/particles/forcefield_vortex_main.dds",
        "content/textures/particles/smoke_main.dds",
        "content/textures/particles/sparkles_main.dds",
    ];

    private static readonly string[] BackedUpFiles =
    [
        .. PlaceholderFiles,
        "PlatformContent/pc/terrain/materials.json",
        "PlatformContent/pc/terrain/materials2022.json",
    ];

    private static string StateFolder => Path.Combine(Paths.Data, "FileMods");

    public static void CleanUp()
    {
        // The old folder goes away at the end, so this runs again if something was in the way
        if (Directory.Exists(TextureSwaps.Root) && !Directory.Exists(StateFolder))
            return;
        ModsFolder.Gate.Wait();
        try
        {
            RemoveOwnFiles();
            RemovePlaceholders();
            RestoreBackups();
            string pictures = Path.Combine(StateFolder, "WaterFrames");
            Directory.CreateDirectory(TextureSwaps.Root);
            if (Directory.Exists(pictures) && !WaterSwap.Pictures.HasPictures)
                Directory.Move(pictures, WaterSwap.Pictures.Folder);
            if (Directory.Exists(StateFolder))
                Directory.Delete(StateFolder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LogIdent, "The textures of an older Voidstrap could not be removed yet: " + ex.Message);
        }
        finally
        {
            ModsFolder.Gate.Release();
        }
    }

    // A file the user changed or put there since has another hash and stays
    private static void RemoveOwnFiles()
    {
        int removed = 0;
        foreach ((string path, string hash) in ReadList(Path.Combine(StateFolder, "Owned.json")))
        {
            string file = Path.Combine(Paths.Mods, path);
            if (!File.Exists(file) || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) != hash)
                continue;
            Remove(file);
            removed++;
        }
        if (removed > 0)
            App.Logger.WriteLine(LogIdent, $"Removed {removed} textures from the mods folder, they have a folder of their own now");
    }

    private static Dictionary<string, string> ReadList(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (JsonException ex)
        {
            App.Logger.WriteWarning(LogIdent, "The list of an older Voidstrap is damaged: " + ex.Message);
            return [];
        }
    }

    private static void RemovePlaceholders()
    {
        foreach (string file in PlaceholderFiles.Select(static path => Path.Combine(Paths.Mods, path)).Where(IsPlaceholder))
            Remove(file);
    }

    // Before that, the files inside the Roblox folder were changed directly
    private static void RestoreBackups()
    {
        string versions = Path.Combine(Paths.Base, "RblxVersions");
        if (!Directory.Exists(versions))
            return;
        foreach (string file in Directory.EnumerateDirectories(versions).SelectMany(static version => BackedUpFiles.Select(path => Path.Combine(version, path))))
        {
            string backup = file + BackupSuffix;
            if (!File.Exists(backup))
                continue;
            if (!IsPlaceholder(backup))
                Filesystem.CopyWritableFile(backup, file);
            Filesystem.DeleteWritableFile(backup);
        }
    }

    private static bool IsPlaceholder(string file)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != PlaceholderBytes)
            return false;
        ReadOnlySpan<byte> bytes = File.ReadAllBytes(file);
        return bytes.StartsWith("DDS "u8)
            && BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]) == 16
            && BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]) == 16
            && BinaryPrimitives.ReadUInt32LittleEndian(bytes[88..]) == 8;
    }

    private static void Remove(string file)
    {
        Filesystem.DeleteWritableFile(file);
        string mods = Path.GetFullPath(Paths.Mods);
        for (string? folder = Path.GetDirectoryName(file); folder != null; folder = Path.GetDirectoryName(folder))
        {
            if (Path.GetFullPath(folder).Length <= mods.Length || Directory.EnumerateFileSystemEntries(folder).Any())
                return;
            Directory.Delete(folder);
        }
    }
}
