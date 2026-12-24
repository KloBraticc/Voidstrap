namespace Voidstrap.Models;

public sealed class SavedClipInfo
{
    public required string FullPath { get; init; }

    public required string Title { get; init; }

    public required DateTime CreatedLocal { get; init; }

    public required long SizeBytes { get; init; }

    public required long DurationMs { get; init; }

    public string FileName => Path.GetFileName(FullPath);

    public string FormattedSize => FormatSize(SizeBytes);

    public string FormattedDuration => FormatTime(DurationMs);

    public string FormattedDate => CreatedLocal.ToString("g", Locale.CurrentCulture);

    public static string FormatSize(long bytes)
    {
        double megabytes = bytes / 1048576.0;
        return megabytes.ToString(megabytes < 100 ? "0.0" : "0", Locale.CurrentCulture) + " MB";
    }

    public static string FormatTime(long milliseconds)
    {
        TimeSpan time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return time.TotalHours < 1
            ? time.ToString(@"mm\:ss", CultureInfo.InvariantCulture)
            : (int)time.TotalHours + time.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture);
    }
}
