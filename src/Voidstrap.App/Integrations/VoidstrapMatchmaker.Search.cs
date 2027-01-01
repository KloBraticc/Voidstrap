using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Voidstrap.Integrations;

public static partial class VoidstrapMatchmaker
{
    private const double ExtraPingPerSecondWaited = 20.0;

    private const int EnoughReadyServers = 6;

    private const int MaxLearnedPerSession = 40;

    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(40);

    private static readonly TimeSpan PlayerCountWait = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan BestServerPatience = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan RecheckTime = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan SessionLimit = TimeSpan.FromSeconds(9);

    private static readonly TimeSpan LearnSpacing = TimeSpan.FromSeconds(2.5);

    private sealed record SearchGoal(string Preferred, HashSet<string> Blocked, bool PreferEmpty, double FloorMs)
    {
        public bool IsMetBy(MatchmakerCandidate server) =>
            IsUsable(server)
            && (Preferred.Length > 0 ? MatchesPreferredDc(server.Datacenter, Preferred) : server.EstimatedPingMs <= FloorMs + ClosestDatacenterBandMs);

        public bool IsNearlyMetBy(MatchmakerCandidate server, TimeSpan waited) =>
            Preferred.Length == 0
            && waited > BestServerPatience
            && IsUsable(server)
            && server.EstimatedPingMs
                <= FloorMs + ClosestDatacenterBandMs + (waited - BestServerPatience).TotalSeconds * ExtraPingPerSecondWaited;

        private bool IsUsable(MatchmakerCandidate server) =>
            server.LocationVerified
            && !Blocked.Contains(BlockKey(server.Datacenter))
            && HasSafeJoinHeadroom(server)
            && (
                PreferEmpty
                || server.MaxPlayers <= 0
                || server.Playing >= 4
                || server.Playing >= Math.Ceiling(server.MaxPlayers * 0.15)
            );
    }

    private static MatchmakerSearch? _launchSearch;

    internal static MatchmakerSearch? LaunchSearch => Volatile.Read(ref _launchSearch);

    internal static event Action? LaunchSearchChanged;

    internal static void ForgetLaunchSearch() => Volatile.Write(ref _launchSearch, null);

    internal static void ReportLaunchServer(MatchmakerCandidate server)
    {
        if (LaunchSearch is { } search)
            ShowLaunchSearch(search with { Found = server });
    }

    private static void ShowLaunchSearch(MatchmakerSearch search)
    {
        Volatile.Write(ref _launchSearch, search);
        LaunchSearchChanged?.Invoke();
    }

    private sealed class SearchProgress(SearchGoal goal)
    {
        private readonly ConcurrentQueue<MatchmakerCandidate> _found = new();

        private readonly TaskCompletionSource<bool> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> Finished => _finished.Task;

        public List<MatchmakerCandidate> Found => [.. _found];

        public void Add(IEnumerable<MatchmakerCandidate> servers, bool tested)
        {
            bool met = false;
            foreach (MatchmakerCandidate server in servers)
            {
                server.MeetsGoal = goal.IsMetBy(server);
                met |= server.MeetsGoal;
                _found.Enqueue(server);
            }
            if (met)
                _finished.TrySetResult(tested);
        }

        public bool IsGoodEnough(TimeSpan waited) => _found.Any(server => goal.IsNearlyMetBy(server, waited));
    }

