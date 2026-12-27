using System.Windows.Media.Imaging;
#if CROSSPLAT
using Voidstrap.Core;
using Voidstrap.Platform;
#else
using Microsoft.VisualBasic.FileIO;
#endif

namespace Voidstrap.Integrations.Clipper;

internal static class ClipLibrary
{
    private const int MaximumClips = 60;

    private const int MaximumTitleLength = 36;

    private const int LastFrameMs = 200;

    private const string InvalidTitleCharacters = "<>:\"/\\|?*-_";

    public static string Folder
    {
        get
        {
            const string LOG_IDENT = "ClipLibrary::Folder";
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            string fallback = Path.Combine(Paths.DocumentsData, "Clips");
            string[] choices = [App.Settings.Prop.ClipperOutputFolder, Path.Combine(videos, "Voidstrap Clips"), fallback];
            foreach (string choice in choices.Where(Path.IsPathFullyQualified))
            {
                try
                {
                    return Directory.CreateDirectory(choice).FullName;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    App.Logger.WriteLine(LOG_IDENT, "A clips folder is not available: " + ex.GetType().Name);
                }
            }
            return fallback;
        }
    }

    private static string RewindFolder => Path.Combine(Folder, ".rewind");

    private static readonly string[] Extensions = [".mp4", ".mov", ".m4v"];

