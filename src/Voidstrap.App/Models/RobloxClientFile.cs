namespace Voidstrap.Models;

public sealed record RobloxClientFile(string Relative, string InstalledPath, long Size, DateTime Modified)
{
    private static readonly string[] EditableExtensions = [".png", ".jpg", ".jpeg", ".bmp"];

    public string Name { get; } = Path.GetFileName(Relative);

    public string Folder { get; } = Path.GetDirectoryName(Relative) ?? "";

    public string Extension { get; } = Path.GetExtension(Relative).ToLowerInvariant();

    public string? ReplacementPath { get; init; }

    public string? ModPath { get; init; }

    public string? ModName { get; init; }

    public bool IsReplaced => ReplacementPath != null;

    public bool IsChanged => IsReplaced || ModPath != null;

    public string ShownPath => ModPath ?? ReplacementPath ?? InstalledPath;

    public bool IsEditableImage => EditableExtensions.Contains(Extension);

    public RobloxFileKind Kind => Extension switch
    {
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" or ".dds" or ".tex" or ".ktx" => RobloxFileKind.Image,
        ".ogg" or ".mp3" or ".wav" => RobloxFileKind.Sound,
        ".ttf" or ".otf" or ".ttc" => RobloxFileKind.Font,
        ".mesh" or ".rbxm" or ".rbxmx" or ".rbxl" or ".rbxlx" => RobloxFileKind.Model,
        _ => RobloxFileKind.Other,
    };
}
