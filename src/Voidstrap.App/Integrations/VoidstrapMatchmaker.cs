using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace Voidstrap.Integrations;

public static partial class VoidstrapMatchmaker
{
    private const string LOG_IDENT = "VoidstrapMatchmaker";

    public const int MinCandidateCount = 8;

    public const int MaxCandidateCount = 64;

    private const int FilteredCandidateCeiling = 80;

    private const int ProbeConcurrency = 8;

    private const int JoinTimeoutMs = 2500;
    private const int JoinRequestSpacingMs = 300;
    private const int JoinBurst = 4;
    private const int JoinBurstWindowMs = 1050;
    private const int JoinBurstBlockMs = 600000;
    private const int MaxJoinQuotaResetSeconds = 5;
    private const int JoinBackoffResetMs = 30000;
    private const int MaxJoinFailuresInARow = 4;

    private const int MaxJoinResponseBytes = 1048576;

    private const int MaxServerListPages = 5;

    private const int MaxIpLookupEntries = 1024;

    private const double EmptyPreferenceMs = 60.0;

    private const double FullnessTiebreakMs = 8.0;

    private const double ClosestDatacenterBandMs = 12.0;

    private const double HandoffPingMs = 120.0;

    private const double HandoffFloorMultiplier = 4.0;

    private static readonly TimeSpan LaunchPickLifetime = TimeSpan.FromMinutes(3.0);

    private static readonly object _launchPickLock = new object();

    private static MatchmakerCandidate? _launchPick;

    private static DateTime _launchPickUtc;

    private static readonly TimeSpan OverallDeadline = TimeSpan.FromSeconds(25.0);

    private static readonly TimeSpan LatencyWait = TimeSpan.FromSeconds(2.5);

    private static readonly TimeSpan GeoCacheTtl = TimeSpan.FromHours(6.0);

    private static readonly TimeSpan GeoConsensusGrace = TimeSpan.FromMilliseconds(1500.0);

    private static readonly TimeSpan IpLookupFailCooldown = TimeSpan.FromSeconds(20.0);

    private static readonly TimeSpan WarmPageLifetime = TimeSpan.FromSeconds(30.0);

    private static readonly TimeSpan PrefetchPause = TimeSpan.FromSeconds(30.0);

    private static long _prefetchPausedUntilTicks;

    private const int TopServersLocatedFirst = 40;

    private static readonly ConcurrentDictionary<(long PlaceId, bool PreferEmpty), WarmPage> _warmPages = new();

    private static readonly HttpClient _geoClient = CreateClient("Voidstrap/1.0", TimeSpan.FromSeconds(8.0), acceptJson: true);

    private static readonly HttpClient _serverListClient = CreateClient("Voidstrap/1.0", TimeSpan.FromSeconds(10.0), acceptJson: true);

    private static readonly HttpClient _joinClient = CreateClient(
        "Roblox/WinInet",
        TimeSpan.FromSeconds(8.0),
        acceptJson: true,
        allowAutoRedirect: false
    );

    private static readonly object _geoLock = new object();

    private static readonly SemaphoreSlim _geoRefreshLock = new SemaphoreSlim(1, 1);

    private static UserGeo? _cachedGeo;

    private static DateTime _cachedGeoUtc = DateTime.MinValue;

    private static int _cachedGeoNetworkVersion = -1;

    private static readonly ConcurrentDictionary<string, RobloxDatacenter> _ipLookupCache = new ConcurrentDictionary<
        string,
        RobloxDatacenter
    >(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentQueue<string> _ipLookupOrder = new ConcurrentQueue<string>();

    private static readonly ConcurrentDictionary<string, DateTime> _ipLookupFailUtc = new ConcurrentDictionary<string, DateTime>(
        StringComparer.OrdinalIgnoreCase
    );

    private static readonly ConcurrentQueue<string> _ipLookupFailOrder = new ConcurrentQueue<string>();

    private static readonly SemaphoreSlim _ipLookupLock = new SemaphoreSlim(6, 6);

    private static readonly object _joinBackoffGate = new();
    private static long _joinBackoffUntilMs;
    private static long _nextJoinRequestMs;
    private static readonly Queue<long> _joinSent = new();
    private static bool _joinBurstAllowed;
    private static long _joinBurstBlockedUntilMs;
    private static long _joinQuotaResetMs;
    private static int _joinRateLimitVersion;
    private static int _joinRateLimitStreak;
    private static int _joinFailuresInARow;

    private static string? _csrfToken;

    private const int MaxKnownServerStarts = 4000;

    private static readonly ConcurrentDictionary<string, DateTimeOffset> _knownServerStarts = new ConcurrentDictionary<
        string,
        DateTimeOffset
    >(StringComparer.OrdinalIgnoreCase);

    private static readonly SemaphoreSlim _csrfLock = new SemaphoreSlim(1, 1);

    private sealed record ServerListPage(List<ServerListItem> Items, string? NextCursor);

    private sealed record WarmPage(Task<ServerListPage?> Page, DateTime StartedUtc);

    private static readonly Dictionary<string, string> _countryNormalizationMap = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        { "US", "USA" },
        { "USA", "USA" },
        { "United States", "USA" },
        { "United States of America", "USA" },
        { "GB", "UK" },
        { "UK", "UK" },
        { "United Kingdom", "UK" },
        { "Great Britain", "UK" },
        { "England", "UK" },
        { "NL", "Netherlands" },
        { "Netherlands", "Netherlands" },
        { "Holland", "Netherlands" },
        { "FR", "France" },
        { "France", "France" },
        { "DE", "Germany" },
        { "Germany", "Germany" },
        { "PL", "Poland" },
        { "Poland", "Poland" },
        { "IN", "India" },
        { "India", "India" },
        { "JP", "Japan" },
        { "Japan", "Japan" },
        { "SG", "Singapore" },
        { "Singapore", "Singapore" },
        { "AU", "Australia" },
        { "Australia", "Australia" },
        { "CN", "China" },
        { "China", "China" },
        { "HK", "China" },
        { "Hong Kong", "China" },
        { "CA", "Canada" },
        { "Canada", "Canada" },
        { "BR", "Brazil" },
        { "Brazil", "Brazil" },
        { "KR", "South Korea" },
        { "South Korea", "South Korea" },
        { "Korea", "South Korea" },
        { "TW", "Taiwan" },
        { "Taiwan", "Taiwan" },
        { "ZA", "South Africa" },
        { "South Africa", "South Africa" },
        { "AE", "UAE" },
        { "United Arab Emirates", "UAE" },
        { "RU", "Russia" },
        { "Russia", "Russia" },
        { "MX", "Mexico" },
        { "Mexico", "Mexico" },
        { "CL", "Chile" },
        { "Chile", "Chile" },
        { "AR", "Argentina" },
        { "Argentina", "Argentina" },
    };

