namespace Voidstrap.Models;

public sealed partial record Recording(string FullPath, long SizeBytes, DateTime Started, DateTime Ended, string Game)
{
    public string FileName { get; } = Path.GetFileName(FullPath);

    public string Title { get; } = TitleOf(Path.GetFileNameWithoutExtension(FullPath), Game);

    public SavedClipInfo ToClip(long durationMs) =>
        new()
        {
            FullPath = FullPath,
            Title = Title,
            CreatedLocal = Started,
            SizeBytes = SizeBytes,
            DurationMs = durationMs,
        };

    private static string TitleOf(string name, string game)
    {
        if (RobloxName.IsMatch(name))
            return game.Length > 0 ? game : "Roblox";
        Match clip = ClipName.Match(name);
        return (clip.Success ? clip.Groups[1].Value : name).Replace('_', ' ').Trim();
    }

    [GeneratedRegex(@"^Roblox-\d{4}-\d{2}-\d{2}T[\d_.]+Z?$", RegexOptions.CultureInvariant)]
    private static partial Regex RobloxName { get; }

    [GeneratedRegex(@"^(.+?)(?:_Rec)?_\d{8}_\d{6}(?:_\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex ClipName { get; }
}
