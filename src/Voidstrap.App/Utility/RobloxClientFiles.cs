namespace Voidstrap.Utility;

internal static class RobloxClientFiles
{
    private static readonly string[] BrowsedFolders = ["content", "ExtraContent", "PlatformContent", "shaders"];

    private static readonly EnumerationOptions EveryFile = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
    };

    public static List<RobloxClientFile> Read(string root, CancellationToken token)
    {
        Dictionary<string, RobloxClientFile> files = new(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in BrowsedFolders.Select(name => Path.Combine(root, name)).Where(Directory.Exists))
        {
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", EveryFile))
            {
                token.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, file.FullName);
                files[relative] = new RobloxClientFile(relative, file.FullName, file.Length, file.LastWriteTime);
            }
        }
        if (Directory.Exists(Paths.Mods))
        {
            foreach (FileInfo file in new DirectoryInfo(Paths.Mods).EnumerateFiles("*", EveryFile))
            {
                string relative = Path.GetRelativePath(Paths.Mods, file.FullName);
                if (IsBrowsed(relative))
                    files[relative] = Known(files, relative, file) with { ReplacementPath = file.FullName };
            }
        }
        token.ThrowIfCancellationRequested();
        foreach (ManagedModFile mod in ManagedModStore.ScanEnabledFiles().Files.Where(static mod => IsBrowsed(mod.Relative)))
            files[mod.Relative] = Known(files, mod.Relative, new FileInfo(mod.Source)) with { ModPath = mod.Source, ModName = mod.Mod.Name };
        return [.. files.Values];
    }

    private static RobloxClientFile Known(Dictionary<string, RobloxClientFile> files, string relative, FileInfo source) =>
        files.TryGetValue(relative, out RobloxClientFile? known) ? known : new RobloxClientFile(relative, source.FullName, source.Length, source.LastWriteTime);

    private static bool IsBrowsed(string relative) =>
        BrowsedFolders.Contains(relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0], StringComparer.OrdinalIgnoreCase);
}