    private static async Task<MatchmakerCandidate?> PickBestCoreAsync(
        long placeId,
        IEnumerable<string>? exclude,
        int maxCandidates,
        string? preferredOverride,
        bool launching,
        CancellationToken token
    )
    {
        Stopwatch clock = Stopwatch.StartNew();
        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (string.IsNullOrEmpty(cookie))
        {
            App.Logger.WriteLine(LOG_IDENT, "No Roblox cookie found, sign in to use the matchmaker");
            return null;
        }

        string preferred = (preferredOverride ?? App.Settings.Prop.VoidstrapMatchmakerPreferredDatacenter ?? "").Trim();
        HashSet<string> blocked = GetBlockedDatacenters();
        bool preferEmpty = App.Settings.Prop.VoidstrapMatchmakerPreferEmpty;
        int budget = Math.Clamp(maxCandidates, MinCandidateCount, MaxCandidateCount);
        if (preferred.Length > 0 || blocked.Count > 0)
            budget = Math.Min(FilteredCandidateCeiling, budget * 2);

        if (launching)
            ShowLaunchSearch(new MatchmakerSearch(preferred.Split('|')[0]));

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(launching ? LaunchLimit : SessionLimit);
        SearchProgress? progress = null;
        int rateLimitVersion = Volatile.Read(ref _joinRateLimitVersion);
        ServerQueue queue = new(placeId, exclude, preferEmpty, budget);
        double floorMs = 0.0;
        try
        {
            Task<UserGeo?> locating = Task.Run(() => GetUserGeoAsync(limit.Token), limit.Token);
            Volatile.Write(ref _joinFailuresInARow, 0);
            Task priming = PrimeCsrfAsync(placeId, cookie, rateLimitVersion, limit.Token, launching);
            _ = queue.FillAsync(cookie, launching ? AskRobloxAsync(placeId, cookie, rateLimitVersion, priming, limit.Token) : null, limit.Token);
            ServerFetchStore.EnsureLoaded();
            Task measuring = MeasureLatencyAsync(locating, limit.Token);
            UserGeo? geo = await locating.ConfigureAwait(false);
            if (geo == null)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Cannot match without user location");
                return null;
            }
            await DatacenterLatency.WaitForEnoughResultsAsync(measuring, LatencyWait, limit.Token).ConfigureAwait(false);
            floorMs = ResolveFloorMs(geo);
            SearchGoal goal = new(preferred, blocked, preferEmpty, floorMs);
            queue.IsGoodPlace = ip => DescribeServer(AnyServer, ip, 0, geo, preferEmpty) is { } place && goal.IsMetBy(place);
            progress = new SearchProgress(goal);
            Task probing = ProbeAsync(placeId, queue, budget, cookie, geo, preferEmpty, rateLimitVersion, priming, progress, limit.Token);
            while (!progress.Finished.IsCompleted && !probing.IsCompleted && !(launching && progress.IsGoodEnough(clock.Elapsed)))
            {
                limit.Token.ThrowIfCancellationRequested();
                await Task.WhenAny(progress.Finished, probing, Task.Delay(RecheckTime, limit.Token)).ConfigureAwait(false);
            }
            if (progress.Finished.IsCompleted && await progress.Finished.ConfigureAwait(false))
                await Task.Delay(SettleTime, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        finally
        {
            limit.Cancel();
            _ = Task.Run(
                () =>
                {
                    KnownServers.Save(placeId);
                    return DatacenterLatency.SavePendingAsync();
                },
                CancellationToken.None
            );
        }
        token.ThrowIfCancellationRequested();

        List<MatchmakerCandidate> probed = progress?.Found ?? [];
        App.Logger.WriteLine(
            LOG_IDENT,
            $"Located {probed.Count} of {queue.Listed} listed servers for place {placeId} in {clock.ElapsedMilliseconds}ms, {queue.KnownAtStart} were already known"
        );
        MatchmakerCandidate? winner = SelectWinner(probed, preferred, blocked, preferEmpty);
        if (winner == null)
            return null;

        string players = winner.MaxPlayers > 0 ? $"{winner.Playing}/{winner.MaxPlayers} players" : "player count unknown";
        App.Logger.WriteLine(
            LOG_IDENT,
            $"Winner: {winner.DatacenterName}, {winner.EstimatedPingMs}ms {(winner.LatencyMeasured ? "measured" : "estimated")}, {players}, JobId {winner.JobId}"
        );

        bool winnerIsPreferred = preferred.Length > 0 && MatchesPreferredDc(winner.Datacenter, preferred);
        if (ShouldHandOff(winner.EstimatedPingMs, floorMs, winnerIsPreferred))
        {
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Every server found is far away, the best is about {winner.EstimatedPingMs}ms, handing off to Roblox matchmaking so it can try a fresh nearby server"
            );
            return null;
        }
        return winner;
    }

    private static async Task MeasureLatencyAsync(Task<UserGeo?> locating, CancellationToken token)
    {
        IEnumerable<string> cidrs = DatacenterLatency.KnownCidrs();
        try
        {
            if (await locating.ConfigureAwait(false) is { } geo)
                cidrs = cidrs.OrderBy(cidr => RobloxDatacenterMap.Map(cidr[..^3]) is { } dc ? HaversineKm(geo.Lat, geo.Lon, dc.Lat, dc.Lon) : double.MaxValue);
        }
        catch (OperationCanceledException) { }
        await DatacenterLatency.MeasureAllAsync(cidrs, token).ConfigureAwait(false);
    }

