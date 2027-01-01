namespace Voidstrap.Integrations;

internal static class ServerListMemory
{
    private const int MaxPlaces = 8;

    private const int PreparedCards = 6;

    private const int FacesPerCard = 5;

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private static readonly object Lock = new();

    private static readonly Dictionary<long, (List<MatchmakerCandidate> Servers, DateTime At)> Places = new();

    public static List<MatchmakerCandidate> Find(long placeId)
    {
        lock (Lock)
            return Places.TryGetValue(placeId, out var place) && DateTime.UtcNow - place.At < Lifetime ? place.Servers : [];
    }

    public static void Remember(long placeId, List<MatchmakerCandidate> servers)
    {
        if (placeId <= 0 || servers.Count == 0)
            return;
        lock (Lock)
        {
            if (Places.Count >= MaxPlaces && !Places.ContainsKey(placeId))
                Places.Remove(Places.MinBy(static place => place.Value.At).Key);
            Places[placeId] = (servers, DateTime.UtcNow);
        }
    }

    public static async Task<IReadOnlyList<string>> PrepareAsync(long placeId, CancellationToken token)
    {
        List<MatchmakerCandidate> servers = await VoidstrapMatchmaker.PreviewServersAsync(placeId, token).ConfigureAwait(false);
        if (servers.Count == 0)
            return [];
        if (Find(placeId).Count == 0)
            Remember(placeId, servers);
        IEnumerable<string> faces = servers
            .OrderByDescending(static server => server.Playing)
            .Take(PreparedCards)
            .SelectMany(static server => server.PlayerTokens.Take(FacesPerCard));
        Dictionary<string, string> pictures = await RobloxServers.GetHeadshotsAsync(faces, token).ConfigureAwait(false);
        return pictures.Values.ToList();
    }
}
