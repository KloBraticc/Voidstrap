using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal static class GameFriendsStore
{
    private const int MaxGames = 60;

    private const long MaxFileBytes = 16 * 1024 * 1024;

    private static readonly object Lock = new();

    private static Dictionary<string, Game>? _games;

    public sealed class Game
    {
        public DateTime UsedAt { get; set; }

        public ConcurrentDictionary<long, GameFriendRecord> Friends { get; set; } = new();
    }

    private static string FilePath => Path.Combine(Paths.Cache, "GameFriends.json");

    public static ConcurrentDictionary<long, GameFriendRecord> Open(long userId, long universeId)
    {
        lock (Lock)
        {
            Dictionary<string, Game> games = Load();
            string key = string.Create(CultureInfo.InvariantCulture, $"{userId}:{universeId}");
            if (!games.TryGetValue(key, out Game? game))
                games[key] = game = new Game();
            game.UsedAt = DateTime.UtcNow;
            return game.Friends;
        }
    }

    public static void Save()
    {
        const string LOG_IDENT = "GameFriendsStore::Save";

        lock (Lock)
        {
            if (_games == null)
                return;
            foreach (string key in _games.OrderByDescending(static pair => pair.Value.UsedAt).Skip(MaxGames).Select(static pair => pair.Key).ToList())
                _games.Remove(key);
            try
            {
                JsonFile.WriteAtomicText(FilePath, JsonSerializer.Serialize(_games), false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Friends who play could not be saved: " + ex.Message);
            }
        }
    }

    private static Dictionary<string, Game> Load()
    {
        const string LOG_IDENT = "GameFriendsStore::Load";

        if (_games != null)
            return _games;
        try
        {
            if (File.Exists(FilePath))
                _games = JsonSerializer.Deserialize<Dictionary<string, Game>>(JsonFile.ReadText(FilePath, MaxFileBytes));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Saved friends who play could not be read: " + ex.Message);
        }
        return _games ??= [];
    }
}
