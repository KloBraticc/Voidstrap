namespace Voidstrap.Integrations;

internal static class HomePageCache
{
    private const long MaxFileBytes = 1024 * 1024;

    private const int FeaturedWidth = 1024;

    private const int CardWidth = 512;

    private const string GameFolder = "HomeGames";

    private const string HistoryFolder = "HomeHistory";

    private static readonly TimeSpan PicksFreshFor = TimeSpan.FromHours(24);

    private static readonly Lock Gate = new();

    private static SavedHomePage? _current;

    private static SavedAccounts.LiveLogin? _login;

    static HomePageCache() => SavedAccounts.Changed += OnAccountsChanged;

    private static string FilePath => Path.Combine(Paths.Cache, "HomeDiscover.json");

    public static SavedHomePage? Current => Volatile.Read(ref _current);

    public static string? Login => Volatile.Read(ref _login)?.Fingerprint;

    public static bool ArePicksCurrent
    {
        get
        {
            TimeSpan? age = DateTime.UtcNow - Current?.SavedUtc;
            return age >= TimeSpan.Zero && age < PicksFreshFor;
        }
    }

    public static void Load()
    {
        SavedAccounts.LiveLogin login = SavedAccounts.ReadLiveLogin();
        lock (Gate)
            UseLogin(login);
    }

    private static void OnAccountsChanged() => _ = Task.Run(Load);

    private static void UseLogin(SavedAccounts.LiveLogin login)
    {
        if (_login == login)
            return;
        Volatile.Write(ref _current, Read(login));
        Volatile.Write(ref _login, login);
    }

    public static void SavePicks(string? login, List<SavedGame> picks) =>
        Save(login, page => page with { Recommended = picks, SavedUtc = DateTime.UtcNow });

    public static void SaveFeatured(string? login, SavedGame game, string? videoPath) =>
        Save(login, page => page with { Featured = game, FeaturedVideoPath = videoPath });

    public static void SaveHistory(string? login, List<SavedGame> games) => Save(login, page => page with { History = games });

    public static async Task LoadPicturesAsync(SavedHomePage? page)
    {
        if (page == null)
            return;
        await Task.WhenAll(page.Recommended.Select(static game => LoadPictureAsync(game.ThumbnailUrl)).Prepend(LoadFeaturedPictureAsync(page.Featured?.ThumbnailUrl)))
            .ConfigureAwait(false);
    }

    public static Task LoadFeaturedPictureAsync(string? url) => LoadPictureAsync(url, GameFolder, FeaturedWidth);

    public static Task LoadPictureAsync(string? url) => LoadPictureAsync(url, GameFolder, CardWidth);

    public static Task LoadHistoryPictureAsync(string? url) => LoadPictureAsync(url, HistoryFolder, CardWidth);

    public static void KeepHistoryPicture(string? url)
    {
        if (!string.IsNullOrEmpty(url))
            DynamicRenderSystem.Keep(url, HistoryFolder);
    }

    private static Task LoadPictureAsync(string? url, string folder, int width) =>
        string.IsNullOrEmpty(url) ? Task.CompletedTask : Task.Run(() => DynamicRenderSystem.LoadKeptAsync(url, folder, width));

    private static void Save(string? owner, Func<SavedHomePage, SavedHomePage> change)
    {
        const string LOG_IDENT = "HomePageCache::Save";
        SavedAccounts.LiveLogin login = SavedAccounts.ReadLiveLogin();
        if (login.Fingerprint != owner)
            return;
        lock (Gate)
        {
            UseLogin(login);
            SavedHomePage page = change(_current ?? new SavedHomePage(null, null, [], Login: login.Fingerprint, UserId: login.UserId));
            Volatile.Write(ref _current, page);
            try
            {
                JsonFile.SerializeAtomic(FilePath, page, createBackup: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The home page could not be saved: " + ex.Message);
            }
        }
    }

    private static SavedHomePage? Read(SavedAccounts.LiveLogin login)
    {
        const string LOG_IDENT = "HomePageCache::Read";
        try
        {
            if (!File.Exists(FilePath))
                return null;
            SavedHomePage page = JsonFile.Deserialize<SavedHomePage>(FilePath, maximumBytes: MaxFileBytes);
            bool isOwn = page.Login == login.Fingerprint || (page.UserId > 0 && page.UserId == login.UserId);
            bool isAnyones = page is { Login: null, UserId: 0 };
            SavedGame? featured = Complete(page.Featured, isOwn);
            return new SavedHomePage(
                featured,
                featured != null && GameVideoStore.IsPlayableVideo(page.FeaturedVideoPath) ? page.FeaturedVideoPath : null,
                isOwn || isAnyones ? CompleteAll(page.Recommended, isOwn) : [],
                isOwn || isAnyones ? CompleteAll(page.History, isOwn) : null,
                login.Fingerprint,
                login.UserId,
                isOwn ? page.SavedUtc : null
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved home page was ignored: " + ex.Message);
            return null;
        }
    }

    private static List<SavedGame> CompleteAll(List<SavedGame>? games, bool keepPurchases) =>
        (games ?? []).Select(game => Complete(game, keepPurchases)).OfType<SavedGame>().DistinctBy(static game => game.UniverseId).ToList();

    private static SavedGame? Complete(SavedGame? game, bool keepPurchases) =>
        game is { UniverseId: > 0 } && !string.IsNullOrWhiteSpace(game.Name)
            ? game with
            {
                PlayerCount = game.PlayerCount ?? string.Empty,
                LikePercent = game.LikePercent ?? string.Empty,
                Purchased = keepPurchases && game.Purchased,
            }
            : null;
}
