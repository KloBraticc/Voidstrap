using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace Voidstrap.Integrations.Clipper;

internal static class RecordingLibrary
{
    private const int PictureWidth = 480;

    private const long PictureTimeMs = 2000;

    private const int MaxPictures = 500;

    private static readonly TimeSpan FreeCheckInterval = TimeSpan.FromMilliseconds(150);

    private static readonly TimeSpan FreeTimeout = TimeSpan.FromSeconds(3);

    private static readonly ConcurrentDictionary<string, long> Lengths = new(StringComparer.OrdinalIgnoreCase);

    public static string RobloxFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Roblox");

    private static string PictureFolder => Path.Combine(Paths.Cache, "RecordingPictures");

    public static IReadOnlyList<string> Folders =>
        new[] { RobloxFolder, ClipLibrary.Folder }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static (List<Recording> Recordings, bool HasUnfinished) List(IReadOnlyList<string> folders)
    {
        IReadOnlyList<PlaySessionLog.Entry> sessions = PlaySessionLog.ForEveryone();
        List<Recording> recordings = [];
        bool hasUnfinished = false;
        foreach (string folder in folders)
        {
            try
            {
                foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles().Where(static file => ClipLibrary.Extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)))
                {
                    if (file.Length == 0 || file.FullName == ClipperService.ActiveFile || IsBeingWritten(file.FullName))
                        hasUnfinished = true;
                    else
                        recordings.Add(Describe(file, sessions));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning("RecordingLibrary::List", "A video folder could not be read: " + ex.Message);
            }
        }
        return (recordings, hasUnfinished);
    }

    public static async Task<long> ReadLengthAsync(Recording recording, CancellationToken token)
    {
        string key = KeyOf(recording);
        if (Lengths.TryGetValue(key, out long known))
            return known;
        if (!await NativeClipper.PrepareAsync(token).ConfigureAwait(false))
            return 0;
        long length = await Task.Run(() => NativeClipper.Length(recording.FullPath), token).ConfigureAwait(false);
        return length > 0 ? Lengths[key] = length : 0;
    }

    public static async Task<BitmapSource?> ReadPictureAsync(Recording recording, long lengthMs, CancellationToken token)
    {
        string picture = Path.Combine(PictureFolder, KeyOf(recording) + ".jpg");
        if (!File.Exists(picture))
        {
            long time = lengthMs > PictureTimeMs * 2 ? PictureTimeMs : 0;
            if (!await ClipLibrary.TakePictureAsync(recording.ToClip(lengthMs), picture, time, PictureWidth, token).ConfigureAwait(false))
                return null;
        }
        return await Task.Run(() => SafeImaging.FromFile(picture, PictureWidth), token).ConfigureAwait(false);
    }

    public static void RemoveOldPictures()
    {
        try
        {
            if (!Directory.Exists(PictureFolder))
                return;
            foreach (FileInfo picture in new DirectoryInfo(PictureFolder).GetFiles("*.jpg").OrderByDescending(static file => file.LastWriteTimeUtc).Skip(MaxPictures))
                picture.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning("RecordingLibrary::RemoveOldPictures", "Old pictures could not be removed: " + ex.Message);
        }
    }

    public static async Task DeleteAsync(string path)
    {
        await WaitUntilFreeAsync(path).ConfigureAwait(false);
        await RecycleBin.SendAsync(path).ConfigureAwait(false);
    }

    public static async Task<string> RenameAsync(string path, string name)
    {
        string extension = Path.GetExtension(path);
        string folder = Path.GetDirectoryName(path)!;
        string target = Path.Combine(folder, name + extension);
        if (string.Equals(target, path, StringComparison.Ordinal))
            return path;
        for (int number = 2; File.Exists(target) && !string.Equals(target, path, StringComparison.OrdinalIgnoreCase); number++)
            target = Path.Combine(folder, $"{name} ({number}){extension}");
        await WaitUntilFreeAsync(path).ConfigureAwait(false);
        File.Move(path, target);
        return target;
    }

    public static async Task WaitUntilFreeAsync(string path)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                if (Stopwatch.GetElapsedTime(started) > FreeTimeout)
                    throw new IOException(Strings.Ui_Recordings_InUse, ex);
            }
            await Task.Delay(FreeCheckInterval).ConfigureAwait(false);
        }
    }

    private static bool IsBeingWritten(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    internal static Recording Describe(FileInfo file, IReadOnlyList<PlaySessionLog.Entry> sessions)
    {
        DateTime ended = file.LastWriteTime;
        DateTime started = file.CreationTime < ended ? file.CreationTime : ended;
        return new Recording(file.FullName, file.Length, started, ended, GameDuring(started, ended, sessions));
    }

    internal static string GameDuring(DateTime started, DateTime ended, IReadOnlyList<PlaySessionLog.Entry> sessions)
    {
        long start = new DateTimeOffset(started).ToUnixTimeSeconds();
        long end = Math.Max(start + 1, new DateTimeOffset(ended).ToUnixTimeSeconds());
        return sessions
                .Select(session => (session.Name, Shared: Math.Min(end, session.End) - Math.Max(start, session.Start)))
                .Where(static match => match.Shared > 0)
                .OrderByDescending(static match => match.Shared)
                .FirstOrDefault()
                .Name ?? "";
    }

    private static string KeyOf(Recording recording) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{recording.FullPath}|{recording.SizeBytes}|{recording.Ended.ToUniversalTime().Ticks}")))[..32];
}
