using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal static class KnownServers
{
    private const int MaxServersPerPlace = 600;

    private const int MaxPlaces = 60;

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(48);

    private static readonly TimeSpan RecentlySeen = TimeSpan.FromHours(6);

    private static readonly ConcurrentDictionary<long, Lazy<Place>> Places = new();

    private static string Folder => Path.Combine(ServerFetchStore.FolderPath, "Servers");

    private static string PathOf(long placeId) => Path.Combine(Folder, placeId.ToString(CultureInfo.InvariantCulture) + ".txt");

    private readonly record struct Address(string Ip, int Port, DateTime SeenUtc);

    private sealed class Place
    {
        public ConcurrentDictionary<string, Address> Servers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Lock Saving { get; } = new();

        public volatile bool Changed;
    }

    private static Place Get(long placeId) => Places.GetOrAdd(placeId, static id => new Lazy<Place>(() => Load(id))).Value;

    public static bool TryGet(long placeId, string jobId, out string ip, out int port)
    {
        bool known = Get(placeId).Servers.TryGetValue(jobId, out Address server) && IsFresh(server);
        ip = known ? server.Ip : "";
        port = known ? server.Port : 0;
        return known;
    }

    public static bool AnyRecent(long placeId, Func<string, string, bool> matches) =>
        Get(placeId).Servers.Any(server => DateTime.UtcNow - server.Value.SeenUtc < RecentlySeen && matches(server.Key, server.Value.Ip));

    public static void Remember(long placeId, string? jobId, string? ip, int port)
    {
        if (placeId <= 0 || !Guid.TryParse(jobId, out _) || !IPAddress.TryParse(ip, out _) || VoidstrapMatchmaker.IsPrivateIp(ip))
            return;
        Place place = Get(placeId);
        place.Servers[jobId] = new Address(ip, port, DateTime.UtcNow);
        place.Changed = true;
    }

    public static void MarkSeen(long placeId, IEnumerable<string> jobIds)
    {
        Place place = Get(placeId);
        foreach (string jobId in jobIds)
        {
            if (!place.Servers.TryGetValue(jobId, out Address server))
                continue;
            place.Servers[jobId] = server with { SeenUtc = DateTime.UtcNow };
            place.Changed = true;
        }
    }

    public static void Save(long placeId)
    {
        const string LOG_IDENT = "KnownServers::Save";

        Place place = Get(placeId);
        lock (place.Saving)
        {
            if (!place.Changed)
                return;
            place.Changed = false;
            try
            {
                foreach ((string jobId, Address saved) in Read(placeId))
                    place.Servers.AddOrUpdate(jobId, saved, (_, own) => own.SeenUtc >= saved.SeenUtc ? own : saved);
                string[] lines =
                [
                    .. place
                        .Servers.Where(static server => IsFresh(server.Value))
                        .OrderByDescending(static server => server.Value.SeenUtc)
                        .Take(MaxServersPerPlace)
                        .Select(static server => string.Create(
                            CultureInfo.InvariantCulture,
                            $"{server.Key} {server.Value.Ip} {server.Value.Port} {new DateTimeOffset(server.Value.SeenUtc).ToUnixTimeSeconds()}"
                        )),
                ];
                string path = PathOf(placeId);
                bool added = !File.Exists(path);
                AtomicFile.Write(path, Encoding.ASCII.GetBytes(string.Join('\n', lines)));
                if (added)
                    RemoveOldPlaces();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The known servers could not be saved: " + ex.Message);
            }
        }
    }

    private static void RemoveOldPlaces()
    {
        foreach (FileInfo old in new DirectoryInfo(Folder).GetFiles("*.txt").OrderByDescending(static file => file.LastWriteTimeUtc).Skip(MaxPlaces))
            old.Delete();
    }

    private static Place Load(long placeId)
    {
        const string LOG_IDENT = "KnownServers::Load";

        Place place = new();
        try
        {
            foreach ((string jobId, Address server) in Read(placeId))
                place.Servers[jobId] = server;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The known servers could not be read: " + ex.Message);
        }
        return place;
    }

    private static IEnumerable<(string JobId, Address Server)> Read(long placeId)
    {
        string path = PathOf(placeId);
        if (!File.Exists(path))
            yield break;
        foreach (string line in File.ReadAllLines(path))
        {
            if (
                line.Split(' ') is [string jobId, string ip, string port, string seen]
                && Guid.TryParse(jobId, out _)
                && IPAddress.TryParse(ip, out _)
                && int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && long.TryParse(seen, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
                && seconds < 253402300800
                && new Address(ip, number, DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime) is var server
                && IsFresh(server)
            )
                yield return (jobId, server);
        }
    }

    private static bool IsFresh(Address server) => DateTime.UtcNow - server.SeenUtc is { } age && age < Lifetime && age > -Lifetime;
}
