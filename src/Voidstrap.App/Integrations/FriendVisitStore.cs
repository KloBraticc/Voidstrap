namespace Voidstrap.Integrations;

internal static class FriendVisitStore
{
    private const int MaxVisits = 5000;

    private const long MaxFileBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private static readonly TimeSpan SameVisitGap = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(2);

    private static readonly object Lock = new();

    private static List<FriendVisit>? _visits;

    private static DateTime _savedAt;

    private static string FilePath => Path.Combine(Paths.Cache, "FriendVisits.json");

    public static void Record(IEnumerable<(long UserId, long UniverseId)> playing)
    {
        lock (Lock)
        {
            List<FriendVisit> visits = Load();
            DateTime now = DateTime.UtcNow;
            bool started = false;
            bool changed = false;
            foreach ((long userId, long universeId) in playing)
            {
                if (userId <= 0 || universeId <= 0)
                    continue;
                changed = true;
                int index = visits.FindLastIndex(visit => visit.UserId == userId && visit.UniverseId == universeId);
                if (index >= 0 && now - visits[index].LastSeenUtc <= SameVisitGap)
                {
                    visits[index] = visits[index] with { LastSeenUtc = now };
                    continue;
                }
                visits.Add(new FriendVisit { UserId = userId, UniverseId = universeId, StartedUtc = now, LastSeenUtc = now });
                started = true;
            }
            if (started || (changed && now - _savedAt >= SaveInterval))
                Save(visits, now);
        }
    }

    public static IReadOnlyList<FriendVisit> Get(long universeId)
    {
        lock (Lock)
        {
            DateTime now = DateTime.UtcNow;
            return Load().Where(visit => visit.UniverseId == universeId && now - visit.LastSeenUtc <= Lifetime).ToList();
        }
    }

    private static void Save(List<FriendVisit> visits, DateTime now)
    {
        const string LOG_IDENT = "FriendVisitStore::Save";

        visits.RemoveAll(visit => now - visit.LastSeenUtc > Lifetime);
        if (visits.Count > MaxVisits)
            visits.RemoveRange(0, visits.Count - MaxVisits);
        _savedAt = now;
        try
        {
            JsonFile.WriteAtomicText(FilePath, JsonSerializer.Serialize(visits), false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Games friends were seen in could not be saved: " + ex.Message);
        }
    }

    private static List<FriendVisit> Load()
    {
        const string LOG_IDENT = "FriendVisitStore::Load";

        if (_visits != null)
            return _visits;
        try
        {
            if (File.Exists(FilePath))
                _visits = JsonSerializer.Deserialize<List<FriendVisit>>(JsonFile.ReadText(FilePath, MaxFileBytes));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Games friends were seen in could not be read: " + ex.Message);
        }
        return _visits ??= [];
    }
}
