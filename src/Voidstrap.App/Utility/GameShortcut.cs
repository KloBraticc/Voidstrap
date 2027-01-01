using Voidstrap.Integrations;

namespace Voidstrap.Utility;

internal static class GameShortcut
{
    private const int IconSize = 256;

    private const int IconAttempts = 3;

    private const int MaxIconBytes = 4 * 1024 * 1024;

    private const long MaxIconPixels = 16_777_216;

    private const int MaxNameLength = 80;

    private static readonly HttpClient HttpClient = VpnHttpClient.Create(TimeSpan.FromSeconds(20));

    private static string Executable => File.Exists(Paths.Application) ? Paths.Application : Paths.LaunchExecutable;

    public static async Task<string?> CreateAsync(string? name, string launchUri, GameShortcutPlace place, long universeId = 0)
    {
        const string LOG_IDENT = "GameShortcut::CreateAsync";
        long placeId = LaunchInterceptor.ExtractPlaceId(launchUri);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(placeId);
        string safeName = SafeName(name, placeId);
        string icon = await PrepareIconAsync(placeId).ConfigureAwait(false) ?? Executable;
        string? created = Platform.IsWindows
            ? await PinAsync(safeName, launchUri, icon, placeId, universeId, place).ConfigureAwait(false)
            : CreateLauncher(safeName, launchUri, icon);
        App.Logger.Write(created != null ? LogSeverity.Info : LogSeverity.Warning, LOG_IDENT, (created == null ? "Could not create" : "Created") + $" a {place} shortcut for place {placeId}");
        return created;
    }

    private static string? CreateLauncher(string name, string launchUri, string icon)
    {
        string path = Path.Combine(Paths.Desktop, name + Shortcut.Suffix);
        return Shortcut.Create(Executable, $"-player \"{launchUri}\"", path, icon, overwrite: true) ? name : null;
    }

    private static async Task<string?> PinAsync(
        string name,
        string launchUri,
        string icon,
        long placeId,
        long universeId,
        GameShortcutPlace place
    )
    {
        const string LOG_IDENT = "GameShortcut::PinAsync";
        try
        {
            if (universeId <= 0)
            {
                await UniverseDetails.ResolvePlacesToUniversesAsync([placeId]).ConfigureAwait(false);
                UniverseDetails.TryGetUniverseForPlace(placeId, out universeId);
            }
            List<PinnedGame> existing = PinnedGames
                .Find()
                .Where(game => game.Place == place && PinnedGames.SameTarget(game.LaunchUri, launchUri))
                .ToList();
            string path = existing.Find(static game => IsPin(game.FilePath))?.FilePath ?? FreePath(PinnedGames.FolderOf(place), name);
            PinnedGames.Write(path, launchUri, icon, placeId, universeId, place);
            foreach (PinnedGame old in existing.Where(static game => !IsPin(game.FilePath)))
                await PinnedGames.RemoveAsync(old).ConfigureAwait(false);
            return Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return null;
        }
    }

    private static bool IsPin(string path) => path.EndsWith(PinnedGames.Suffix, StringComparison.OrdinalIgnoreCase);

    private static string FreePath(string folder, string name)
    {
        string path = Path.Combine(folder, name + PinnedGames.Suffix);
        for (int number = 2; File.Exists(path); number++)
            path = Path.Combine(folder, $"{name} ({number}){PinnedGames.Suffix}");
        return path;
    }

    private static string SafeName(string? name, long placeId)
    {
        string cleaned = new((name ?? "").Where(static c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c)).ToArray());
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > MaxNameLength)
            cleaned = cleaned[..(char.IsHighSurrogate(cleaned[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
        cleaned = cleaned.Trim(' ', '.');
        return ShortcutTask.IsValidName(cleaned) ? cleaned : "Roblox " + placeId;
    }

    private static async Task<string?> PrepareIconAsync(long placeId)
    {
        const string LOG_IDENT = "GameShortcut::PrepareIconAsync";
        string path = Platform.IsWindows
            ? Path.Combine(PinnedGames.IconFolder, placeId + ".ico")
            : Path.Combine(Paths.Library, "ShortcutIcons", placeId + ".png");
        try
        {
            string? url = await FindIconUrlAsync(placeId).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(url))
            {
                using HttpResponseMessage response = await HttpClient
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                byte[] image = await Http.ReadBytesBoundedAsync(response.Content, MaxIconBytes, CancellationToken.None).ConfigureAwait(false);
                if (!Raster.TryIdentify(image, out int width, out int height) || (long)width * height > MaxIconPixels)
                    throw new InvalidDataException("The game icon has invalid dimensions");
                Raster picture = Raster.Decode(image);
                if (Platform.IsWindows)
                    IconFile.Write(picture, path, IconFile.ShellSizes, IconFit.Pad);
                else
                    AtomicFile.Write(path, picture.EncodePng());
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        return File.Exists(path) ? path : null;
    }

    private static async Task<string?> FindIconUrlAsync(long placeId)
    {
        string url =
            $"https://thumbnails.roblox.com/v1/places/gameicons?placeIds={placeId}&returnPolicy=PlaceHolder&size={IconSize}x{IconSize}&format=Png&isCircular=false";
        for (int attempt = 1; attempt <= IconAttempts; attempt++)
        {
            using JsonDocument document = JsonDocument.Parse(await Http.GetStringBoundedAsync(HttpClient, url).ConfigureAwait(false));
            JsonElement data = document.RootElement.GetProperty("data");
            if (data.GetArrayLength() == 0)
                return null;
            if (data[0].GetProperty("state").GetString() == "Completed")
                return data[0].GetProperty("imageUrl").GetString();
            if (attempt < IconAttempts)
                await Task.Delay(500).ConfigureAwait(false);
        }
        return null;
    }
}
