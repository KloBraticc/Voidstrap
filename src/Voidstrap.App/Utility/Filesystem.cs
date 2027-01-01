using System.Security.AccessControl;
using System.Security.Principal;

namespace Voidstrap.Utility;

internal static class Filesystem
{
    private const int ReplaceAttempts = 6;

    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(150);

    internal static long GetFreeDiskSpace(string path)
    {
        DriveInfo[] drives = DriveInfo.GetDrives();
        foreach (DriveInfo driveInfo in drives)
        {
            if (path.StartsWith(driveInfo.Name, StringComparison.InvariantCultureIgnoreCase))
            {
                return driveInfo.AvailableFreeSpace;
            }
        }
        return -1L;
    }

    internal static void AssertReadOnly(string filePath)
    {
        FileInfo fileInfo = new FileInfo(filePath);
        if (fileInfo.Exists && fileInfo.IsReadOnly)
        {
            fileInfo.IsReadOnly = false;
            App.Logger.WriteLine("Filesystem::AssertReadOnly", "The following file was made writable: " + filePath);
        }
    }

    internal static void CopyWritableFile(string sourcePath, string destinationPath, bool overwrite = true)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
        {
            AssertWritable(destinationPath);
            return;
        }
        string? directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new DirectoryNotFoundException("The destination folder could not be resolved.");
        }
        Directory.CreateDirectory(directory);
        AssertWritable(destinationPath);
        File.Copy(sourcePath, destinationPath, overwrite);
        AssertWritable(destinationPath);
    }

    internal static void DeleteWritableFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }
        AssertWritable(filePath);
        File.Delete(filePath);
    }

    internal static byte[] ReadSharedBytes(string filePath)
    {
        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using MemoryStream contents = new();
        stream.CopyTo(contents);
        return contents.ToArray();
    }

    internal static void WritePrivateFile(string filePath, string contents)
    {
        FileStreamOptions options = new() { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            if (File.Exists(filePath))
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        using FileStream stream = new(filePath, options);
        stream.Write(System.Text.Encoding.UTF8.GetBytes(contents));
    }

    internal static async Task ReplacePrivateFileAsync(string filePath, byte[] contents)
    {
        const string LOG_IDENT = "Filesystem::ReplacePrivateFileAsync";
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                stream.Write(contents);
                stream.Flush(true);
            }
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    AssertWritable(filePath);
                    File.Move(temporary, filePath, true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == ReplaceAttempts)
                    {
                        if (!TryOverwriteInPlace(filePath, contents))
                            throw;
                        App.Logger?.WriteWarning(LOG_IDENT, "Another app keeps " + Path.GetFileName(filePath) + " open, so it was updated in place");
                        return;
                    }
                }
                await Task.Delay(ReplaceRetryDelay).ConfigureAwait(false);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool TryOverwriteInPlace(string filePath, byte[] contents)
    {
        try
        {
            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            stream.Write(contents);
            stream.SetLength(contents.Length);
            stream.Flush(true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void RemoveDenyRules(string filePath)
    {
        const string LOG_IDENT = "Filesystem::RemoveDenyRules";
        if (!OperatingSystem.IsWindows() || !File.Exists(filePath))
            return;
        try
        {
            FileInfo file = new(filePath);
            FileSecurity security = file.GetAccessControl(AccessControlSections.Access);
            List<FileSystemAccessRule> denied = security.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .OfType<FileSystemAccessRule>()
                .Where(static rule => rule.AccessControlType == AccessControlType.Deny)
                .ToList();
            if (denied.Count == 0)
                return;
            foreach (FileSystemAccessRule rule in denied)
                security.RemoveAccessRuleSpecific(rule);
            file.SetAccessControl(security);
            App.Logger?.WriteLine(LOG_IDENT, "Removed " + denied.Count + " blocking permission(s) from " + Path.GetFileName(filePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The permissions of " + Path.GetFileName(filePath) + " could not be repaired: " + ex.Message);
        }
    }

    private static void AssertWritable(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }
        FileAttributes attributes = File.GetAttributes(filePath);
        FileAttributes writableAttributes = attributes & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
        if (writableAttributes != attributes)
        {
            File.SetAttributes(filePath, writableAttributes);
        }
    }

    internal static void AssertReadOnlyDirectory(string directoryPath)
    {
        DirectoryInfo directoryInfo = new DirectoryInfo(directoryPath);
        if (!directoryInfo.Exists)
        {
            return;
        }
        directoryInfo.Attributes = FileAttributes.Normal;
        FileSystemInfo[] fileSystemInfos = directoryInfo.GetFileSystemInfos("*", SearchOption.AllDirectories);
        foreach (FileSystemInfo fileSystemInfo in fileSystemInfos)
        {
            try
            {
                fileSystemInfo.Attributes = FileAttributes.Normal;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(
                    "Filesystem::AssertReadOnlyDirectory",
                    "Failed to change attributes for " + fileSystemInfo.FullName + ": " + ex.Message
                );
            }
        }
        App.Logger.WriteLine("Filesystem::AssertReadOnlyDirectory", "Removed protected attributes from directory: " + directoryPath);
    }

    internal static void DeleteDirectoryRobust(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return;
        }
        AssertReadOnlyDirectory(directoryPath);
        try
        {
            Directory.Delete(directoryPath, true);
            return;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            App.Logger.WriteWarning("Filesystem::DeleteDirectoryRobust", "Bulk delete failed, removing file by file: " + ex.Message);
        }
        List<string> stubborn = new List<string>();
        foreach (string file in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            if (!TryDeleteFile(file))
            {
                stubborn.Add(file);
            }
        }
        if (stubborn.Count > 0)
        {
            Thread.Sleep(400);
            stubborn.RemoveAll(TryDeleteFile);
        }
        if (stubborn.Count > 0)
        {
            string graveyard = Path.Combine(Path.GetTempPath(), "Voidstrap", "PendingDelete", Guid.NewGuid().ToString("N"));
            foreach (string file in stubborn.ToArray())
            {
                try
                {
                    Directory.CreateDirectory(graveyard);
                    File.Move(file, Path.Combine(graveyard, Guid.NewGuid().ToString("N") + Path.GetExtension(file)), true);
                    stubborn.Remove(file);
                    App.Logger.WriteLine("Filesystem::DeleteDirectoryRobust", "Moved a locked file aside for later cleanup: " + file);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning("Filesystem::DeleteDirectoryRobust", "Could not remove " + file + ": " + ex.Message);
                }
            }
        }
        if (stubborn.Count > 0)
        {
            throw new IOException(
                stubborn.Count
                    + " file(s) are still in use or protected, for example "
                    + Path.GetFileName(stubborn[0])
                    + ". Close anything using the install (including Roblox and asset tools) and try again."
            );
        }
        foreach (
            string dir in Directory
                .EnumerateDirectories(directoryPath, "*", SearchOption.AllDirectories)
                .OrderByDescending(static path => path.Length)
        )
        {
            try
            {
                Directory.Delete(dir, false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("Filesystem::DeleteDirectoryRobust", "Could not remove folder " + dir + ": " + ex.Message);
            }
        }
        Directory.Delete(directoryPath, true);
    }

    internal static void MoveDirectory(string source, string destination)
    {
        const string LOG_IDENT = "Filesystem::MoveDirectory";

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        bool merging = Directory.Exists(destination);
        if (!merging)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (IOException ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Copying " + source + " because it could not be moved directly: " + ex.Message);
            }
        }
        try
        {
            CopyDirectory(source, destination);
        }
        catch
        {
            if (!merging)
                DeleteDirectoryRobust(destination);
            throw;
        }
        try
        {
            DeleteDirectoryRobust(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The old copy in " + source + " could not be removed fully: " + ex.Message);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        foreach (string folder in Directory.GetDirectories(source))
            CopyDirectory(folder, Path.Combine(destination, Path.GetFileName(folder)));
    }

    private static bool TryDeleteFile(string file)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                return true;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (attempt == 2)
                {
                    return false;
                }
                Thread.Sleep(150);
            }
        }
        return false;
    }
}
