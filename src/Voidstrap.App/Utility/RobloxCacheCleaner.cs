using System.Collections.Concurrent;
using System.IO.Enumeration;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

internal readonly record struct RobloxCacheCleanResult(int Files, long Bytes, int InUse);

internal static class RobloxCacheCleaner
{
    private const string TrashPrefix = "voidstrap-trash-";

    private const int DatabaseAttempts = 4;

    private const int RetryDelayMs = 150;

    private static readonly int DeleteWorkers = Math.Clamp(Environment.ProcessorCount, 2, 8);

    private static readonly string[] DatabaseFiles = ["rbx-storage.db", "rbx-storage.db-wal", "rbx-storage.db-shm"];

    private static readonly string[] StorageEntries =
    [
        "rbx-storage",
        "rbx-storage-sc",
        "rbx-storage.id",
        "shadercachevk.bin",
        RobloxLocalReset.BackupFolderName,
    ];

    private static readonly EnumerationOptions EveryEntry = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    private static readonly EnumerationOptions EveryEntryBelow = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
    };

    private readonly record struct CacheFile(string Path, long Length, bool ReadOnly);

    public static RobloxCacheCleanResult Clean()
    {
        const string LOG_IDENT = "RobloxCacheCleaner::Clean";

        Stopwatch timer = Stopwatch.StartNew();
        List<string> doomed = [];
        int lockedDatabases = 0;
        lock (RobloxAssetCache.StorageGate)
        {
            foreach ((string root, string pattern) in CacheRoots())
                SetAside(root, Entries(root, pattern), doomed);
            foreach (string root in StorageRoots())
            {
                if (!SetStorageAside(root, doomed))
                    lockedDatabases++;
            }
        }
        long asideMs = timer.ElapsedMilliseconds;
        RobloxCacheCleanResult result = Purge(doomed);
        result = result with { InUse = result.InUse + lockedDatabases };
        App.Logger?.WriteLine(
            LOG_IDENT,
            $"Removed {result.Files} files and {Utilities.FormatBytes(result.Bytes)}, {result.InUse} in use, moved aside in {asideMs} ms, finished in {timer.ElapsedMilliseconds} ms"
        );
        return result;
    }

    public static void RemoveLeftovers()
    {
        const string LOG_IDENT = "RobloxCacheCleaner::RemoveLeftovers";

        try
        {
            List<string> leftovers = [.. CacheRoots().Select(static cache => cache.Root).Concat(StorageRoots()).SelectMany(Leftovers)];
            if (leftovers.Count == 0)
                return;
            RobloxCacheCleanResult result = Purge(leftovers);
            App.Logger?.WriteLine(LOG_IDENT, $"Finished an interrupted cache clean, removed {result.Files} files");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "An interrupted cache clean could not be finished: " + ex.Message);
        }
    }

    private static List<(string Root, string Pattern)> CacheRoots()
    {
        bool rosemary = Platform.UsesLinuxHost && LinuxRuntimeChoice.PlayerUsesRosemary;
        List<(string, string)> roots = [(Paths.RobloxCache, rosemary ? "com.roblox*" : "*")];
        if (OperatingSystem.IsMacOS())
            roots.Add((Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches"), "com.roblox*"));
        return roots;
    }

    private static string[] StorageRoots()
    {
        if (!Platform.UsesLinuxHost)
        {
            return OperatingSystem.IsWindows()
                ? [RobloxLocalReset.Root, Path.Combine(Path.GetDirectoryName(RobloxLocalReset.Root)!, "RobloxPCGDK")]
                : [RobloxLocalReset.Root];
        }
        if (LinuxRuntimeChoice.PlayerUsesMocktail && Platform.RuntimeHost is LinuxPlatformHost host)
            return [host.MocktailRuntime.RobloxAppDataRoot];
        if (LinuxRuntimeChoice.PlayerUsesRosemary)
            return [LinuxRosemary.GuestRobloxRoot];
        return [Path.GetFullPath(Path.Combine(Paths.RobloxCache, "..", "..", "data", "sober", "appData"))];
    }

    private static List<FileSystemInfo> Entries(string root, string pattern)
    {
        try
        {
            return Directory.Exists(root) ? [.. new DirectoryInfo(root).EnumerateFileSystemInfos(pattern, EveryEntry)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning("RobloxCacheCleaner::Entries", "A cache folder could not be read: " + ex.Message);
            return [];
        }
    }

    private static IEnumerable<string> Leftovers(string root)
    {
        return Entries(root, "*" + TrashPrefix + "*").OfType<DirectoryInfo>().Where(static folder => !IsLink(folder)).Select(static folder => folder.FullName);
    }

    private static void SetAside(string root, IEnumerable<FileSystemInfo> entries, List<string> doomed)
    {
        string trash = NewTrash(root);
        bool moved = false;
        foreach (FileSystemInfo entry in entries)
        {
            if (entry is DirectoryInfo && IsLink(entry))
                continue;
            if (!entry.Name.Contains(TrashPrefix, StringComparison.Ordinal) && TryMove(entry.FullName, trash))
                moved = true;
            else
                doomed.Add(entry.FullName);
        }
        if (moved)
            doomed.Add(trash);
    }

    private static bool SetStorageAside(string root, List<string> doomed)
    {
        if (!Directory.Exists(root))
            return true;
        doomed.AddRange(Leftovers(root));
        string trash = NewTrash(root);
        if (!TryMoveDatabase(root, trash))
            return false;
        if (Directory.Exists(trash))
            doomed.Add(trash);
        List<FileSystemInfo> entries = [];
        foreach (string path in StorageEntries.Select(name => Path.Combine(root, name)))
        {
            DirectoryInfo folder = new(path);
            if (!folder.Exists)
            {
                if (File.Exists(path))
                    entries.Add(new FileInfo(path));
            }
            else if (IsLink(folder))
                SetAside(path, Entries(path, "*"), doomed);
            else
                entries.Add(folder);
        }
        SetAside(root, entries, doomed);
        return true;
    }

    private static bool TryMoveDatabase(string root, string trash)
    {
        const string LOG_IDENT = "RobloxCacheCleaner::TryMoveDatabase";

        for (int attempt = 1; ; attempt++)
        {
            List<string> moved = [];
            string? blocked = null;
            foreach (string name in DatabaseFiles)
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path))
                    continue;
                if (!TryMove(path, trash))
                {
                    blocked = name;
                    break;
                }
                moved.Add(name);
            }
            if (blocked is null)
                return true;
            foreach (string name in moved)
                TryMove(Path.Combine(trash, name), root);
            if (attempt == DatabaseAttempts)
            {
                App.Logger?.WriteLine(LOG_IDENT, blocked + " is in use, the asset cache next to it was kept so both stay in step");
                DeleteFolder(trash);
                return false;
            }
            Thread.Sleep(RetryDelayMs);
        }
    }

    private static bool TryMove(string source, string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, Path.GetFileName(source));
            if (Directory.Exists(source))
                Directory.Move(source, target);
            else
                File.Move(source, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static RobloxCacheCleanResult Purge(List<string> doomed)
    {
        const string LOG_IDENT = "RobloxCacheCleaner::Purge";

        List<CacheFile> files = [];
        List<string> folders = [];
        foreach (string path in doomed)
            Collect(path, files, folders);

        ConcurrentBag<CacheFile> stubborn = [];
        Parallel.ForEach(
            files,
            new ParallelOptions { MaxDegreeOfParallelism = DeleteWorkers },
            file =>
            {
                if (!TryDelete(file))
                    stubborn.Add(file);
            }
        );
        List<CacheFile> kept = [];
        if (!stubborn.IsEmpty)
        {
            Thread.Sleep(RetryDelayMs);
            kept = [.. stubborn.Where(static file => !TryDelete(file))];
        }

        int keptFolders = folders.OrderByDescending(static folder => folder.Length).Count(static folder => !DeleteFolder(folder));
        if (kept.Count > 0 || keptFolders > 0)
            App.Logger?.WriteLine(LOG_IDENT, $"{kept.Count} files and {keptFolders} folders are still in use");
        return new RobloxCacheCleanResult(files.Count - kept.Count, files.Sum(static file => file.Length) - kept.Sum(static file => file.Length), kept.Count);
    }

    private static void Collect(string path, List<CacheFile> files, List<string> folders)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                FileInfo file = new(path);
                if (file.Exists)
                    files.Add(new CacheFile(path, file.Length, file.IsReadOnly));
                return;
            }
            folders.Add(path);
            FileSystemEnumerable<(CacheFile File, bool Folder)> entries = new(
                path,
                static (ref FileSystemEntry entry) => (new CacheFile(entry.ToFullPath(), entry.IsDirectory ? 0 : entry.Length, (entry.Attributes & FileAttributes.ReadOnly) != 0), entry.IsDirectory),
                EveryEntryBelow
            )
            {
                ShouldRecursePredicate = static (ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0,
            };
            foreach ((CacheFile file, bool folder) in entries)
            {
                if (folder)
                    folders.Add(file.Path);
                else
                    files.Add(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning("RobloxCacheCleaner::Collect", "A cache folder could not be listed: " + ex.Message);
        }
    }

    private static bool TryDelete(CacheFile file)
    {
        try
        {
            if (file.ReadOnly)
                File.SetAttributes(file.Path, FileAttributes.Normal);
            File.Delete(file.Path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool DeleteFolder(string path)
    {
        try
        {
            DirectoryInfo folder = new(path);
            if (!folder.Exists)
                return true;
            if ((folder.Attributes & FileAttributes.ReadOnly) != 0)
                folder.Attributes &= ~FileAttributes.ReadOnly;
            folder.Delete();
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.LinkTarget is not null;

    private static string NewTrash(string root) => Path.Combine(root, TrashPrefix + Guid.NewGuid().ToString("N"));
}
