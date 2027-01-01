using System.Formats.Tar;
using Voidstrap.AppData;
using ZstdSharp;

namespace Voidstrap.Utility;

internal static class LegacyInstallArchives
{
    private const string ArchiveExtension = ".tar.zst";

    public static void RestoreAll()
    {
        const string LOG_IDENT = "LegacyInstallArchives::RestoreAll";

        if (!Platform.IsWindows)
            return;
        List<IAppData> archived = RobloxInstallCompression.Installs().Where(static data => File.Exists(data.Directory + ArchiveExtension)).ToList();
        if (archived.Count == 0)
            return;
        using Mutex mutex = new(false, "Voidstrap-LegacyInstallArchives");
        bool owned = false;
        try
        {
            try
            {
                owned = mutex.WaitOne(TimeSpan.FromMinutes(2));
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }
            if (owned)
                archived.ForEach(Restore);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            if (owned)
                mutex.ReleaseMutex();
        }
    }

    public static void DeleteLeftovers(string versionsRoot)
    {
        foreach (string archive in Directory.GetFiles(versionsRoot, "version-*" + ArchiveExtension))
        {
            if (CommonAppData.IsVersionGuidValid(Path.GetFileName(archive)[..^ArchiveExtension.Length]))
                Filesystem.DeleteWritableFile(archive);
        }
    }

    private static void Restore(IAppData data)
    {
        const string LOG_IDENT = "LegacyInstallArchives::Restore";

        string directory = data.Directory;
        string archive = directory + ArchiveExtension;
        string partial = directory + ".extracting";
        try
        {
            if (!File.Exists(archive))
                return;
            if (!Directory.Exists(directory))
            {
                Stopwatch clock = Stopwatch.StartNew();
                if (Directory.Exists(partial))
                    Directory.Delete(partial, true);
                Directory.CreateDirectory(partial);
                using (FileStream input = File.OpenRead(archive))
                using (DecompressionStream unpacked = new(input))
                    TarFile.ExtractToDirectory(unpacked, partial, overwriteFiles: true);
                Directory.Move(partial, directory);
                App.Logger.WriteLine(LOG_IDENT, $"Restored {data.ProductName} from its old archive in {clock.ElapsedMilliseconds} ms");
                RobloxInstallCompression.CompressBeforeLaunch(data);
            }
            Filesystem.DeleteWritableFile(archive);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"Could not restore {data.ProductName}, it will be installed again: {ex.Message}");
            if (Directory.Exists(partial))
                Filesystem.DeleteDirectoryRobust(partial);
        }
    }
}