    private static HttpClient CreateClient(string userAgent, TimeSpan timeout, bool acceptJson = false, bool allowAutoRedirect = true)
    {
        HttpClient client = Voidstrap.Utility.VpnHttpClient.Create(
            timeout,
            handler =>
            {
                handler.UseCookies = false;
                handler.AllowAutoRedirect = allowAutoRedirect;
            }
        );
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        if (acceptJson)
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public static int EstimatePingMs(double distanceKm)
    {
        if (double.IsNaN(distanceKm) || distanceKm < 0.0)
            return -1;
        return Math.Clamp((int)Math.Round(5.0 + distanceKm / 75.0), 1, 999);
    }

    private static double EstimateRttMs(double distanceKm)
    {
        if (double.IsNaN(distanceKm) || distanceKm < 0.0)
            return 999.0;
        return 5.0 + distanceKm / 75.0;
    }

    public static async Task<(int Ms, bool Measured)> ResolvePingAsync(string? ip, UserGeo geo, RobloxDatacenter dc, CancellationToken token)
    {
        int measured = await DatacenterLatency.GetMsForIpAsync(ip, token).ConfigureAwait(false);
        return measured >= 0 ? (Math.Clamp(measured, 1, 999), true) : (EstimatePing(geo, dc), false);
    }

    private static (int Ms, bool Measured) ResolveSavedPing(string ip, UserGeo geo, RobloxDatacenter dc) =>
        DatacenterLatency.TryGetCached(ServerFetchStore.GetSlash24Cidr(ip), out int measured)
            ? (Math.Clamp(measured, 1, 999), true)
            : (EstimatePing(geo, dc), false);

    private static int EstimatePing(UserGeo geo, RobloxDatacenter dc)
    {
        double estimate = EstimateRttMs(HaversineKm(geo.Lat, geo.Lon, dc.Lat, dc.Lon)) * DatacenterLatency.CalibrationRatio(geo.Lat, geo.Lon);
        return Math.Clamp((int)Math.Round(estimate), 1, 999);
    }

    private static double ResolveFloorMs(UserGeo geo)
    {
        int best = DatacenterLatency.BestKnownMs();
        if (best >= 0)
            return best;
        return EstimateRttMs(NearestDatacenterKm(geo)) * DatacenterLatency.CalibrationRatio(geo.Lat, geo.Lon);
    }

    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = ToRad(lat2 - lat1);
        double dLon = ToRad(lon2 - lon1);
        double a =
            Math.Sin(dLat / 2.0) * Math.Sin(dLat / 2.0)
            + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Sin(dLon / 2.0) * Math.Sin(dLon / 2.0);
        return 6371.0 * (2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a)));
    }

    private static double ToRad(double d) => d * Math.PI / 180.0;

    public static string NormalizeCountryCode(string? country)
    {
        if (string.IsNullOrWhiteSpace(country))
            return country ?? "";
        return _countryNormalizationMap.TryGetValue(country.Trim(), out string? mapped) ? mapped : country;
    }

    public static string CountryToIso2(string? country) => Voidstrap.Utility.CountryFlag.ToIso2(country);

    public static string CountryToDisplayName(string? country) => Voidstrap.Utility.CountryFlag.ToDisplayName(country);

    public static string DatacenterKey(RobloxDatacenter? dc) => dc == null ? "" : dc.City + "|" + NormalizeCountryCode(dc.Country);

    public static bool MatchesPreferredDc(RobloxDatacenter? dc, string? preferredKey)
    {
        if (dc == null || string.IsNullOrWhiteSpace(preferredKey))
            return false;
        int sep = preferredKey.IndexOf('|');
        string city = sep < 0 ? preferredKey : preferredKey.Substring(0, sep);
        string country = sep < 0 ? "" : preferredKey.Substring(sep + 1);
        if (!string.Equals(dc.City, city, StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.IsNullOrEmpty(country) || string.IsNullOrEmpty(dc.Country))
            return true;
        return string.Equals(NormalizeCountryCode(country), NormalizeCountryCode(dc.Country), StringComparison.OrdinalIgnoreCase);
    }

    public static string BlockKey(string? city, string? country)
    {
        string iso = CountryToIso2(country);
        return (city ?? "").Trim() + "|" + (iso.Length == 2 ? iso : (country ?? "").Trim());
    }

    public static string BlockKey(RobloxDatacenter? dc) => dc == null ? "" : BlockKey(dc.City, dc.Country);

    public static string StoredBlockKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "";
        int sep = key.IndexOf('|');
        return sep < 0 ? BlockKey(key, null) : BlockKey(key[..sep], key[(sep + 1)..]);
    }

    public static HashSet<string> GetBlockedDatacenters()
    {
        HashSet<string> blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in App.Settings.Prop.VoidstrapMatchmakerDisabledDatacenters ?? new List<string>())
        {
            if (!string.IsNullOrWhiteSpace(key))
                blocked.Add(StoredBlockKey(key));
        }
        return blocked;
    }

    public static int ResolveEffectiveCandidateCount()
    {
        if (!App.Settings.Prop.VoidstrapMatchmakerAutoCandidates)
            return Math.Clamp(App.Settings.Prop.VoidstrapMatchmakerMaxCandidates, MinCandidateCount, MaxCandidateCount);
        int blocked = GetBlockedDatacenters().Count;
        return Math.Clamp(40 + blocked * 4, 40, MaxCandidateCount);
    }

    public static async Task<UserGeo?> GetUserGeoAsync(CancellationToken token = default)
    {
        int networkVersion = Voidstrap.Utility.VpnHttpClient.NetworkVersion;
        lock (_geoLock)
        {
            if (_cachedGeo != null && _cachedGeoNetworkVersion == networkVersion && DateTime.UtcNow - _cachedGeoUtc < GeoCacheTtl)
                return _cachedGeo;
        }
        await _geoRefreshLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            networkVersion = Voidstrap.Utility.VpnHttpClient.NetworkVersion;
            lock (_geoLock)
            {
                if (_cachedGeo != null && _cachedGeoNetworkVersion == networkVersion && DateTime.UtcNow - _cachedGeoUtc < GeoCacheTtl)
                    return _cachedGeo;
            }
            UserGeo? known = LoadSavedGeo();
            UserGeo? result = await FirstUserGeoAsync(known, token).ConfigureAwait(false);
            if (result != null && ReferenceEquals(result, known))
            {
                lock (_geoLock)
                {
                    _cachedGeo = result;
                    _cachedGeoUtc = DateTime.UtcNow;
                    _cachedGeoNetworkVersion = networkVersion;
                }
                App.Logger.WriteLine(LOG_IDENT, "This is the same connection as last time, using the saved location");
                return result;
            }
            if (!string.IsNullOrWhiteSpace(result?.Ip))
                DatacenterLatency.UpdatePublicIp(result.Ip);
            if (result != null && LooksLikeVpn(result))
            {
                if (known is { UtcOffsetMinutes: int savedOffset } && Math.Abs(savedOffset - LocalOffsetMinutes) <= 90 && HaversineKm(known.Lat, known.Lon, result.Lat, result.Lon) > 300.0)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Location looks like a VPN exit because its time zone does not match this PC, using the last real location");
                    lock (_geoLock)
                    {
                        _cachedGeo = known;
                        _cachedGeoUtc = DateTime.UtcNow;
                        _cachedGeoNetworkVersion = networkVersion;
                    }
                    return known;
                }
                App.Logger.WriteLine(LOG_IDENT, "Location looks like a VPN exit and no real location is saved yet, matching against the VPN location");
            }
            if (result == null || !IsValidCoordinate(result.Lat, result.Lon))
            {
                App.Logger.WriteWarning(
                    LOG_IDENT,
                    known == null
                        ? "All geo providers failed and no location was saved yet, cannot match by location"
                        : "Geo providers are unreachable right now, using the last known location"
                );
                return known;
            }
            if (!LooksLikeVpn(result))
                SaveGeo(result);
            lock (_geoLock)
            {
                _cachedGeo = result;
                _cachedGeoUtc = DateTime.UtcNow;
                _cachedGeoNetworkVersion = networkVersion;
            }
            App.Logger.WriteLine(LOG_IDENT, "User geo resolved");
            return result;
        }
        finally
        {
            _geoRefreshLock.Release();
        }
    }

    private static string SavedGeoPath => Path.Combine(ServerFetchStore.FolderPath, "UserGeo.json");

    private static async Task<UserGeo?> FirstUserGeoAsync(UserGeo? known, CancellationToken token)
    {
        using CancellationTokenSource race = CancellationTokenSource.CreateLinkedTokenSource(token);
        List<UserGeo> answers = [];
        Task? graceTask = null;
        List<Task<UserGeo?>> pending =
        [
            TryGeoProviderAsync("https://ipinfo.io/json", ParseIpInfo, race.Token),
            TryGeoProviderAsync("https://ipwho.is/", ParseIpWhoIs, race.Token),
            TryGeoProviderAsync("https://get.geojs.io/v1/ip/geo.json", ParseGeoJs, race.Token),
        ];
        try
        {
            while (pending.Count > 0)
            {
                Task<UserGeo?> finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);
                UserGeo? geo = finished.IsCompletedSuccessfully ? finished.Result : null;
                if (geo != null && IsValidCoordinate(geo.Lat, geo.Lon))
                {
                    if (known != null && !LooksLikeVpn(known) && DatacenterLatency.IsCurrentNetwork(geo.Ip))
                        return known;
                    answers.Add(geo);
                    if (graceTask == null)
                    {
                        graceTask = Task.Delay(GeoConsensusGrace, race.Token);
                        pending.Add(GeoGraceAsync(graceTask));
                    }
                }
                token.ThrowIfCancellationRequested();
                if (graceTask is { IsCompleted: true } || answers.Count == 3)
                    break;
            }
            return ChooseConsensusGeo(answers);
        }
        finally
        {
            race.Cancel();
            foreach (Task<UserGeo?> task in pending)
                _ = task.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
        }
    }

    private static async Task<UserGeo?> GeoGraceAsync(Task grace)
    {
        await grace.ConfigureAwait(false);
        return null;
    }

    internal static UserGeo? ChooseConsensusGeo(IReadOnlyList<UserGeo> answers)
    {
        if (answers.Count <= 2)
            return answers.FirstOrDefault();
        return answers.OrderBy(geo => answers.Sum(other => HaversineKm(geo.Lat, geo.Lon, other.Lat, other.Lon))).First();
    }

    private static UserGeo? LoadSavedGeo()
    {
        try
        {
            if (!File.Exists(SavedGeoPath))
                return null;
            UserGeo? geo = JsonSerializer.Deserialize<UserGeo>(File.ReadAllText(SavedGeoPath));
            return geo != null && IsValidCoordinate(geo.Lat, geo.Lon) && (geo.Lat != 0.0 || geo.Lon != 0.0) ? geo : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveGeo(UserGeo geo)
    {
        try
        {
            Directory.CreateDirectory(ServerFetchStore.FolderPath);
            Voidstrap.Utility.JsonFile.WriteAtomicText(SavedGeoPath, JsonSerializer.Serialize(geo));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not save the last known location: " + ex.Message);
        }
    }

    private static bool IsValidCoordinate(double lat, double lon)
    {
        return double.IsFinite(lat) && double.IsFinite(lon) && lat is >= -90.0 and <= 90.0 && lon is >= -180.0 and <= 180.0;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _geoCooldowns = new();

    private static async Task<UserGeo?> TryGeoProviderAsync(string url, Func<JsonElement, UserGeo?> parser, CancellationToken token)
    {
        string host = new Uri(url).Host;
        if (_geoCooldowns.TryGetValue(host, out DateTime until) && DateTime.UtcNow < until)
            return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(
                await Utility.Http.GetStringBoundedAsync(_geoClient, url, 262144, token).ConfigureAwait(false)
            );
            return parser(doc.RootElement);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is Utility.Http.RateLimitedException)
                _geoCooldowns[host] = DateTime.UtcNow.AddMinutes(15);
            App.Logger.WriteWarning(LOG_IDENT, "Geo provider failed (" + url + "): " + ex.Message);
            return null;
        }
    }

    private static UserGeo? ParseIpInfo(JsonElement root)
    {
        if (!root.TryGetProperty("loc", out JsonElement locEl))
            return null;
        string[] parts = (locEl.GetString() ?? "").Split(',');
        if (
            parts.Length != 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
        )
            return null;
        return new UserGeo
        {
            Lat = lat,
            Lon = lon,
            City = ReadString(root, "city"),
            Region = ReadString(root, "region"),
            Country = ReadString(root, "country"),
            UtcOffsetMinutes = OffsetFromZoneId(ReadString(root, "timezone")),
            Ip = ReadString(root, "ip"),
        };
    }

    private static UserGeo? ParseIpWhoIs(JsonElement root)
    {
        if (root.TryGetProperty("success", out JsonElement ok) && ok.ValueKind == JsonValueKind.False)
            return null;
        if (!TryReadDouble(root, "latitude", out double lat) || !TryReadDouble(root, "longitude", out double lon))
            return null;
        return new UserGeo
        {
            Lat = lat,
            Lon = lon,
            City = ReadString(root, "city"),
            Region = ReadString(root, "region"),
            Country = ReadString(root, "country_code"),
            UtcOffsetMinutes = root.TryGetProperty("timezone", out JsonElement zone) && zone.ValueKind == JsonValueKind.Object && TryReadDouble(zone, "offset", out double seconds)
                ? (int)Math.Round(seconds / 60.0)
                : null,
            Ip = ReadString(root, "ip"),
        };
    }

    private static UserGeo? ParseGeoJs(JsonElement root)
    {
        if (!TryReadDouble(root, "latitude", out double lat) || !TryReadDouble(root, "longitude", out double lon))
            return null;
        return new UserGeo
        {
            Lat = lat,
            Lon = lon,
            City = ReadString(root, "city"),
            Region = ReadString(root, "region"),
            Country = ReadString(root, "country_code"),
            UtcOffsetMinutes = OffsetFromZoneId(ReadString(root, "timezone")),
            Ip = ReadString(root, "ip"),
        };
    }

    private static int? OffsetFromZoneId(string zoneId)
    {
        if (string.IsNullOrWhiteSpace(zoneId))
            return null;
        try
        {
            return (int)Math.Round(TimeZoneInfo.FindSystemTimeZoneById(zoneId).GetUtcOffset(DateTime.UtcNow).TotalMinutes);
        }
        catch
        {
            return null;
        }
    }

    private static int LocalOffsetMinutes => (int)Math.Round(TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes);

    internal static bool LooksLikeVpn(UserGeo geo) => geo.UtcOffsetMinutes is int offset && Math.Abs(offset - LocalOffsetMinutes) > 90;

    private static string ReadString(JsonElement root, string prop)
    {
        return root.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";
    }

    private static bool TryReadDouble(JsonElement root, string prop, out double value)
    {
        value = 0.0;
        if (!root.TryGetProperty(prop, out JsonElement el))
            return false;
        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetDouble(out value);
        return el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static async Task<RobloxDatacenter?> LookupUnknownIpAsync(string? ip, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(ip) || IsPrivateIp(ip))
            return null;
        RobloxDatacenter? mapped = RobloxDatacenterMap.Map(ip);
        if (mapped != null)
            return mapped;
        LearnedServerEntry? learned = ServerFetchStore.Lookup(ip);
        if (learned != null && (learned.Lat != 0.0 || learned.Lon != 0.0))
        {
            return new RobloxDatacenter
            {
                City = learned.City,
                Region = learned.Region,
                Country = NormalizeCountryCode(learned.Country),
                Lat = learned.Lat,
                Lon = learned.Lon,
            };
        }
        if (_ipLookupCache.TryGetValue(ip, out RobloxDatacenter? cached))
            return cached;
        if (_ipLookupFailUtc.TryGetValue(ip, out DateTime failedUtc) && DateTime.UtcNow - failedUtc < IpLookupFailCooldown)
            return null;
        _ipLookupFailUtc.TryRemove(ip, out _);

        UserGeo? geo;
        await _ipLookupLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_ipLookupCache.TryGetValue(ip, out RobloxDatacenter? raced))
                return raced;
            geo =
                await TryGeoProviderAsync("https://ipinfo.io/" + ip + "/json", ParseIpInfo, token).ConfigureAwait(false)
                ?? await TryGeoProviderAsync("https://ipwho.is/" + ip, ParseIpWhoIs, token).ConfigureAwait(false)
                ?? await TryGeoProviderAsync("https://get.geojs.io/v1/ip/geo/" + ip + ".json", ParseGeoJs, token).ConfigureAwait(false);
        }
        finally
        {
            _ipLookupLock.Release();
        }

        if (geo == null)
        {
            StoreIpLookupFailure(ip);
            return null;
        }
        RobloxDatacenter dc = new RobloxDatacenter
        {
            City = geo.City,
            Region = geo.Region,
            Country = NormalizeCountryCode(geo.Country),
            Lat = geo.Lat,
            Lon = geo.Lon,
        };
        StoreIpLookup(ip, dc);
        App.Logger.WriteLine(LOG_IDENT, $"Resolved unknown IP {ip}: {dc.City}, {dc.Country} ({dc.Lat:F2}, {dc.Lon:F2})");
        return dc;
    }

    private static void StoreIpLookup(string ip, RobloxDatacenter datacenter)
    {
        if (_ipLookupCache.TryAdd(ip, datacenter))
            _ipLookupOrder.Enqueue(ip);
        else
            _ipLookupCache[ip] = datacenter;
        while (_ipLookupCache.Count > MaxIpLookupEntries && _ipLookupOrder.TryDequeue(out string? oldest))
            _ipLookupCache.TryRemove(oldest, out _);
    }

    private static void StoreIpLookupFailure(string ip)
    {
        if (_ipLookupFailUtc.TryAdd(ip, DateTime.UtcNow))
            _ipLookupFailOrder.Enqueue(ip);
        else
            _ipLookupFailUtc[ip] = DateTime.UtcNow;
        while (_ipLookupFailUtc.Count > MaxIpLookupEntries && _ipLookupFailOrder.TryDequeue(out string? oldest))
            _ipLookupFailUtc.TryRemove(oldest, out _);
    }

    internal static void RememberLaunchPick(MatchmakerCandidate candidate)
    {
        if (string.IsNullOrEmpty(candidate.JobId))
            return;
        lock (_launchPickLock)
        {
            _launchPick = candidate;
            _launchPickUtc = DateTime.UtcNow;
        }
    }

    internal static MatchmakerPick? DescribeLaunchPick(string launchArgs)
    {
        lock (_launchPickLock)
        {
            return _launchPick != null && launchArgs.Contains(_launchPick.JobId, StringComparison.OrdinalIgnoreCase)
                ? new MatchmakerPick
                {
                    JobId = _launchPick.JobId,
                    City = _launchPick.Datacenter?.City ?? "",
                    PingMs = _launchPick.EstimatedPingMs,
                    MeetsGoal = _launchPick.MeetsGoal,
                }
                : null;
        }
    }

    internal static void RememberLaunchPick(MatchmakerPick pick) =>
        RememberLaunchPick(new MatchmakerCandidate
        {
            JobId = pick.JobId,
            Datacenter = new RobloxDatacenter { City = pick.City },
            EstimatedPingMs = pick.PingMs,
            MeetsGoal = pick.MeetsGoal,
        });

    internal static MatchmakerCandidate? FindLaunchPick(string? jobId)
    {
        if (string.IsNullOrEmpty(jobId))
            return null;
        lock (_launchPickLock)
        {
            if (_launchPick == null || DateTime.UtcNow - _launchPickUtc > LaunchPickLifetime)
                return null;
            return string.Equals(_launchPick.JobId, jobId, StringComparison.OrdinalIgnoreCase) ? _launchPick : null;
        }
    }

    public static double NearestDatacenterKm(UserGeo geo)
    {
        double best = double.PositiveInfinity;
        foreach (RobloxDatacenter dc in RobloxDatacenterMap.AllDatacenters())
        {
            if (dc.Lat == 0.0 && dc.Lon == 0.0)
                continue;
            double km = HaversineKm(geo.Lat, geo.Lon, dc.Lat, dc.Lon);
            if (km < best)
                best = km;
        }
        return double.IsPositiveInfinity(best) ? 0.0 : best;
    }

    public static async Task<MatchmakerCandidate?> PickBestJobIdAsync(
        long placeId,
        IEnumerable<string>? exclude = null,
        int maxCandidates = 40,
        string? preferredOverride = null,
        CancellationToken token = default,
        bool launching = false
    )
    {
        try
        {
            return await PickBestCoreAsync(placeId, exclude, maxCandidates, preferredOverride, launching, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, "Matchmaking failed", ex);
            return null;
        }
    }

    private static MatchmakerCandidate ToUnlocatedCandidate(ServerListItem server) =>
        new()
        {
            JobId = server.JobId,
            Playing = server.Playing,
            MaxPlayers = server.MaxPlayers,
            Ping = server.Ping,
            Fps = server.FPS,
            PlayerTokens = server.PlayerTokens,
        };

    public static async Task<MatchmakerServerScan> ScanServersAsync(
        long placeId,
        string? preferredOverride = null,
        string? includeJobId = null,
        Action<MatchmakerCandidate>? onResult = null,
        CancellationToken token = default,
        Action<IReadOnlyList<MatchmakerCandidate>>? onListed = null,
        bool locateFullestFirst = false
    )
    {
        if (placeId <= 0)
            return new MatchmakerServerScan { Status = MatchmakerScanStatus.NoServers };

        using CancellationTokenSource deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadlineCts.CancelAfter(OverallDeadline);
        CancellationToken scanToken = deadlineCts.Token;

        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (string.IsNullOrEmpty(cookie))
        {
            App.Logger.WriteLine(
                LOG_IDENT,
                "No Roblox cookie found, the server browser needs a signed in account to resolve server locations"
            );
            return new MatchmakerServerScan { Status = MatchmakerScanStatus.SignedOut };
        }

        string preferred = (preferredOverride ?? App.Settings.Prop.VoidstrapMatchmakerPreferredDatacenter ?? "").Trim();
        HashSet<string> blocked = GetBlockedDatacenters();
        bool preferEmpty = App.Settings.Prop.VoidstrapMatchmakerPreferEmpty;
        int probeBudget = Math.Clamp(ResolveEffectiveCandidateCount(), MinCandidateCount, MaxCandidateCount);
        if (preferred.Length > 0 || blocked.Count > 0)
            probeBudget = Math.Min(FilteredCandidateCeiling, probeBudget * 2);
        probeBudget = Math.Max(probeBudget, MaxCandidateCount);

        int rateLimitVersion = Volatile.Read(ref _joinRateLimitVersion);
        _ = DatacenterLatency.MeasureAllAsync(DatacenterLatency.KnownCidrs(), scanToken);
        Task<UserGeo?> geoTask = GetUserGeoAsync(scanToken);
        Task<List<ServerListItem>> poolTask = ListPublicServersAsync(
            placeId,
            cookie,
            MaxServerListPages,
            preferEmpty,
            scanToken,
            onListed == null ? null : page => onListed(page.Select(ToUnlocatedCandidate).ToList())
        );
        Task csrfTask = PrimeCsrfAsync(placeId, cookie, rateLimitVersion, scanToken);
        await Task.WhenAll(geoTask, poolTask, csrfTask).ConfigureAwait(false);

        UserGeo? geo = await geoTask.ConfigureAwait(false);
        List<ServerListItem> pool = await poolTask.ConfigureAwait(false);
        if (pool.Count == 0)
            return new MatchmakerServerScan
            {
                Status = ActivityWatcher.ServerListRateLimited ? MatchmakerScanStatus.RateLimited : MatchmakerScanStatus.NoServers,
            };
        if (geo == null)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The server browser cannot rank servers without your location");
            return new MatchmakerServerScan { Status = MatchmakerScanStatus.NoLocation, Listed = pool.Count };
        }

        KnownServers.MarkSeen(placeId, pool.Select(server => server.JobId));
        List<ServerListItem> known = pool.Where(server => KnownServers.TryGet(placeId, server.JobId, out _, out _)).ToList();
        List<ServerListItem> ranked = pool.Except(known).ToList();
        if (locateFullestFirst)
            ranked = ranked.OrderByDescending(server => server.Playing).ToList();
        int leading = locateFullestFirst ? Math.Min(TopServersLocatedFirst, probeBudget) : 0;
        List<ServerListItem> probeList =
            ranked.Count > probeBudget
                ? ranked.Take(leading).Concat(Stratify(ranked.Skip(leading).ToList(), probeBudget - leading)).ToList()
                : ranked;
        probeList.InsertRange(0, known);
        if (
            !string.IsNullOrEmpty(includeJobId)
            && !probeList.Any(x => string.Equals(x.JobId, includeJobId, StringComparison.OrdinalIgnoreCase))
        )
        {
            ServerListItem? current = pool.FirstOrDefault(x => string.Equals(x.JobId, includeJobId, StringComparison.OrdinalIgnoreCase));
            if (current != null)
                probeList.Insert(0, current);
        }
        App.Logger.WriteLine(LOG_IDENT, $"Server browser probing {probeList.Count - known.Count} of {pool.Count} servers for place {placeId}, {known.Count} already known");

        List<MatchmakerCandidate> probed;
        try
        {
            probed = await LocateAllAsync(placeId, probeList, cookie, geo, preferEmpty, rateLimitVersion, onResult, scanToken).ConfigureAwait(false);
        }
        finally
        {
            _ = Task.Run(() => KnownServers.Save(placeId), CancellationToken.None);
        }
        bool rateLimited = JoinProbesPaused(rateLimitVersion);
        if (probed.Count == 0)
            return new MatchmakerServerScan
            {
                Status = rateLimited ? MatchmakerScanStatus.RateLimited : MatchmakerScanStatus.Unresolved,
                Servers = pool.Select(ToUnlocatedCandidate).ToList(),
                Listed = pool.Count,
            };

        double floorMs = ResolveFloorMs(geo);
        MatchmakerCandidate? best = SelectWinner(probed, preferred, blocked, preferEmpty);
        MatchmakerScanStatus status = MatchmakerScanStatus.Ok;
        if (rateLimited)
        {
            status = MatchmakerScanStatus.RateLimited;
        }
        else if (best == null)
        {
            status = MatchmakerScanStatus.AllBlocked;
        }
        else if (ShouldHandOff(best.EstimatedPingMs, floorMs, preferred.Length > 0 && MatchesPreferredDc(best.Datacenter, preferred)))
        {
            App.Logger.WriteLine(LOG_IDENT, $"Every server the browser found is far away, the best is about {best.EstimatedPingMs}ms");
            status = MatchmakerScanStatus.AllFar;
        }

        return new MatchmakerServerScan
        {
            Status = status,
            Servers = probed.OrderBy(c => c.Score).ToList(),
            Best = best,
            Listed = pool.Count,
        };
    }

    internal static MatchmakerCandidate? SelectWinner(
        List<MatchmakerCandidate> probed,
        string preferred,
        HashSet<string> blocked,
        bool preferEmpty
    )
    {
        if (probed.Count == 0)
            return null;

        MatchmakerCandidate? closestOverall = probed.OrderBy(c => c.EstimatedPingMs).ThenBy(c => c.DistanceKm).FirstOrDefault();
        App.Logger.WriteLine(
            LOG_IDENT,
            "Datacenters seen: "
                + string.Join(
                    ", ",
                    probed
                        .GroupBy(c => DatacenterKey(c.Datacenter))
                        .Select(g => $"{g.First().Datacenter?.City}({g.Min(c => c.EstimatedPingMs)}ms {(g.Any(c => c.LatencyMeasured) ? "measured" : "estimated")} x{g.Count()})")
                )
        );

        List<MatchmakerCandidate> allowed = probed.Where(c => !blocked.Contains(BlockKey(c.Datacenter))).ToList();
        if (allowed.Count == 0)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Every probed server was in a blocked datacenter, nothing to pick");
            return null;
        }
        List<MatchmakerCandidate> verified = allowed.Where(c => c.LocationVerified).ToList();
        if (verified.Count > 0)
            allowed = verified;

        string? blockedClosestCity = null;
        double blockedClosestKm = 0.0;
        if (closestOverall?.Datacenter != null && blocked.Contains(BlockKey(closestOverall.Datacenter)))
        {
            blockedClosestCity = closestOverall.Datacenter.City;
            blockedClosestKm = closestOverall.DistanceKm;
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Closest datacenter {blockedClosestCity} ({closestOverall.EstimatedPingMs}ms) is blocked, skipping it"
            );
        }

        bool preferredMatched = false;
        if (preferred.Length > 0)
        {
            List<MatchmakerCandidate> inPreferred = allowed.Where(c => MatchesPreferredDc(c.Datacenter, preferred)).ToList();
            preferredMatched = inPreferred.Count > 0;
            if (preferredMatched)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Preferred datacenter matched {inPreferred.Count} servers");
                allowed = inPreferred;
            }
            else
            {
                App.Logger.WriteLine(
                    LOG_IDENT,
                    "Preferred datacenter had no servers in this list, falling back to the closest allowed one"
                );
            }
        }
        if (!preferredMatched)
        {
            double closestRtt = allowed.Min(c => (double)c.EstimatedPingMs);
            List<MatchmakerCandidate> close = allowed.Where(c => c.EstimatedPingMs <= closestRtt + ClosestDatacenterBandMs).ToList();
            if (close.Count > 0)
                allowed = close;
            if (!preferEmpty)
            {
                List<MatchmakerCandidate> active = allowed.Where(c => c.MaxPlayers <= 0 || c.Playing >= 4).ToList();
                if (active.Count > 0)
                    allowed = active;
                List<MatchmakerCandidate> headroom = allowed.Where(HasSafeJoinHeadroom).ToList();
                if (headroom.Count > 0)
                    allowed = headroom;
            }
        }

        MatchmakerCandidate winner = allowed.OrderBy(c => c.Score).First();
        return new MatchmakerCandidate
        {
            JobId = winner.JobId,
            MachineAddress = winner.MachineAddress,
            Port = winner.Port,
            Datacenter = winner.Datacenter,
            DistanceKm = winner.DistanceKm,
            Playing = winner.Playing,
            MaxPlayers = winner.MaxPlayers,
            Ping = winner.Ping,
            EstimatedPingMs = winner.EstimatedPingMs,
            LatencyMeasured = winner.LatencyMeasured,
            Score = winner.Score,
            Fps = winner.Fps,
            PlayerTokens = winner.PlayerTokens,
            LocationVerified = winner.LocationVerified,
            MeetsGoal = winner.MeetsGoal,
            BlockedClosestCity = blockedClosestCity,
            BlockedClosestDistanceKm = blockedClosestKm,
        };
    }

    internal static bool ShouldHandOff(double winnerPingMs, double floorMs, bool winnerIsPreferred)
    {
        if (winnerIsPreferred)
            return false;
        return winnerPingMs > HandoffPingMs && winnerPingMs > floorMs * HandoffFloorMultiplier;
    }

    private static bool HasSafeJoinHeadroom(MatchmakerCandidate candidate)
    {
        if (candidate.MaxPlayers <= 0)
            return true;
        int open = candidate.MaxPlayers - candidate.Playing;
        return open >= Math.Max(2, (int)Math.Ceiling(candidate.MaxPlayers * 0.08));
    }

    private static List<ServerListItem> Stratify(List<ServerListItem> items, int target)
    {
        List<ServerListItem> picked = new List<ServerListItem>(target);
        double step = (double)items.Count / target;
        for (int i = 0; i < target; i++)
        {
            int idx = Math.Min(items.Count - 1, (int)Math.Floor(i * step));
            picked.Add(items[idx]);
        }
        return picked;
    }

    private static double PopulationPenaltyMs(int playing, int maxPlayers, bool preferEmpty)
    {
        double fullness = maxPlayers > 0 ? Math.Clamp((double)playing / maxPlayers, 0.0, 1.0) : 0.5;
        if (preferEmpty)
            return fullness * EmptyPreferenceMs + JoinHeadroomPenaltyMs(playing, maxPlayers);
        double sparsePenalty = playing switch
        {
            <= 0 => 100.0,
            1 => 80.0,
            2 => 60.0,
            3 => 45.0,
            _ => fullness < 0.15 ? (0.15 - fullness) * 80.0 : 0.0,
        };
        double crowdedPenalty = fullness > 0.85 ? (fullness - 0.85) * 120.0 : 0.0;
        double fullnessTiebreak = Math.Abs(fullness - 0.65) * FullnessTiebreakMs;
        return sparsePenalty + crowdedPenalty + fullnessTiebreak + JoinHeadroomPenaltyMs(playing, maxPlayers);
    }

    private static double JoinHeadroomPenaltyMs(int playing, int maxPlayers)
    {
        if (maxPlayers <= 0)
            return 0.0;
        int open = maxPlayers - playing;
        if (open <= 1)
            return 120.0;
        if (open == 2)
            return 35.0;
        return 0.0;
    }

    private static bool _joinV2Missing;

    private static bool UseV2()
    {
        return App.Settings.Prop.VoidstrapMatchmakerGamejoinApiVersion >= 2 && !Volatile.Read(ref _joinV2Missing);
    }

    private static async Task PrimeCsrfAsync(long placeId, string cookie, int rateLimitVersion, CancellationToken token, bool launching = false)
    {
        if (!string.IsNullOrEmpty(_csrfToken))
            return;
        await _csrfLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(_csrfToken))
                return;
            using HttpRequestMessage req = launching
                ? BuildAnyServerRequest(placeId, cookie)
                : BuildJoinRequest(UseV2(), placeId, Guid.Empty.ToString(), cookie);
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            using HttpResponseMessage? res = await SendJoinRequestAsync(
                    req,
                    rateLimitVersion,
                    timeoutCts,
                    includeCsrf: false,
                    testsServer: !launching
                )
                .ConfigureAwait(false);
            if (
                res != null && res.StatusCode != HttpStatusCode.TooManyRequests
                && res.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? values)
            )
                _csrfToken = values.FirstOrDefault();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "CSRF prime failed, probes will fetch it on demand: " + ex.Message);
        }
        finally
        {
            _csrfLock.Release();
        }
    }

    private static HttpRequestMessage BuildJoinRequest(bool useV2, long placeId, string jobId, string cookie) =>
        BuildJoinRequest(
            useV2 ? "v2/join-game-instance" : "v1/join-game-instance",
            $"\"placeId\":{placeId},\"gameId\":\"{JsonEncodedText.Encode(jobId)}\"" + (useV2 ? ",\"joinOrigin\":\"VoidstrapFetchInfo\"" : ""),
            cookie
        );

    private static HttpRequestMessage BuildAnyServerRequest(long placeId, string cookie) =>
        BuildJoinRequest("v1/join-game", $"\"placeId\":{placeId},\"isTeleport\":false", cookie);

    private static HttpRequestMessage BuildJoinRequest(string path, string target, string cookie)
    {
        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, "https://gamejoin.roblox.com/" + path);
        req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
        req.Headers.Referrer = new Uri("https://www.roblox.com/");
        req.Content = new StringContent($"{{{target},\"gameJoinAttemptId\":\"{Guid.NewGuid()}\"}}", Encoding.UTF8, "application/json");
        return req;
    }

    private static bool JoinProbesPaused(int rateLimitVersion) =>
        Volatile.Read(ref _joinRateLimitVersion) != rateLimitVersion ||
        Environment.TickCount64 < Volatile.Read(ref _joinBackoffUntilMs);

    private static async Task<HttpResponseMessage?> SendJoinRequestAsync(
        HttpRequestMessage request,
        int rateLimitVersion,
        CancellationTokenSource timeoutCts,
        bool includeCsrf = true,
        bool testsServer = true
    )
    {
        CancellationToken token = timeoutCts.Token;
        Task<HttpResponseMessage> responseTask;
        while (true)
        {
            long waitMs;
            lock (_joinBackoffGate)
            {
                token.ThrowIfCancellationRequested();
                if (JoinProbesPaused(rateLimitVersion))
                    return null;
                long now = Environment.TickCount64;
                waitMs = testsServer ? NextJoinRequestMs(now) - now : 0;
                if (waitMs <= 0)
                {
                    string? csrfToken = includeCsrf ? Volatile.Read(ref _csrfToken) : null;
                    if (!string.IsNullOrEmpty(csrfToken))
                        request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrfToken);
                    timeoutCts.CancelAfter(JoinTimeoutMs);
                    responseTask = _joinClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                    if (testsServer)
                    {
                        _joinSent.Enqueue(now);
                        _nextJoinRequestMs = now + JoinRequestSpacingMs;
                    }
                    break;
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(waitMs), token).ConfigureAwait(false);
        }

        HttpResponseMessage response = await responseTask.ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized || (int)response.StatusCode >= 500)
            Interlocked.Increment(ref _joinFailuresInARow);
        else
            Volatile.Write(ref _joinFailuresInARow, 0);
        if (response.StatusCode != HttpStatusCode.TooManyRequests)
            NoteJoinRate(response.Headers, testsServer);
        else if (testsServer)
            NoteJoinRateLimited(response.Headers.RetryAfter);
        return response;
    }

    private static long NextJoinRequestMs(long now)
    {
        while (_joinSent.TryPeek(out long oldest) && now - oldest >= JoinBurstWindowMs)
            _joinSent.Dequeue();
        if (!_joinBurstAllowed || now < _joinBurstBlockedUntilMs)
            return Math.Max(_nextJoinRequestMs, _joinQuotaResetMs);
        return _joinSent.Count < JoinBurst ? _joinQuotaResetMs : Math.Max(_joinSent.Peek() + JoinBurstWindowMs, _joinQuotaResetMs);
    }

    private static void NoteJoinRate(HttpResponseHeaders headers, bool testsServer)
    {
        if (!headers.TryGetValues("x-ratelimit-limit", out IEnumerable<string>? limits))
            return;
        MatchCollection rules = JoinRatePattern.Matches(string.Join(',', limits));
        bool burst =
            rules.Count > 0
            && rules.All(static rule =>
                long.TryParse(rule.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long requests)
                && long.TryParse(rule.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
                && requests > JoinBurst * seconds
            );
        bool used =
            testsServer
            && ReadHeaderNumber(headers, "x-ratelimit-remaining") == 0
            && ReadHeaderNumber(headers, "x-ratelimit-reset") is > 0 and <= MaxJoinQuotaResetSeconds;
        lock (_joinBackoffGate)
        {
            _joinBurstAllowed = burst;
            if (used)
                _joinQuotaResetMs = Environment.TickCount64 + (long)ReadHeaderNumber(headers, "x-ratelimit-reset")! * 1000;
        }
    }

    private static int? ReadHeaderNumber(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out IEnumerable<string>? values)
        && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number
            : null;

    [GeneratedRegex(@"(\d+);w=(\d+)")]
    private static partial Regex JoinRatePattern { get; }

    private static void NoteJoinRateLimited(RetryConditionHeaderValue? retryAfter)
    {
        lock (_joinBackoffGate)
        {
            long now = Environment.TickCount64;
            if (now >= _joinBackoffUntilMs)
                _joinRateLimitStreak = now - _joinBackoffUntilMs < JoinBackoffResetMs ? Math.Min(_joinRateLimitStreak + 1, 4) : 1;
            TimeSpan retryDelay = retryAfter?.Delta
                ?? (retryAfter?.Date is DateTimeOffset retryDate ? retryDate - DateTimeOffset.UtcNow : TimeSpan.Zero);
            long delayMs = Math.Max(1500L << (_joinRateLimitStreak - 1), (long)Math.Ceiling(retryDelay.TotalMilliseconds));
            Volatile.Write(ref _joinBackoffUntilMs, Math.Max(_joinBackoffUntilMs, now + delayMs));
            _joinBurstBlockedUntilMs = now + JoinBurstBlockMs;
            Interlocked.Increment(ref _joinRateLimitVersion);
        }
    }

    private static async Task<(string Ip, int Port)?> ResolveServerAsync(
        long placeId, string jobId, string cookie, int rateLimitVersion, CancellationToken token
    )
    {
        if (KnownServers.TryGet(placeId, jobId, out string ip, out int port))
            return (ip, port);
        bool primaryV2 = UseV2();
        ResolveAttempt result = await AttemptResolveAsync(primaryV2, placeId, jobId, cookie, rateLimitVersion, token).ConfigureAwait(false);
        if (!result.HasValue && result.AllowAlternate && (primaryV2 || !Volatile.Read(ref _joinV2Missing)))
            result = await AttemptResolveAsync(!primaryV2, placeId, jobId, cookie, rateLimitVersion, token).ConfigureAwait(false);
        if (!result.HasValue)
            return null;
        KnownServers.Remember(placeId, jobId, result.Ip, result.Port);
        ServerFetchStore.RecordSighting(result.Ip);
        return (result.Ip, result.Port);
    }

    public static async Task<(string Ip, int Port)?> ResolveJobServerAsync(long placeId, string? jobId, CancellationToken token = default)
    {
        if (placeId <= 0 || string.IsNullOrWhiteSpace(jobId))
            return null;
        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (string.IsNullOrEmpty(cookie))
            return null;
        try
        {
            int rateLimitVersion = Volatile.Read(ref _joinRateLimitVersion);
            await PrimeCsrfAsync(placeId, cookie, rateLimitVersion, token).ConfigureAwait(false);
            return await ResolveServerAsync(placeId, jobId, cookie, rateLimitVersion, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Current server resolution failed: " + ex.Message);
            return null;
        }
    }

    private readonly struct ResolveAttempt
    {
        public string Ip { get; }
        public int Port { get; }
        public bool HasValue { get; }
        public bool AllowAlternate { get; }

        public ResolveAttempt(string ip, int port, bool hasValue, bool allowAlternate)
        {
            Ip = ip;
            Port = port;
            HasValue = hasValue;
            AllowAlternate = allowAlternate;
        }
    }

    private static long _lastProbeFailureLogTicks;
    private static readonly string[] separator = new[] { "\r\n\r\n", "\n\n" };

    private static void LogProbeFailure(HttpStatusCode status)
    {
        long now = DateTime.UtcNow.Ticks;
        long last = Interlocked.Read(ref _lastProbeFailureLogTicks);
        if (now - last < TimeSpan.TicksPerSecond * 5)
            return;
        if (Interlocked.CompareExchange(ref _lastProbeFailureLogTicks, now, last) != last)
            return;
        string hint = status switch
        {
            HttpStatusCode.Unauthorized => "your Roblox sign in is missing or expired, sign in again through Settings",
            HttpStatusCode.Forbidden => "Roblox rejected the request token",
            HttpStatusCode.TooManyRequests => "Roblox is rate limiting the probes",
            HttpStatusCode.NotFound => "the server has shut down or no longer exists",
            _ => "Roblox refused the probe",
        };
        App.Logger.WriteWarning(LOG_IDENT, "Server probe returned HTTP " + (int)status + ", " + hint);
    }

    // A server's start time if a probe already saw it, without asking Roblox again
    public static DateTimeOffset? KnownServerStart(string? jobId) =>
        !string.IsNullOrEmpty(jobId) && _knownServerStarts.TryGetValue(jobId, out DateTimeOffset started) ? started : null;

    public static async Task<ServerStartLookup> GetServerStartAsync(long placeId, string? jobId, CancellationToken token = default)
    {
        if (placeId <= 0 || string.IsNullOrWhiteSpace(jobId))
            return new ServerStartLookup(ServerStartStatus.Unavailable, default);
        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (_knownServerStarts.TryGetValue(jobId, out DateTimeOffset known))
            return new ServerStartLookup(ServerStartStatus.Found, known);
        if (string.Equals(Volatile.Read(ref _refusedStartJobId), jobId, StringComparison.OrdinalIgnoreCase))
            return new ServerStartLookup(ServerStartStatus.Refused, default);
        if (string.IsNullOrEmpty(cookie))
            return new ServerStartLookup(ServerStartStatus.NotSignedIn, default);
        try
        {
            int rateLimitVersion = Volatile.Read(ref _joinRateLimitVersion);
            await PrimeCsrfAsync(placeId, cookie, rateLimitVersion, token).ConfigureAwait(false);
            ServerStartLookup first = Volatile.Read(ref _uptimeV2Missing)
                ? new ServerStartLookup(ServerStartStatus.Unavailable, default)
                : await AttemptServerStartAsync(true, placeId, jobId, cookie, rateLimitVersion, token).ConfigureAwait(false);
            if (first.Status is ServerStartStatus.Found or ServerStartStatus.Full)
                return first;
            ServerStartLookup second = await AttemptServerStartAsync(false, placeId, jobId, cookie, rateLimitVersion, token).ConfigureAwait(false);
            if (second.Status == ServerStartStatus.Found)
                return second;
            return first.Status == ServerStartStatus.Unavailable ? second : first;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Server uptime lookup failed: " + ex.Message);
            return new ServerStartLookup(ServerStartStatus.Unavailable, default);
        }
    }

    public static async Task<ServerCheck> CheckServerAsync(long placeId, string? jobId, CancellationToken token = default)
    {
        const string CHECK_IDENT = LOG_IDENT + "::CheckServerAsync";
        const int StatusEnded = 5;
        const int StatusFull = 6;
        if (placeId <= 0 || string.IsNullOrWhiteSpace(jobId))
            return ServerCheck.Unknown;
        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (string.IsNullOrEmpty(cookie))
            return ServerCheck.NotSignedIn;
        try
        {
            int rateLimitVersion = Volatile.Read(ref _joinRateLimitVersion);
            await PrimeCsrfAsync(placeId, cookie, rateLimitVersion, token).ConfigureAwait(false);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using HttpRequestMessage request = BuildJoinRequest(false, placeId, jobId, cookie);
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                using HttpResponseMessage? response = await SendJoinRequestAsync(request, rateLimitVersion, timeout).ConfigureAwait(false);
                if (response == null)
                    return ServerCheck.Unknown;
                if (response.StatusCode == HttpStatusCode.Forbidden && response.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? values))
                {
                    _csrfToken = values.FirstOrDefault();
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    return ServerCheck.NotSignedIn;
                if (!response.IsSuccessStatusCode)
                {
                    LogProbeFailure(response.StatusCode);
                    return ServerCheck.Unknown;
                }
                using JsonDocument? answer = await ReadJoinResponseAsync(response, timeout.Token).ConfigureAwait(false);
                if (answer == null)
                    return ServerCheck.Unknown;
                if (HasJoinScript(answer.RootElement))
                    return ServerCheck.Running;
                return TryGetInt(answer.RootElement, "status") switch
                {
                    StatusEnded => ServerCheck.Ended,
                    StatusFull => ServerCheck.Full,
                    _ => ServerCheck.Unknown,
                };
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(CHECK_IDENT, "The server could not be checked: " + ex.Message);
        }
        return ServerCheck.Unknown;
    }

    private static bool _uptimeV2Missing = true;

    private static string? _refusedStartJobId;

    private static async Task<ServerStartLookup> AttemptServerStartAsync(
        bool useV2,
        long placeId,
        string jobId,
        string cookie,
        int rateLimitVersion,
        CancellationToken token
    )
    {
        const int StatusFull = 6;
        const int StatusRefused = 12;
        string api = useV2 ? "v2" : "v1";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using HttpRequestMessage req = BuildJoinRequest(useV2, placeId, jobId, cookie);
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                using HttpResponseMessage? res = await SendJoinRequestAsync(req, rateLimitVersion, timeoutCts).ConfigureAwait(false);
                if (res == null || res.StatusCode == HttpStatusCode.TooManyRequests)
                    return new ServerStartLookup(ServerStartStatus.Unavailable, default);
                if (res.StatusCode == HttpStatusCode.Forbidden && res.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? values))
                {
                    _csrfToken = values.FirstOrDefault();
                    continue;
                }
                if (res.StatusCode == HttpStatusCode.Unauthorized)
                    return new ServerStartLookup(ServerStartStatus.NotSignedIn, default);
                if (!res.IsSuccessStatusCode)
                {
                    if (useV2 && res.StatusCode == HttpStatusCode.NotFound)
                        Volatile.Write(ref _uptimeV2Missing, true);
                    App.Logger.WriteWarning(LOG_IDENT, $"Server uptime lookup through gamejoin {api} answered {(int)res.StatusCode}");
                    return new ServerStartLookup(ServerStartStatus.Unavailable, default);
                }
                DateTimeOffset? serverDate = res.Headers.Date;
                using JsonDocument? doc = await ReadJoinResponseAsync(res, timeoutCts.Token).ConfigureAwait(false);
                if (doc == null)
                    return new ServerStartLookup(ServerStartStatus.Unavailable, default);
                JsonElement root = doc.RootElement;
                JsonElement? joinScript = TryGetObject(root, "joinScript");
                if (!joinScript.HasValue)
                {
                    int? status = TryGetInt(root, "status");
                    if (status == StatusRefused)
                    {
                        Volatile.Write(ref _refusedStartJobId, jobId);
                        App.Logger.WriteLine(LOG_IDENT, $"Roblox only tells invited players about server {jobId}, its start time comes from the game log");
                        return new ServerStartLookup(ServerStartStatus.Refused, default);
                    }
                    App.Logger.WriteWarning(
                        LOG_IDENT,
                        $"Server uptime lookup through gamejoin {api} had no join data, status {status?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}"
                    );
                    return new ServerStartLookup(status == StatusFull ? ServerStartStatus.Full : ServerStartStatus.Unavailable, default);
                }
                DateTimeOffset? started = ParseServerClaimedTime(joinScript.Value, serverDate);
                if (!started.HasValue)
                {
                    if (IsEmptyClaimedTime(joinScript.Value))
                        return new ServerStartLookup(ServerStartStatus.NotShared, default);
                    App.Logger.WriteWarning(
                        LOG_IDENT,
                        $"Server uptime lookup through gamejoin {api} could not read ServerClaimedTime, value was {DescribeServerClaimedTime(joinScript.Value)}"
                    );
                    return new ServerStartLookup(ServerStartStatus.Unavailable, default);
                }
                RememberServerStart(jobId, started.Value);
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Server {jobId} has been up since {started.Value.UtcDateTime:yyyy'/'MM'/'dd HH:mm:ss} UTC, from gamejoin {api} ServerClaimedTime"
                );
                return new ServerStartLookup(ServerStartStatus.Found, started.Value);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new ServerStartLookup(ServerStartStatus.Unavailable, default);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Server uptime lookup through gamejoin {api} failed: " + ex.Message);
                return new ServerStartLookup(ServerStartStatus.Unavailable, default);
            }
        }
        return new ServerStartLookup(ServerStartStatus.Unavailable, default);
    }

    internal static DateTimeOffset? ParseServerClaimedTime(JsonElement joinScript, DateTimeOffset? serverDate)
    {
        if (joinScript.ValueKind != JsonValueKind.Object || !joinScript.TryGetProperty("ServerClaimedTime", out JsonElement value))
            return null;
        DateTimeOffset? claimed = ReadTimestamp(value);
        if (!claimed.HasValue)
            return null;
        if (serverDate.HasValue)
        {
            TimeSpan skew = DateTimeOffset.UtcNow - serverDate.Value;
            if (skew.Duration() > TimeSpan.FromSeconds(2))
                claimed += skew;
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return claimed.Value > now ? now : claimed.Value;
    }

    private static bool IsEmptyClaimedTime(JsonElement joinScript)
    {
        if (joinScript.ValueKind != JsonValueKind.Object || !joinScript.TryGetProperty("ServerClaimedTime", out JsonElement value))
            return true;
        return value.ValueKind switch
        {
            JsonValueKind.Null => true,
            JsonValueKind.Number => value.GetDouble() == 0,
            JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()) || value.GetString()!.Trim() == "0",
            _ => false,
        };
    }

    private static void RememberServerStart(string jobId, DateTimeOffset started)
    {
        if (string.IsNullOrWhiteSpace(jobId))
            return;
        if (_knownServerStarts.Count >= MaxKnownServerStarts)
            _knownServerStarts.Clear();
        _knownServerStarts[jobId] = started;
    }

    private static void RecordProbeClaimedTime(string jobId, JsonElement root, DateTimeOffset? serverDate)
    {
        JsonElement? joinScript = TryGetObject(root, "joinScript");
        if (!joinScript.HasValue)
            return;
        if (ParseServerClaimedTime(joinScript.Value, serverDate) is { } started)
            RememberServerStart(jobId, started);
    }

    internal static string DescribeServerClaimedTime(JsonElement joinScript)
    {
        if (joinScript.ValueKind != JsonValueKind.Object || !joinScript.TryGetProperty("ServerClaimedTime", out JsonElement value))
            return "missing";
        string raw = value.GetRawText();
        if (raw.Length > 120)
            raw = raw[..120];
        return value.ValueKind + " " + raw;
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                if (value.TryGetInt64(out long whole))
                    return FromEpochNumber(whole);
                return FromEpochNumber(value.GetDouble());
            case JsonValueKind.String:
                return FromTimestampText(value.GetString());
            case JsonValueKind.Object:
                double? seconds = ReadNumberProperty(value, "seconds") ?? ReadNumberProperty(value, "Seconds");
                if (!seconds.HasValue)
                    return null;
                double nanos = ReadNumberProperty(value, "nanos") ?? ReadNumberProperty(value, "Nanos") ?? 0;
                return Plausible(DateTimeOffset.UnixEpoch.AddSeconds(seconds.Value).AddTicks((long)(nanos / 100)));
            default:
                return null;
        }
    }

    private static double? ReadNumberProperty(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            return null;
        if (property.ValueKind == JsonValueKind.Number)
            return property.GetDouble();
        if (
            property.ValueKind == JsonValueKind.String
            && double.TryParse(property.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
        )
            return parsed;
        return null;
    }

    private static DateTimeOffset? FromTimestampText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        text = text.Trim();
        if (text.StartsWith("/Date(", StringComparison.OrdinalIgnoreCase))
        {
            int close = text.IndexOf(')');
            string inner = close > 6 ? text[6..close] : "";
            int zone = inner.IndexOfAny(['+', '-'], 1);
            if (zone > 0)
                inner = inner[..zone];
            return long.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dateMs)
                ? FromEpochNumber(dateMs)
                : null;
        }
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long whole))
            return FromEpochNumber(whole);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return FromEpochNumber(number);
        if (
            DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsedDate
            )
        )
            return Plausible(parsedDate);
        return null;
    }

    private static DateTimeOffset? FromEpochNumber(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw) || double.IsInfinity(raw))
            return null;
        if (raw >= 1e18)
            return FromUnixMilliseconds(raw / 1e6);
        if (raw >= 5e17)
            return Plausible(SafeTicks(raw));
        if (raw >= 1e14)
            return FromUnixMilliseconds(raw / 1e3);
        if (raw >= 1e11)
            return FromUnixMilliseconds(raw);
        return FromUnixMilliseconds(raw * 1e3);
    }

    private static DateTimeOffset? FromEpochNumber(long raw)
    {
        if (raw >= 500000000000000000L && raw < 1000000000000000000L)
            return Plausible(SafeTicks(raw));
        return FromEpochNumber((double)raw);
    }

    private static DateTimeOffset? SafeTicks(double ticks)
    {
        if (ticks <= DateTime.MinValue.Ticks || ticks >= DateTime.MaxValue.Ticks)
            return null;
        return new DateTimeOffset((long)ticks, TimeSpan.Zero);
    }

    private static DateTimeOffset? FromUnixMilliseconds(double ms)
    {
        if (ms <= 0 || ms >= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return null;
        return Plausible(DateTimeOffset.UnixEpoch.AddMilliseconds(ms));
    }

    private static DateTimeOffset? Plausible(DateTimeOffset? value)
    {
        if (!value.HasValue)
            return null;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (value.Value.Year < 2006 || value.Value > now.AddDays(1))
            return null;
        return value;
    }

    private static async Task<ResolveAttempt> AttemptResolveAsync(
        bool useV2,
        long placeId,
        string jobId,
        string cookie,
        int rateLimitVersion,
        CancellationToken token
    )
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using HttpRequestMessage req = BuildJoinRequest(useV2, placeId, jobId, cookie);
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                using HttpResponseMessage? res = await SendJoinRequestAsync(req, rateLimitVersion, timeoutCts).ConfigureAwait(false);
                if (res == null)
                    return new ResolveAttempt("", 0, false, false);

                if (res.StatusCode == HttpStatusCode.Forbidden && res.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? values))
                {
                    _csrfToken = values.FirstOrDefault();
                    continue;
                }
                if (res.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    LogProbeFailure(res.StatusCode);
                    return new ResolveAttempt("", 0, false, false);
                }
                if (!res.IsSuccessStatusCode)
                {
                    LogProbeFailure(res.StatusCode);
                    if (useV2 && res.StatusCode == HttpStatusCode.NotFound)
                        Volatile.Write(ref _joinV2Missing, true);
                    bool alternate =
                        res.StatusCode
                        is HttpStatusCode.BadRequest
                            or HttpStatusCode.NotFound
                            or HttpStatusCode.MethodNotAllowed
                            or HttpStatusCode.RequestTimeout
                            or HttpStatusCode.InternalServerError
                            or HttpStatusCode.BadGateway
                            or HttpStatusCode.ServiceUnavailable
                            or HttpStatusCode.GatewayTimeout;
                    return new ResolveAttempt("", 0, false, alternate);
                }

                DateTimeOffset? probeDate = res.Headers.Date;
                using JsonDocument? doc = await ReadJoinResponseAsync(res, timeoutCts.Token).ConfigureAwait(false);
                if (doc == null || !HasJoinScript(doc.RootElement))
                {
                    int? status = doc != null ? TryGetInt(doc.RootElement, "status") : null;
                    bool allowAlternate = status is not (6 or 10 or 12 or 22);
                    return new ResolveAttempt("", 0, false, allowAlternate);
                }
                RecordProbeClaimedTime(jobId, doc.RootElement, probeDate);
                (string ip, int port) = ParseJoinResponse(doc.RootElement);
                if (string.IsNullOrEmpty(ip) || IsPrivateIp(ip))
                    return new ResolveAttempt("", 0, false, true);
                return new ResolveAttempt(ip, port, true, false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _joinFailuresInARow);
                return new ResolveAttempt("", 0, false, true);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _joinFailuresInARow);
                App.Logger.WriteWarning(LOG_IDENT, "Probe of " + jobId + " failed: " + ex.Message);
                return new ResolveAttempt("", 0, false, true);
            }
        }
        return new ResolveAttempt("", 0, false, false);
    }

    private static async Task<JsonDocument?> ReadJoinResponseAsync(HttpResponseMessage res, CancellationToken token)
    {
        string contentType = res.Content.Headers.ContentType?.MediaType ?? "";
        if (contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
            return await ReadJoinEventStreamAsync(res, token).ConfigureAwait(false);
        if (res.Content.Headers.ContentLength is long length && length > MaxJoinResponseBytes)
            return null;
        using Stream stream = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using MemoryStream buffer = new MemoryStream();
        byte[] chunk = new byte[16384];
        while (true)
        {
            int read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), token).ConfigureAwait(false);
            if (read == 0)
                break;
            if (buffer.Length + read > MaxJoinResponseBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
        string payload = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        if (string.IsNullOrWhiteSpace(payload))
            return null;
        try
        {
            return JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<JsonDocument?> ReadJoinEventStreamAsync(HttpResponseMessage res, CancellationToken token)
    {
        using Stream stream = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using StreamReader reader = new StreamReader(stream, Encoding.UTF8, true, 4096, false);
        StringBuilder block = new StringBuilder();
        int total = 0;
        while (true)
        {
            string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line == null)
                return TryParseJoinEventBlock(block.ToString());
            total += line.Length + 1;
            if (total > MaxJoinResponseBytes)
                return null;
            if (line.Length == 0)
            {
                JsonDocument? parsed = TryParseJoinEventBlock(block.ToString());
                if (parsed != null && HasJoinScript(parsed.RootElement))
                    return parsed;
                parsed?.Dispose();
                block.Clear();
                continue;
            }
            block.AppendLine(line);
        }
    }

    private static JsonDocument? TryParseJoinEventBlock(string block)
    {
        string payload = ExtractServerSentEventJson(block);
        if (string.IsNullOrWhiteSpace(payload))
            return null;
        try
        {
            return JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ExtractServerSentEventJson(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        string firstData = string.Empty;
        foreach (string block in text.Split(separator, StringSplitOptions.None))
        {
            if (string.IsNullOrWhiteSpace(block))
                continue;
            string eventName = "message";
            List<string> dataLines = new List<string>();
            foreach (string rawLine in block.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if (line.Length == 0 || line[0] == ':')
                    continue;
                int sep = line.IndexOf(':');
                string field = sep < 0 ? line : line.Substring(0, sep);
                string val = sep < 0 ? string.Empty : line.Substring(sep + 1).TrimStart(' ');
                if (field == "event")
                    eventName = val;
                else if (field == "data")
                    dataLines.Add(val);
            }
            string data = string.Join("\n", dataLines);
            if (string.IsNullOrWhiteSpace(data))
                continue;
            if (firstData.Length == 0)
                firstData = data;
            if (eventName == "ResponseReady")
                return data;
        }
        return firstData;
    }

    private static bool HasJoinScript(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        if (TryGetObject(root, "joinScript").HasValue)
            return true;
        return TryGetArray(root, "UdmuxEndpoints").HasValue || !string.IsNullOrEmpty(TryGetString(root, "MachineAddress"));
    }

    private static (string Ip, int Port) ParseJoinResponse(JsonElement root)
    {
        string? ip = null;
        int port = 0;
        JsonElement? joinScript = TryGetObject(root, "joinScript");
        JsonElement? endpoints =
            TryGetArray(root, "UdmuxEndpoints") ?? (joinScript.HasValue ? TryGetArray(joinScript.Value, "UdmuxEndpoints") : null);
        if (endpoints.HasValue && endpoints.Value.GetArrayLength() > 0)
        {
            JsonElement first = endpoints.Value[0];
            if (first.ValueKind == JsonValueKind.Object)
            {
                ip = TryGetString(first, "Address");
                int? p = TryGetInt(first, "Port");
                if (p.HasValue && p.Value > 0)
                    port = p.Value;
            }
        }
        if (string.IsNullOrEmpty(ip))
        {
            ip = TryGetString(root, "MachineAddress");
            if (string.IsNullOrEmpty(ip) && joinScript.HasValue)
                ip = TryGetString(joinScript.Value, "MachineAddress");
        }
        if (port == 0)
        {
            int? p = TryGetInt(root, "ServerPort") ?? (joinScript.HasValue ? TryGetInt(joinScript.Value, "ServerPort") : null);
            if (p.HasValue)
                port = p.Value;
        }
        return (ip ?? "", port);
    }

    private static JsonElement? TryGetObject(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Object)
            return v;
        return null;
    }

    private static JsonElement? TryGetArray(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Array)
            return v;
        return null;
    }

    private static string? TryGetString(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    private static int? TryGetInt(JsonElement el, string prop)
    {
        if (
            el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty(prop, out JsonElement v)
            && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out int i)
        )
            return i;
        return null;
    }

    private static double TryGetDouble(JsonElement el, string prop)
    {
        return
            el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty(prop, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double result)
            ? result
            : 0.0;
    }

    public static async Task PrefetchServersAsync(long placeId, CancellationToken token)
    {
        const string LOG_IDENT_PREFETCH = "VoidstrapMatchmaker::PrefetchServers";
        if (placeId <= 0 || token.IsCancellationRequested || ActivityWatcher.ServerListRateLimited)
            return;
        if (Environment.TickCount64 < Interlocked.Read(ref _prefetchPausedUntilTicks))
            return;
        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (string.IsNullOrEmpty(cookie))
            return;
        foreach (KeyValuePair<(long PlaceId, bool PreferEmpty), WarmPage> entry in _warmPages)
        {
            if (DateTime.UtcNow - entry.Value.StartedUtc >= WarmPageLifetime)
                _warmPages.TryRemove(entry);
        }
        bool preferEmpty = App.Settings.Prop.VoidstrapMatchmakerPreferEmpty;
        if (_warmPages.ContainsKey((placeId, preferEmpty)))
            return;
        WarmPage warm = new(ReadServerPageAsync(placeId, cookie, preferEmpty, null, 1, token, prefetch: true), DateTime.UtcNow);
        _warmPages[(placeId, preferEmpty)] = warm;
        try
        {
            await Task.WhenAll(warm.Page, GetUserGeoAsync()).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _warmPages.TryRemove(KeyValuePair.Create((placeId, preferEmpty), warm));
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT_PREFETCH, "The server list could not be prepared early: " + ex.Message);
        }
    }

    internal static async Task<List<MatchmakerCandidate>> PreviewServersAsync(long placeId, CancellationToken token)
    {
        await PrefetchServersAsync(placeId, token).ConfigureAwait(false);
        if (!_warmPages.TryGetValue((placeId, App.Settings.Prop.VoidstrapMatchmakerPreferEmpty), out WarmPage? warm))
            return [];
        ServerListPage? page = await warm.Page.WaitAsync(token).ConfigureAwait(false);
        return page == null ? [] : page.Items.Select(ToUnlocatedCandidate).ToList();
    }

    private static async Task<ServerListPage?> TakeWarmPageAsync(long placeId, bool preferEmpty, CancellationToken token)
    {
        if (!_warmPages.TryRemove((placeId, preferEmpty), out WarmPage? warm) || DateTime.UtcNow - warm.StartedUtc >= WarmPageLifetime)
            return null;
        try
        {
            return await warm.Page.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<List<ServerListItem>> ListPublicServersAsync(
        long placeId,
        string cookie,
        int maxPages,
        bool preferEmpty,
        CancellationToken token,
        Action<List<ServerListItem>>? onPage = null,
        Func<bool>? wantsMore = null
    )
    {
        List<ServerListItem> items = new List<ServerListItem>();
        HashSet<string> seenJobIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? cursor = null;

        for (int page = 0; page < maxPages; page++)
        {
            ServerListPage? result = page == 0 ? await TakeWarmPageAsync(placeId, preferEmpty, token).ConfigureAwait(false) : null;
            result ??= await ReadServerPageAsync(placeId, cookie, preferEmpty, cursor, page + 1, token).ConfigureAwait(false);
            if (result == null)
                break;
            List<ServerListItem> added = result.Items.Where(server => seenJobIds.Add(server.JobId)).ToList();
            items.AddRange(added);
            if (added.Count > 0)
                onPage?.Invoke(added);
            if (string.IsNullOrEmpty(result.NextCursor) || wantsMore?.Invoke() == false)
                break;
            cursor = result.NextCursor;
        }
        return SortServers(items, preferEmpty);
    }

    private static async Task<ServerListPage?> ReadServerPageAsync(
        long placeId,
        string cookie,
        bool preferEmpty,
        string? cursor,
        int pageNumber,
        CancellationToken token,
        bool prefetch = false
    )
    {
        int[] backoffMs = { 0, 750, 2000 };
        bool rateLimited = false;
        TimeSpan? rateLimitDelay = null;
        string sortOrder = preferEmpty ? "Asc" : "Desc";
        string url =
            $"https://games.roblox.com/v1/games/{placeId}/servers/Public?excludeFullGames=true&limit=100&sortOrder={sortOrder}";
        if (!string.IsNullOrEmpty(cursor))
            url += "&cursor=" + Uri.EscapeDataString(cursor);

        for (int attempt = 0; attempt < backoffMs.Length; attempt++)
        {
            if (backoffMs[attempt] > 0)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Server list is not ready, waiting {backoffMs[attempt]}ms");
                await Task.Delay(backoffMs[attempt], token).ConfigureAwait(false);
            }
            try
            {
                using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(cookie))
                    req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
                using HttpResponseMessage res = await _serverListClient
                    .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);

                if (res.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    TimeSpan retryAfter = res.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
                    if (prefetch)
                    {
                        PausePrefetch(retryAfter);
                        return null;
                    }
                    rateLimited = true;
                    rateLimitDelay = res.Headers.RetryAfter?.Delta;
                    if (retryAfter > TimeSpan.Zero && retryAfter <= TimeSpan.FromSeconds(5.0))
                        await Task.Delay(retryAfter, token).ConfigureAwait(false);
                    continue;
                }
                if (!res.IsSuccessStatusCode)
                {
                    App.Logger.WriteWarning(LOG_IDENT, $"Server list page {pageNumber} returned HTTP {(int)res.StatusCode}");
                    return null;
                }

                using JsonDocument doc = JsonDocument.Parse(
                    await Utility.Http.ReadStringBoundedAsync(res.Content, 4 * 1024 * 1024, token).ConfigureAwait(false)
                );
                List<ServerListItem> items = new List<ServerListItem>();
                if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement el in data.EnumerateArray())
                    {
                        string? jobId = TryGetString(el, "id");
                        if (string.IsNullOrEmpty(jobId))
                            continue;
                        int playing = TryGetInt(el, "playing") ?? 0;
                        int maxPlayers = TryGetInt(el, "maxPlayers") ?? 0;
                        int ping = TryGetInt(el, "ping") ?? -1;
                        double fps = TryGetDouble(el, "fps");
                        if (maxPlayers > 0 && playing >= maxPlayers)
                            continue;
                        string[] tokens = [];
                        if (el.TryGetProperty("playerTokens", out JsonElement tokenList) && tokenList.ValueKind == JsonValueKind.Array)
                            tokens = tokenList
                                .EnumerateArray()
                                .Where(t => t.ValueKind == JsonValueKind.String)
                                .Select(t => t.GetString() ?? string.Empty)
                                .Where(t => t.Length > 0)
                                .Take(12)
                                .ToArray();
                        items.Add(
                            new ServerListItem
                            {
                                JobId = jobId,
                                Playing = playing,
                                MaxPlayers = maxPlayers,
                                Ping = ping,
                                FPS = fps,
                                PlayerTokens = tokens,
                            }
                        );
                    }
                }
                ActivityWatcher.NoteServerListAnswered();
                return new ServerListPage(items, TryGetString(doc.RootElement, "nextPageCursor"));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Server list page {pageNumber} threw: {ex.Message}");
            }
        }
        App.Logger.WriteWarning(LOG_IDENT, $"Server list page {pageNumber} could not be read after {backoffMs.Length} tries");
        if (rateLimited)
            ActivityWatcher.NoteServerListRateLimited(rateLimitDelay);
        return null;
    }

    private static void PausePrefetch(TimeSpan retryAfter)
    {
        TimeSpan pause = retryAfter > PrefetchPause ? retryAfter : PrefetchPause;
        long now = Environment.TickCount64;
        if (Interlocked.Exchange(ref _prefetchPausedUntilTicks, now + (long)pause.TotalMilliseconds) <= now)
            App.Logger.WriteWarning(LOG_IDENT, $"Roblox is rate limiting the server list, preparing it early is paused for {(int)pause.TotalSeconds} seconds");
    }

    private static List<ServerListItem> SortServers(List<ServerListItem> items, bool preferEmpty)
    {
        return preferEmpty
            ? items.OrderBy(x => x.Playing).ToList()
            : items
                .OrderByDescending(x =>
                    x.MaxPlayers > 0 ? (double)x.Playing / x.MaxPlayers
                    : x.Playing > 0 ? 0.5
                    : 0.0
                )
                .ThenByDescending(x => x.Playing)
                .ToList();
    }

    internal static bool IsPrivateIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
            return true;
        if (!IPAddress.TryParse(ip, out IPAddress? address))
            return false;
        if (IPAddress.IsLoopback(address))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] v6 = address.GetAddressBytes();
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (v6[0] & 0xFE) == 0xFC;
        }
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return true;
        byte[] b = address.GetAddressBytes();
        if (b[0] == 0 || b[0] == 10 || b[0] == 127)
            return true;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
            return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            return true;
        if (b[0] == 192 && b[1] == 168)
            return true;
        if (b[0] == 169 && b[1] == 254)
            return true;
        if (b[0] >= 224)
            return true;
        return false;
    }
}

public enum ServerStartStatus
{
    Found,
    NotSignedIn,
    Full,
    NotShared,
    Refused,
    Unavailable,
}

public readonly record struct ServerStartLookup(ServerStartStatus Status, DateTimeOffset StartedUtc);

public enum MatchmakerScanStatus
{
    Ok,
    SignedOut,
    NoLocation,
    NoServers,
    Unresolved,
    AllBlocked,
    AllFar,
    RateLimited,
}

public sealed class MatchmakerServerScan
{
    public MatchmakerScanStatus Status { get; init; }

    public IReadOnlyList<MatchmakerCandidate> Servers { get; init; } = Array.Empty<MatchmakerCandidate>();

    public MatchmakerCandidate? Best { get; init; }

    public int Listed { get; init; }
}
