using Voidstrap.Utility;

namespace Voidstrap.Integrations.TextureSwaps;

// The options behind Advanced FFlags. They don't touch any FastFlag, they put changed copies of a few Roblox textures over
// the original ones. The copies are made right before a launch, in a folder of their own, and only when something changed.
internal static class TextureSwaps
{
    // The page shows them in this order
    public static IReadOnlyList<TextureSwap> All { get; } = [new ParticleSwap(), new StudSwap(), new WaterSwap(), new TerrainSwap()];

    // Goes up when the same settings should give other files than before
    private const int Revision = 1;

    private const string ListName = "Files.json";

    public static IReadOnlyDictionary<string, string> Nothing { get; } = new Dictionary<string, string>();

    private sealed record BuiltFiles(string Key, List<string> Paths);

    public static string Root => Path.Combine(Paths.Data, "TextureSwaps");

    // Tells apart every combination of settings that leads to other files, empty when everything is off
    public static string Describe(AppSettings settings) => string.Join(' ', All.Where(swap => swap.IsOn(settings)).Select(swap => swap.Describe(settings)));

    // They follow the switches of the flags themselves
    public static bool ApplyToPlayer(AppSettings settings) => settings.UseFastFlagManager && settings.FastFlagApplyTarget != ModApplyTarget.Studio;

    // Keeps the numbers the user picked, so everything can be turned on again the way it was
    public static void TurnOff(AppSettings settings)
    {
        foreach (TextureSwap swap in All)
            swap.SetStyle(settings, 0);
    }

    public static void Reset(AppSettings settings)
    {
        TurnOff(settings);
        AppSettings defaults = new();
        foreach (SwapOption option in All.SelectMany(static swap => swap.Options))
            option.Reset(settings, defaults);
    }

    // Returns the files to put over the ones of Roblox, by the path they have in Roblox. A launch never fails because of them.
    public static Task<IReadOnlyDictionary<string, string>> PrepareAsync(Func<Task<RobloxFiles?>> findRoblox, bool studio, CancellationToken token) =>
        Task.Run(() => PrepareCoreAsync(findRoblox, studio, token), token);

    private static async Task<IReadOnlyDictionary<string, string>> PrepareCoreAsync(Func<Task<RobloxFiles?>> findRoblox, bool studio, CancellationToken token)
    {
        const string LOG_IDENT = "TextureSwaps::Prepare";
        AppSettings settings = App.Settings.Prop;
        string folder = Path.Combine(Root, studio ? "Studio" : "Player");
        try
        {
            string wanted = Describe(settings);
            if (wanted.Length == 0)
            {
                Delete(folder);
                return Nothing;
            }
            if (await findRoblox().ConfigureAwait(false) is not { } roblox)
            {
                App.Logger.WriteLine(LOG_IDENT, "Roblox is not installed yet, the textures are changed from the next launch on");
                return Nothing;
            }
            string key = Revision + " " + roblox.Version + " " + wanted;
            if (FindBuilt(folder, key) is { } built)
            {
                App.Logger.WriteLine(LOG_IDENT, $"{built.Count} changed textures are still up to date");
                return built;
            }

            Stopwatch clock = Stopwatch.StartNew();
            (Dictionary<string, byte[]> files, bool complete) = await BuildAsync(roblox, settings, token).ConfigureAwait(false);
            // Without the key the next launch tries again
            Save(folder, complete ? key : string.Empty, files);
            App.Logger.WriteLine(LOG_IDENT, $"Changed {files.Count} textures in {clock.ElapsedMilliseconds} ms ({wanted})");
            return files.Keys.ToDictionary(static path => path, path => Path.Combine(folder, path));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, "Roblox starts with its own textures, the changed ones could not be prepared");
            App.Logger.WriteException(LOG_IDENT, ex);
            return Nothing;
        }
    }

    private static async Task<(Dictionary<string, byte[]> Files, bool Complete)> BuildAsync(RobloxFiles roblox, AppSettings settings, CancellationToken token)
    {
        Dictionary<string, byte[]> files = [];
        bool complete = true;
        foreach (TextureSwap swap in All.Where(swap => swap.IsOn(settings)))
        {
            string problem = "its files could not be found in this Roblox";
            try
            {
                if (await swap.ReadOriginalsAsync(roblox, token).ConfigureAwait(false) is { } originals)
                {
                    Dictionary<string, byte[]> made = swap.Build(originals, settings, token);
                    foreach ((string path, byte[] content) in made)
                        files[path] = content;
                    if (made.Count > 0)
                        continue;
                    problem = "there is nothing to put in, or Roblox changed the format";
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                problem = ex.Message;
            }
            complete = false;
            App.Logger.WriteLine("TextureSwaps::Build", swap.Title + " stays the way Roblox ships it: " + problem);
        }
        return (files, complete);
    }

    private static Dictionary<string, string>? FindBuilt(string folder, string key)
    {
        try
        {
            string list = Path.Combine(folder, ListName);
            if (!File.Exists(list) || JsonSerializer.Deserialize<BuiltFiles>(File.ReadAllText(list)) is not { Paths: { } paths } built || built.Key != key)
                return null;
            Dictionary<string, string> files = paths.ToDictionary(static path => path, path => Path.Combine(folder, path));
            return files.Values.All(File.Exists) ? files : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            App.Logger.WriteLine("TextureSwaps::FindBuilt", "The changed textures are made again: " + ex.Message);
            return null;
        }
    }

    // The list is written last. If a launch is cut off before that, the next one starts over.
    private static void Save(string folder, string key, Dictionary<string, byte[]> files)
    {
        Delete(folder);
        Directory.CreateDirectory(folder);
        foreach ((string path, byte[] content) in files)
        {
            string file = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, content);
        }
        File.WriteAllText(Path.Combine(folder, ListName), JsonSerializer.Serialize(new BuiltFiles(key, [.. files.Keys])));
    }

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }
}
