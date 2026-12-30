namespace Voidstrap.Models;

public sealed record PinnedGame(string FilePath, string LaunchUri, string IconPath, GameShortcutPlace Place)
{
    public string Name => Path.GetFileNameWithoutExtension(FilePath);

    public bool IsInStartMenu => Place == GameShortcutPlace.StartMenu;
}