    public static string NewPath(string? title, bool recording, DateTime time) =>
        FreePath(Folder, CleanTitle(title) + (recording ? "_Rec_" : "_") + time.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture), ClipperPreferences.Extension(ClipperService.ActiveFormat));

    public static SavedClipInfo Describe(string path)
    {
        long duration = NativeClipper.Length(path);
        FileInfo file = new(path);
        return new SavedClipInfo
        {
            FullPath = file.FullName,
            Title = Path.GetFileNameWithoutExtension(file.Name).Replace('_', ' ').Replace('-', ' '),
            CreatedLocal = file.CreationTime,
            SizeBytes = file.Length,
            DurationMs = duration,
        };
    }

    public static Task<List<SavedClipInfo>> ListAsync() =>
        Task.Run(() =>
        {
            const string LOG_IDENT = "ClipLibrary::ListAsync";
            List<SavedClipInfo> clips = [];
            try
            {
                FileInfo[] files = new DirectoryInfo(Folder).EnumerateFiles()
                    .Where(static file => Extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                foreach (FileInfo file in files.OrderByDescending(static file => file.CreationTimeUtc))
                {
                    if (clips.Count == MaximumClips)
                        break;
                    if (file.FullName != ClipperService.ActiveFile && file.Exists)
                        clips.Add(Describe(file.FullName));
                }
                RemoveLostThumbnails(files);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteLine(LOG_IDENT, "The saved clips could not be listed: " + ex.Message);
            }
            return clips;
        });

    public static async Task<BitmapSource?> ThumbnailAsync(SavedClipInfo clip, CancellationToken token)
    {
        string thumbnail = ThumbnailPath(clip.FullPath);
        bool current = File.Exists(thumbnail) && File.GetLastWriteTimeUtc(thumbnail) >= File.GetLastWriteTimeUtc(clip.FullPath);
        long time = clip.DurationMs > 1200 ? Math.Min(clip.DurationMs / 3, 2500) : 0;
        if (!current && !await TakePictureAsync(clip, thumbnail, time, 360, token).ConfigureAwait(false))
            return null;
        return await Task.Run(() => SafeImaging.FromFile(thumbnail, 192), token).ConfigureAwait(false);
    }

    public static async Task<BitmapSource?> FrameAsync(SavedClipInfo clip, long timeMs, CancellationToken token)
    {
        string frame = Path.Combine(RewindFolder, "frame.jpg");
        long time = Math.Clamp(timeMs, 0, Math.Max(0, clip.DurationMs - LastFrameMs));
        if (!await TakePictureAsync(clip, frame, time, 640, token).ConfigureAwait(false))
            return null;
        return await Task.Run(() => SafeImaging.FromFile(frame), token).ConfigureAwait(false);
    }

    public static Task<ClipperResult> TrimAsync(string path, long startMs, long endMs, bool replace) =>
        Task.Run(() =>
        {
            const string LOG_IDENT = "ClipLibrary::TrimAsync";
            string target = path;
            if (!replace)
            {
                string time = DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
                target = FreePath(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_trimmed_" + time, Path.GetExtension(path));
            }
            ClipperError error = NativeClipper.Trim(path, target, startMs, endMs);
            if (error == ClipperError.None && File.Exists(target))
                return new ClipperResult(Describe(target), null);
            App.Logger.WriteLine(LOG_IDENT, "The clip could not be trimmed: " + NativeClipper.Detail);
            return new ClipperResult(null, error.Describe(Strings.Ui_Clipper_TrimFailed));
        });

    public static async Task<bool> DeleteAsync(string path)
    {
        const string LOG_IDENT = "ClipLibrary::DeleteAsync";
        try
        {
            if (File.Exists(path))
                await Task.Run(() => TrashAsync(path)).ConfigureAwait(false);
            File.Delete(ThumbnailPath(path));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The clip could not be deleted: " + ex.Message);
            return false;
        }
    }

    public static string NewRewindPath()
    {
        string name = "rewind_" + DateTime.Now.ToString("HHmmssfff", CultureInfo.InvariantCulture);
        return FreePath(Directory.CreateDirectory(RewindFolder).FullName, name);
    }

    public static void DiscardRewind()
    {
        const string LOG_IDENT = "ClipLibrary::DiscardRewind";
        try
        {
            if (Directory.Exists(RewindFolder))
                Directory.Delete(RewindFolder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The rewind files are still in use: " + ex.Message);
        }
    }

    private static string FreePath(string folder, string name, string extension = ".mp4")
    {
        string path = Path.Combine(folder, name + extension);
        for (int copy = 2; File.Exists(path); copy++)
            path = Path.Combine(folder, $"{name}_{copy}{extension}");
        return path;
    }

    private static string CleanTitle(string? title)
    {
        StringBuilder name = new();
        foreach (Rune rune in (title ?? string.Empty).EnumerateRunes())
        {
            if (name.Length + rune.Utf16SequenceLength > MaximumTitleLength)
                break;
            bool separator =
                Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) || rune.IsAscii && InvalidTitleCharacters.Contains((char)rune.Value);
            if (!separator)
                name.Append(rune.ToString());
            else if (name.Length > 0 && name[^1] != '_')
                name.Append('_');
        }
        string cleaned = name.ToString().Trim('_', '.');
        return cleaned.Length == 0 ? "Roblox" : cleaned;
    }

    private static async Task<bool> TakePictureAsync(SavedClipInfo clip, string picture, long timeMs, int width, CancellationToken token)
    {
        const string LOG_IDENT = "ClipLibrary::TakePictureAsync";
        if (!await NativeClipper.PrepareAsync(token).ConfigureAwait(false))
            return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The pictures folder is not available: " + ex.Message);
            return false;
        }
        if (await Task.Run(() => NativeClipper.Still(clip.FullPath, picture, timeMs, width), token).ConfigureAwait(false) == ClipperError.None)
            return true;
        App.Logger.WriteLine(LOG_IDENT, "A clip picture could not be made: " + NativeClipper.Detail);
        return false;
    }

    private static string ThumbnailPath(string clip) =>
        Path.Combine(Path.GetDirectoryName(clip)!, ".thumbs", Path.GetFileNameWithoutExtension(clip) + ".jpg");

    private static void RemoveLostThumbnails(FileInfo[] clips)
    {
        DirectoryInfo folder = new(Path.Combine(Folder, ".thumbs"));
        if (!folder.Exists)
            return;
        HashSet<string> names = clips.Select(static clip => Path.GetFileNameWithoutExtension(clip.Name)).ToHashSet();
        foreach (FileInfo thumbnail in folder.GetFiles("*.jpg"))
            if (!names.Contains(Path.GetFileNameWithoutExtension(thumbnail.Name)))
                thumbnail.Delete();
    }

#if CROSSPLAT
    private static async Task TrashAsync(string path)
    {
        SystemProcessService processes = new();
        if (processes.FindExecutable("gio") is { } gio)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            OperationResult<ProcessExecution> result = await processes
                .ExecuteAsync(new ProcessCommand(gio, ["trash", "--", path]), timeout.Token)
                .ConfigureAwait(false);
            if (result.Value?.ExitCode == 0)
                return;
        }
        File.Delete(path);
    }
#else
    private static Task TrashAsync(string path)
    {
        FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        return Task.CompletedTask;
    }
#endif
}