    private static readonly ServerListItem AnyServer = new();

    private sealed class ServerQueue(long placeId, IEnumerable<string>? exclude, bool preferEmpty, int budget)
    {
        private readonly HashSet<string> _skipped = new(exclude ?? [], StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<string, ServerListItem> _listed = new(StringComparer.OrdinalIgnoreCase);

        private readonly TaskCompletionSource _firstPage = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly Channel<(ServerListItem Server, double Order)> _waiting = Channel.CreateUnboundedPrioritized(
            new UnboundedPrioritizedChannelOptions<(ServerListItem Server, double Order)>
            {
                Comparer = Comparer<(ServerListItem Server, double Order)>.Create(static (left, right) => left.Order.CompareTo(right.Order)),
            }
        );

        private readonly Channel<ServerListItem[]> _known = Channel.CreateUnbounded<ServerListItem[]>();

        private volatile Func<string, bool>? _isGoodPlace;

        public Func<string, bool> IsGoodPlace
        {
            set => _isGoodPlace = value;
        }

        public int Listed => _listed.Count;

        public int KnownAtStart { get; private set; }

        public IAsyncEnumerable<(ServerListItem Server, double Order)> TakeUnknownAsync(CancellationToken token) => _waiting.Reader.ReadAllAsync(token);

        public IAsyncEnumerable<ServerListItem[]> TakeKnownAsync(CancellationToken token) => _known.Reader.ReadAllAsync(token);

        public async Task FillAsync(string cookie, Task<ServerListItem?>? askingRoblox, CancellationToken token)
        {
            Task listing = ListPublicServersAsync(placeId, cookie, MaxServerListPages, preferEmpty, token, AddPage, WantsMore);
            try
            {
                if (askingRoblox != null && await askingRoblox.ConfigureAwait(false) is { } pick)
                {
                    await Task.WhenAny(_firstPage.Task, listing, Task.Delay(PlayerCountWait, token)).ConfigureAwait(false);
                    Add([_listed.GetValueOrDefault(pick.JobId, pick)]);
                }
                await listing.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                _known.Writer.TryComplete();
                _waiting.Writer.TryComplete();
            }
        }

        private bool WantsMore() =>
            _listed.Count - KnownAtStart < budget
            || KnownServers.AnyRecent(
                placeId,
                (jobId, ip) => !_listed.ContainsKey(jobId) && !_skipped.Contains(jobId) && _isGoodPlace?.Invoke(ip) != false
            );

        private void AddPage(List<ServerListItem> page)
        {
            foreach (ServerListItem server in page)
                _listed.TryAdd(server.JobId, server);
            _firstPage.TrySetResult();
            KnownServers.MarkSeen(placeId, page.Select(static server => server.JobId));
            KnownAtStart += page.Count(server => KnownServers.TryGet(placeId, server.JobId, out _, out _));
            Add(page);
        }

        private void Add(List<ServerListItem> servers)
        {
            ILookup<bool, ServerListItem> usable = servers
                .Where(server => !_skipped.Contains(server.JobId))
                .ToLookup(server => KnownServers.TryGet(placeId, server.JobId, out _, out _));
            if (usable.Contains(true))
                _known.Writer.TryWrite([.. usable[true]]);
            foreach (ServerListItem server in usable[false])
                _waiting.Writer.TryWrite((server, server.MaxPlayers > 0 ? PopulationPenaltyMs(server.Playing, server.MaxPlayers, preferEmpty) : 0.0));
        }
    }

    private static async Task ProbeAsync(
        long placeId,
        ServerQueue queue,
        int budget,
        string cookie,
        UserGeo geo,
        bool preferEmpty,
        int rateLimitVersion,
        Task priming,
        SearchProgress progress,
        CancellationToken token
    )
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token);

