using System.Collections.Specialized;
using System.Web;
using Voidstrap.Core;
using Voidstrap.Integrations;
#if !CROSSPLAT
using Microsoft.VisualBasic.FileIO;
#endif

namespace Voidstrap.Utility;

internal static class PinnedGames
{
    public const string Suffix = ".url";

    private const int MaxFileBytes = 64 * 1024;

    private static readonly string[] TargetKeys =
    [
        "placeId",
        "gameInstanceId",
        "accessCode",
        "linkCode",
        "privateServerLinkCode",
        "launchData",
    ];

    private static readonly EnumerationOptions TopFolder = new() { IgnoreInaccessible = true };

    private static readonly EnumerationOptions AllFolders = new() { IgnoreInaccessible = true, RecurseSubdirectories = true };

    public static string IconFolder => Path.Combine(Paths.LocalAppData, "Roblox", "PinnedShortcuts");

    public static string FolderOf(GameShortcutPlace place) =>
        place == GameShortcutPlace.StartMenu ? Path.Combine(Paths.WindowsStartMenu, "Roblox", "PinnedShortcuts") : Paths.Desktop;

    public static List<PinnedGame> Find()
    {
        List<PinnedGame> games =
        [
            .. Find(Paths.Desktop, TopFolder, GameShortcutPlace.Desktop),
            .. Find(Paths.WindowsStartMenu, AllFolders, GameShortcutPlace.StartMenu),
        ];
        return games.OrderBy(static game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool SameTarget(string first, string second)
    {
        NameValueCollection left = Query(first);
        NameValueCollection right = Query(second);
        return TargetKeys.All(key => string.Equals(left[key], right[key], StringComparison.OrdinalIgnoreCase));
    }

    public static void Write(string path, string launchUri, string iconPath, long placeId, long universeId, GameShortcutPlace place)
    {
        bool plainJoin = string.Equals(launchUri, LaunchInterceptor.BuildExperienceUri(placeId), StringComparison.Ordinal);
        string game = $"placeId={placeId}" + (universeId > 0 ? $"&universeId={universeId}" : "");
        StringBuilder text = new();
        text.Append("[InternetShortcut]\r\n");
        text.Append("URL=").Append(plainJoin ? $"roblox://pinned_shortcut/start?{game}&location={place}" : launchUri).Append("\r\n");
        text.Append("IconFile=").Append(iconPath).Append("\r\n");
        text.Append("IconIndex=0\r\n");
        if (plainJoin && universeId > 0)
            text.Append("RobloxPinnedShortcut=").Append(game).Append("\r\n");
        string content = text.ToString();
        Encoding encoding = Ascii.IsValid(content) ? Encoding.ASCII : Encoding.Unicode;
        AtomicFile.Write(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(content)]);
        ShellNotify.RefreshItem(path);
    }

    public static void Remove(PinnedGame game)
    {
#if !CROSSPLAT
        FileSystem.DeleteFile(game.FilePath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
#endif
    }

    private static IEnumerable<PinnedGame> Find(string folder, EnumerationOptions options, GameShortcutPlace place)
    {
        if (!Platform.IsWindows || !Directory.Exists(folder))
            return [];
        return Directory
            .EnumerateFiles(folder, "*" + Suffix, options)
            .Concat(Directory.EnumerateFiles(folder, "*" + Shortcut.Suffix, options))
            .Select(path => Read(path, place))
            .OfType<PinnedGame>();
    }

    private static PinnedGame? Read(string path, GameShortcutPlace place)
    {
        try
        {
            (string? target, string? icon) = path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ? ReadLink(path) : ReadShellLink(path);
            if (
                target == null
                || !RobloxDeeplink.TryExtract(target, out Uri? link)
                || link == null
                || LaunchInterceptor.ExtractPlaceId(link.AbsoluteUri) <= 0
            )
                return null;
            return new PinnedGame(path, link.AbsoluteUri, icon ?? "", place);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("PinnedGames::Read", "Skipped " + Path.GetFileName(path) + ": " + ex.Message);
            return null;
        }
    }

    private static (string? Target, string? Icon) ReadLink(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            return default;
        string[] lines = File.ReadAllLines(path);
        string? target = Value(lines, "URL=");
        return target?.StartsWith("roblox:", StringComparison.OrdinalIgnoreCase) == true ? (target, Value(lines, "IconFile=")) : default;
    }

    private static (string? Target, string? Icon) ReadShellLink(string path)
    {
        ShellLink.Shortcut link = ShellLink.Shortcut.ReadFromFile(path);
        string? executable = link.ExtraData?.EnvironmentVariableDataBlock?.TargetUnicode;
        string? arguments = link.StringData?.CommandLineArguments;
        bool ours =
            string.Equals(Path.GetFileName(executable), App.ProjectName + ".exe", StringComparison.OrdinalIgnoreCase)
            && arguments?.StartsWith("-player \"roblox:", StringComparison.OrdinalIgnoreCase) == true;
        return ours ? (arguments, link.StringData?.IconLocation) : default;
    }

    private static string? Value(string[] lines, string key) =>
        lines.FirstOrDefault(line => line.StartsWith(key, StringComparison.OrdinalIgnoreCase))?[key.Length..].Trim();

    private static NameValueCollection Query(string uri) => HttpUtility.ParseQueryString(new Uri(uri).Query);
}