        async Task WorkAsync()
        {
            await foreach ((ServerListItem server, _) in queue.TakeUnknownAsync(stop.Token).ConfigureAwait(false))
            {
                if (progress.Finished.IsCompleted || Interlocked.Decrement(ref budget) < 0)
                    return;
                await priming.WaitAsync(stop.Token).ConfigureAwait(false);
                if (await ResolveServerAsync(placeId, server.JobId, cookie, rateLimitVersion, stop.Token).ConfigureAwait(false) is not { } address)
                {
                    if (JoinProbesPaused(rateLimitVersion) || Volatile.Read(ref _joinFailuresInARow) >= MaxJoinFailuresInARow)
                        stop.Cancel();
                    continue;
                }
                if (DescribeServer(server, address.Ip, address.Port, geo, preferEmpty) is { } candidate)
                    progress.Add([candidate], tested: true);
            }
        }

        async Task AddKnownAsync()
        {
            await foreach (ServerListItem[] servers in queue.TakeKnownAsync(token).ConfigureAwait(false))
                progress.Add(servers.Select(DescribeKnown).OfType<MatchmakerCandidate>(), tested: false);
        }

        MatchmakerCandidate? DescribeKnown(ServerListItem server) =>
            KnownServers.TryGet(placeId, server.JobId, out string ip, out int port) ? DescribeServer(server, ip, port, geo, preferEmpty) : null;

        try
        {
            await Task.WhenAll([AddKnownAsync(), .. Enumerable.Range(0, ProbeConcurrency).Select(_ => Task.Run(WorkAsync, stop.Token))]).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private static MatchmakerCandidate? DescribeServer(ServerListItem server, string ip, int port, UserGeo geo, bool preferEmpty) =>
        RobloxDatacenterMap.Map(ip) is { } datacenter
            ? CreateCandidate(server, ip, port, geo, datacenter, ResolveSavedPing(ip, geo, datacenter), verified: true, preferEmpty)
            : null;

    private static MatchmakerCandidate CreateCandidate(
        ServerListItem server,
        string ip,
        int port,
        UserGeo geo,
        RobloxDatacenter datacenter,
        (int Ms, bool Measured) ping,
        bool verified,
        bool preferEmpty
    )
    {
        string country = NormalizeCountryCode(datacenter.Country);
        if (!string.Equals(country, datacenter.Country, StringComparison.Ordinal))
            datacenter = new RobloxDatacenter
            {
                City = datacenter.City,
                Region = datacenter.Region,
                Country = country,
                Lat = datacenter.Lat,
                Lon = datacenter.Lon,
            };
        return new MatchmakerCandidate
        {
            JobId = server.JobId,
            MachineAddress = ip,
            Port = port,
            Datacenter = datacenter,
            DistanceKm = HaversineKm(geo.Lat, geo.Lon, datacenter.Lat, datacenter.Lon),
            Playing = server.Playing,
            MaxPlayers = server.MaxPlayers,
            Ping = server.Ping,
            EstimatedPingMs = ping.Ms,
            LatencyMeasured = ping.Measured,
            Score = ping.Ms + (server.MaxPlayers > 0 ? PopulationPenaltyMs(server.Playing, server.MaxPlayers, preferEmpty) : 0.0),
            Fps = server.FPS,
            PlayerTokens = server.PlayerTokens,
            LocationVerified = verified,
        };
    }

    private static async Task<List<MatchmakerCandidate>> LocateAllAsync(
        long placeId,
        List<ServerListItem> servers,
        string cookie,
        UserGeo geo,
        bool preferEmpty,
        int rateLimitVersion,
        Action<MatchmakerCandidate>? onResult,
        CancellationToken token
    )
    {
        ConcurrentQueue<ServerListItem> waiting = new(servers);
        ConcurrentQueue<MatchmakerCandidate> found = new();

        async Task WorkAsync()
        {
            while (!token.IsCancellationRequested && waiting.TryDequeue(out ServerListItem? server))
            {
                if (await ResolveServerAsync(placeId, server.JobId, cookie, rateLimitVersion, token).ConfigureAwait(false) is not { } address)
                    continue;
                bool verified = RobloxDatacenterMap.Map(address.Ip) != null;
                if (await LookupUnknownIpAsync(address.Ip, token).ConfigureAwait(false) is not { } datacenter)
                    continue;
                (int Ms, bool Measured) ping = await ResolvePingAsync(address.Ip, geo, datacenter, token).ConfigureAwait(false);
                MatchmakerCandidate candidate = CreateCandidate(server, address.Ip, address.Port, geo, datacenter, ping, verified, preferEmpty);
                found.Enqueue(candidate);
                onResult?.Invoke(candidate);
            }
        }

        try
        {
            await Task.WhenAll(Enumerable.Range(0, Math.Min(ProbeConcurrency, Math.Max(1, servers.Count))).Select(_ => WorkAsync())).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return [.. found];
    }

    private static async Task<ServerListItem?> AskRobloxAsync(
        long placeId,
        string cookie,
        int rateLimitVersion,
        Task priming,
        CancellationToken token
    )
    {
        const string LOG_IDENT = "VoidstrapMatchmaker::AskRobloxAsync";

        try
        {
            await priming.ConfigureAwait(false);
            using HttpRequestMessage request = BuildAnyServerRequest(placeId, cookie);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            using HttpResponseMessage? response = await SendJoinRequestAsync(request, rateLimitVersion, timeout, testsServer: false).ConfigureAwait(false);
            if (response is not { IsSuccessStatusCode: true })
                return null;
            using JsonDocument? answer = await ReadJoinResponseAsync(response, timeout.Token).ConfigureAwait(false);
            if (answer == null || !HasJoinScript(answer.RootElement))
                return null;
            string? jobId = TryGetString(answer.RootElement, "jobId");
            (string ip, int port) = ParseJoinResponse(answer.RootElement);
            KnownServers.Remember(placeId, jobId, ip, port);
            if (string.IsNullOrEmpty(jobId) || !KnownServers.TryGet(placeId, jobId, out _, out _))
                return null;
            App.Logger.WriteLine(LOG_IDENT, $"Roblox would pick a server in {RobloxDatacenterMap.Map(ip)?.City ?? "an unknown place"}");
            return new ServerListItem { JobId = jobId };
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Roblox did not say which server it would pick: " + ex.Message);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public static async Task LearnServersAsync(long placeId, string preferred, CancellationToken token)
    {
        const string LOG_IDENT = "VoidstrapMatchmaker::LearnServersAsync";

        string? cookie = RobloxAuthLauncher.TryGetRobloxSecurityCookie();
        if (string.IsNullOrEmpty(cookie) || await GetUserGeoAsync(token).ConfigureAwait(false) is not { } geo)
            return;
        bool preferEmpty = App.Settings.Prop.VoidstrapMatchmakerPreferEmpty;
        SearchGoal goal = new(preferred, GetBlockedDatacenters(), preferEmpty, ResolveFloorMs(geo));
        int rateLimitVersion = Volatile.Read(ref _joinRateLimitVersion);
        List<ServerListItem> listed = await ListPublicServersAsync(placeId, cookie, 1, preferEmpty, token).ConfigureAwait(false);
        KnownServers.MarkSeen(placeId, listed.Select(static server => server.JobId));

        bool IsReady(ServerListItem server) =>
            KnownServers.TryGet(placeId, server.JobId, out string ip, out int port)
            && DescribeServer(server, ip, port, geo, preferEmpty) is { } candidate
            && goal.IsMetBy(candidate);

        int ready = listed.Count(IsReady);
        int learned = 0;
        try
        {
            await PrimeCsrfAsync(placeId, cookie, rateLimitVersion, token).ConfigureAwait(false);
            foreach (
                ServerListItem server in listed
                    .Where(server => !KnownServers.TryGet(placeId, server.JobId, out _, out _))
                    .OrderBy(server => PopulationPenaltyMs(server.Playing, server.MaxPlayers, preferEmpty))
                    .Take(MaxLearnedPerSession)
            )
            {
                if (ready >= EnoughReadyServers || JoinProbesPaused(rateLimitVersion))
                    break;
                await Task.Delay(LearnSpacing, token).ConfigureAwait(false);
                if (await ResolveServerAsync(placeId, server.JobId, cookie, rateLimitVersion, token).ConfigureAwait(false) == null)
                    continue;
                learned++;
                if (IsReady(server))
                    ready++;
            }
        }
        finally
        {
            KnownServers.Save(placeId);
        }
        App.Logger.WriteLine(LOG_IDENT, $"Learned where {learned} more servers are, {ready} good ones are ready for the next launch");
    }
}
