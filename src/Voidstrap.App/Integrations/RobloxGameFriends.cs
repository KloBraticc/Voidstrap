using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

public static class RobloxGameFriends
{
    private const int StartDelayMs = 250;

    private const int ProbedBadges = 2;

    private const int ProbeConcurrency = 24;

    private const int DetailConcurrency = 3;

    private const int BadgesPerRequest = 100;

    private const int MinWaitMs = 500;

    private const int MaxActivity = 40;

    private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan RecentWindow = TimeSpan.FromDays(14);

    private static readonly TimeSpan ActivityWindow = TimeSpan.FromDays(30);

    private static readonly TimeSpan ReportLifetime = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(40);

    private static readonly TimeSpan ProbeLifetime = TimeSpan.FromDays(1);

    private static readonly TimeSpan DetailLifetime = TimeSpan.FromHours(1);

    private static readonly TimeSpan PresenceLifetime = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentDictionary<long, (DateTime At, long UserId, bool Finished, GameFriendsReport Report)> Reports = new();

    private static readonly object ActiveScanLock = new();

    private static CancellationTokenSource? _activeScanCts;

    private static long _activeScanUniverse;

    private static readonly SemaphoreSlim PresenceGate = new(1, 1);

    private static (long UserId, long FetchedAt, List<FriendPresence> Friends)? _presence;

    public static event Action<long, GameFriendsReport>? ReportUpdated;

    public static bool TryGetCurrent(long universeId, out GameFriendsReport? report)
    {
        report = TryGetReport(universeId, out var entry) ? entry.Report : null;
        return report != null;
    }

    public static void Start(long universeId)
    {
        if (universeId <= 0)
            return;
        CancellationTokenSource? previous;
        CancellationTokenSource? current = null;
        lock (ActiveScanLock)
        {
            if (_activeScanUniverse == universeId && _activeScanCts is { IsCancellationRequested: false })
                return;
            previous = _activeScanCts;
            if (!TryGetReport(universeId, out var entry) || !entry.Finished)
                current = new CancellationTokenSource(BuildTimeout);
            _activeScanCts = current;
            _activeScanUniverse = universeId;
        }
        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException) { }
        if (current != null)
            _ = Task.Run(() => RunScanAsync(universeId, current));
    }

    private static bool TryGetReport(long universeId, out (DateTime At, long UserId, bool Finished, GameFriendsReport Report) entry) =>
        Reports.TryGetValue(universeId, out entry)
        && DateTime.UtcNow - entry.At <= ReportLifetime
        && RobloxBadges.TryGetCachedUserId(out long userId)
        && userId == entry.UserId;

    internal static async Task<(GameFriendsStatus Status, IReadOnlyList<GameFriend> Friends)> GetPlayingAsync(long universeId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameFriends::GetPlayingAsync";

        try
        {
            if (string.IsNullOrEmpty(RobloxCookie.Get()))
                return (GameFriendsStatus.NotSignedIn, []);

            long userId = await RobloxBadges.GetSignedInUserIdAsync(token).ConfigureAwait(false);
            if (userId <= 0)
                return (GameFriendsStatus.Unavailable, []);

            HashSet<long>? playing = await LoadPlayingAsync(userId, universeId, token).ConfigureAwait(false);
            if (playing == null)
                return (GameFriendsStatus.Unavailable, []);
            RefreshWhenPlayersChanged(universeId, playing);

            List<ServerFriend> resolved = await RobloxPresence.GetProfilesAsync(playing.ToList(), token).ConfigureAwait(false);
            Dictionary<long, ServerFriend> profiles = resolved.ToDictionary(profile => profile.UserId);

            if (await RobloxBadges.GetSignedInUserIdAsync(token).ConfigureAwait(false) != userId)
                return (GameFriendsStatus.Unavailable, []);

            List<GameFriend> friends = new(playing.Count);
            foreach (long id in playing)
            {
                GameFriend friend = new() { UserId = id, InGame = true };
                ApplyProfile(profiles, id, name => friend.Name = name, url => friend.HeadshotUrl = url);
                friends.Add(friend);
            }
            return (GameFriendsStatus.Ready, friends.OrderBy(friend => friend.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(friend => friend.UserId).ToList());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Friends currently playing could not be loaded: " + ex.Message);
            return (GameFriendsStatus.Unavailable, []);
        }
    }

    private static void RefreshWhenPlayersChanged(long universeId, HashSet<long> playing)
    {
        if (!TryGetReport(universeId, out var entry) || !entry.Finished)
            return;
        if (playing.SetEquals(entry.Report.Recent.Where(static friend => friend.InGame).Select(static friend => friend.UserId)))
            return;
        if (Reports.TryUpdate(universeId, entry with { Finished = false }, entry))
            Start(universeId);
    }

    private static async Task RunScanAsync(long universeId, CancellationTokenSource cancellation)
    {
        const string LOG_IDENT = "RobloxGameFriends::RunScanAsync";

        CancellationToken token = cancellation.Token;
        Scan scan = new() { UniverseId = universeId };
        try
        {
            await BuildAsync(scan, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (IsActive(cancellation))
            {
                App.Logger.WriteWarning(LOG_IDENT, "Friends who play took too long to check for universe " + universeId);
                PublishFinal(scan, scan.HasFriends ? GameFriendsStatus.Ready : GameFriendsStatus.Unavailable, false);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Friends who play could not be loaded for universe " + universeId + ": " + ex.Message);
            if (IsActive(cancellation))
                PublishFinal(scan, scan.HasFriends ? GameFriendsStatus.Ready : GameFriendsStatus.Unavailable, false);
        }
        finally
        {
            if (scan.Changed)
                GameFriendsStore.Save();
            lock (ActiveScanLock)
            {
                if (ReferenceEquals(_activeScanCts, cancellation))
                    _activeScanCts = null;
            }
            cancellation.Dispose();
        }
    }

    private static bool IsActive(CancellationTokenSource cancellation)
    {
        lock (ActiveScanLock)
            return ReferenceEquals(_activeScanCts, cancellation);
    }

    private static async Task BuildAsync(Scan scan, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameFriends::BuildAsync";

        long userId = await RobloxBadges.GetSignedInUserIdAsync(token).ConfigureAwait(false);
        if (userId <= 0)
        {
            PublishFinal(scan, GameFriendsStatus.NotSignedIn);
            return;
        }
        scan.UserId = userId;
        scan.Friends = GameFriendsStore.Open(userId, scan.UniverseId);
        scan.Saved = scan.Friends.Values.Any(static friend => friend.Detailed);
        bool refreshing = TryGetReport(scan.UniverseId, out var shown) && shown.Report.Complete;
        if (!refreshing)
            await PublishAsync(scan, token).ConfigureAwait(false);

        Task settled = Task.Delay(StartDelayMs, token);
        Task<IReadOnlyList<RobloxBadges.Badge>?> badgesTask = LoadBadgesAsync(scan.UniverseId, token);
        List<long>? friendIds = await RobloxPresence.GetFriendIdsAsync(userId, token).ConfigureAwait(false);
        if (friendIds == null)
        {
            await badgesTask.ConfigureAwait(false);
            PublishFinal(scan, scan.HasFriends ? GameFriendsStatus.Ready : GameFriendsStatus.Unavailable);
            return;
        }
        HashSet<long> known = [.. friendIds];
        foreach (long id in scan.Friends.Keys.Where(id => !known.Contains(id)).ToList())
            scan.Friends.TryRemove(id, out _);

        scan.LastOnline = RobloxFriends.GetLastOnline(friendIds);
        scan.Playing = await LoadPlayingAsync(userId, scan.UniverseId, token).ConfigureAwait(false) ?? [];
        scan.Visits = FriendVisitStore.Get(scan.UniverseId).Where(visit => known.Contains(visit.UserId)).ToList();
        if (!refreshing)
            await PublishAsync(scan, token).ConfigureAwait(false);

        IReadOnlyList<RobloxBadges.Badge>? badges = await badgesTask.ConfigureAwait(false);
        if (badges == null)
        {
            await EnrichAsync(scan, token).ConfigureAwait(false);
            PublishFinal(scan, scan.HasFriends ? GameFriendsStatus.Ready : GameFriendsStatus.Unavailable);
            return;
        }
        scan.Badges = badges.OrderByDescending(static badge => badge.AwardedCount).ToList();
        scan.BadgesKnown = true;
        UpdateProgress(scan, friendIds);
        await PublishAsync(scan, token).ConfigureAwait(false);
        await settled.ConfigureAwait(false);
        if (scan.Badges.Count > 0)
            await CheckFriendsAsync(scan, friendIds, token).ConfigureAwait(false);

        await EnrichAsync(scan, token).ConfigureAwait(false);
        bool offline = scan.Failed.Count > 0 && scan.Failed.Count >= friendIds.Count && !scan.HasFriends;
        PublishFinal(scan, offline ? GameFriendsStatus.Unavailable : GameFriendsStatus.Ready);
        if (scan.Badges.Count == 0)
        {
            App.Logger.WriteLine(LOG_IDENT, $"Universe {scan.UniverseId} has no badges, only friends seen in the game can be shown");
            return;
        }
        App.Logger.WriteLine(
            LOG_IDENT,
            $"Checked {friendIds.Count - scan.Failed.Count} of {friendIds.Count} friends for universe {scan.UniverseId}, {scan.Friends.Values.Count(static friend => friend.Awarded.Count > 0)} have played"
        );
    }

    private static async Task CheckFriendsAsync(Scan scan, List<long> friendIds, CancellationToken token)
    {
        int target = ProbeTarget(scan);
        int badgesRead = Math.Min(scan.Badges.Count, (RobloxBadges.AwardedBudget.Limit - RobloxBadges.OwnAwardedReserve) * BadgesPerRequest);
        IReadOnlyList<RobloxBadges.Badge> detailBadges = scan.Badges.Take(badgesRead).ToList();
        int cost = (badgesRead + BadgesPerRequest - 1) / BadgesPerRequest;
        while (true)
        {
            List<long> probes = PendingProbes(scan, friendIds, target);
            int probed = await RunAsync(scan, ProbeAsync(scan, probes, token), token).ConfigureAwait(false);
            List<long> details = PendingDetails(scan);
            int detailed = await RunAsync(scan, DetailAsync(scan, details, detailBadges, cost, token), token).ConfigureAwait(false);

            probes = PendingProbes(scan, friendIds, target);
            details = PendingDetails(scan);
            if (probes.Count == 0 && details.Count == 0)
                return;
            UpdateProgress(scan, friendIds);
            if (probed + detailed > 0)
            {
                await PublishAsync(scan, token).ConfigureAwait(false);
                continue;
            }
            scan.Waiting = true;
            await PublishAsync(scan, token).ConfigureAwait(false);
            int wait = int.MaxValue;
            if (probes.Count > 0)
            {
                bool allHidden = probes.All(scan.HiddenInventories.ContainsKey);
                wait = BadgeProbe.Routes.Where(route => route.ReadsPrivateInventories || !allHidden).Min(static route => route.Budget.WaitMs(1));
            }
            if (details.Count > 0)
                wait = Math.Min(wait, RobloxBadges.AwardedBudget.WaitMs(cost + RobloxBadges.OwnAwardedReserve));
            await Task.Delay(Math.Max(wait, MinWaitMs), token).ConfigureAwait(false);
        }
    }

    private static int ProbeTarget(Scan scan) => Math.Min(ProbedBadges, scan.Badges.Count);

    private static void UpdateProgress(Scan scan, List<long> friendIds)
    {
        bool noBadges = scan.Badges.Count == 0;
        scan.ProbesDone = noBadges || PendingProbes(scan, friendIds, ProbeTarget(scan)).All(id => scan.Friends.GetValueOrDefault(id) is { Probed: > 0 });
        scan.DetailsDone = noBadges || PendingDetails(scan).All(id => scan.Friends.GetValueOrDefault(id) is { Detailed: true });
    }

    private static List<long> PendingProbes(Scan scan, List<long> friendIds, int target)
    {
        DateTime now = DateTime.UtcNow;
        return friendIds
            .Where(id => !scan.Playing.Contains(id) && !scan.Failed.ContainsKey(id))
            .Select(id => (Id: id, Friend: scan.Friends.GetValueOrDefault(id)))
            .Where(entry => entry.Friend == null || (entry.Friend.Awarded.Count == 0 && ProbedOf(entry.Friend, now) < target))
            .OrderBy(entry => ProbedOf(entry.Friend, now))
            .ThenByDescending(entry => scan.LastOnline.GetValueOrDefault(entry.Id))
            .Select(static entry => entry.Id)
            .ToList();
    }

    private static int ProbedOf(GameFriendRecord? friend, DateTime now) =>
        friend == null || now - friend.ProbedAt > ProbeLifetime ? 0 : friend.Probed;

    private static List<long> PendingDetails(Scan scan)
    {
        DateTime now = DateTime.UtcNow;
        HashSet<long> seen = scan.Visits.Select(static visit => visit.UserId).ToHashSet();
        return scan
            .Friends.Where(pair => pair.Value.Awarded.Count > 0)
            .Select(static pair => pair.Key)
            .Union(scan.Playing)
            .Union(seen)
            .Where(id => !scan.Failed.ContainsKey(id))
            .Select(id => (Id: id, Friend: scan.Friends.GetValueOrDefault(id)))
            .Where(entry => entry.Friend == null || now - entry.Friend.DetailedAt > DetailLifetime)
            .OrderByDescending(entry => scan.Playing.Contains(entry.Id))
            .ThenBy(static entry => entry.Friend?.Detailed == true)
            .ThenByDescending(entry => seen.Contains(entry.Id))
            .ThenByDescending(entry => scan.LastOnline.GetValueOrDefault(entry.Id))
            .ThenByDescending(static entry => LastKnown(entry.Friend))
            .Select(static entry => entry.Id)
            .ToList();
    }

    private static DateTime LastKnown(GameFriendRecord? friend)
    {
        DateTime last = friend is { Awarded.Count: > 0 } ? friend.Awarded.Values.Max() : DateTime.MinValue;
        return last == DateTime.MinValue ? DateTime.MaxValue : last;
    }

    private static async Task<int> ProbeAsync(Scan scan, List<long> pending, CancellationToken token)
    {
        List<(BadgeProbe Route, long Id)> batch = [];
        List<long> remaining = pending.OrderByDescending(scan.HiddenInventories.ContainsKey).ToList();
        foreach (BadgeProbe route in BadgeProbe.Routes)
        {
            List<long> allowed = remaining.Where(id => route.ReadsPrivateInventories || !scan.HiddenInventories.ContainsKey(id)).ToList();
            List<long> taken = allowed.Take(route.Budget.Take(allowed.Count)).ToList();
            batch.AddRange(taken.Select(id => (route, id)));
            remaining.RemoveAll(taken.Contains);
        }
        await Parallel
            .ForEachAsync(
                batch,
                new ParallelOptions { MaxDegreeOfParallelism = ProbeConcurrency, CancellationToken = token },
                async (item, stop) =>
                {
                    GameFriendRecord friend = scan.Friends.GetValueOrDefault(item.Id) ?? new GameFriendRecord();
                    int index = ProbedOf(friend, DateTime.UtcNow);
                    long badgeId = scan.Badges[index].Id;
                    BadgeProbeResult result;
                    DateTime when;
                    try
                    {
                        (result, when) = await item.Route.CheckAsync(item.Id, badgeId, stop).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        MarkFailed(scan, item.Id, ex);
                        return;
                    }
                    if (result == BadgeProbeResult.RateLimited)
                        return;
                    if (result == BadgeProbeResult.Hidden)
                    {
                        scan.HiddenInventories[item.Id] = true;
                        return;
                    }
                    bool owned = result == BadgeProbeResult.Owned;
                    scan.Friends[item.Id] = friend with
                    {
                        Probed = index + 1,
                        ProbedAt = DateTime.UtcNow,
                        Awarded = owned ? new Dictionary<long, DateTime> { [badgeId] = when } : friend.Awarded,
                    };
                    scan.Changed = true;
                    if (owned)
                        scan.Unpublished = true;
                }
            )
            .ConfigureAwait(false);
        return batch.Count;
    }

    private static async Task<int> DetailAsync(
        Scan scan,
        List<long> pending,
        IReadOnlyList<RobloxBadges.Badge> badges,
        int cost,
        CancellationToken token
    )
    {
        if (pending.Count == 0)
            return 0;
        await RobloxBadges.WaitForOwnProgressAsync(token).ConfigureAwait(false);
        RateBudget budget = RobloxBadges.AwardedBudget;
        int count = budget.Take(pending.Count * cost, RobloxBadges.OwnAwardedReserve, cost) / cost;
        if (count == 0)
            return 0;
        RobloxBadges.BeginFriendScan();
        try
        {
            await Parallel
                .ForEachAsync(
                    pending.Take(count),
                    new ParallelOptions { MaxDegreeOfParallelism = DetailConcurrency, CancellationToken = token },
                    async (id, stop) => await DetailFriendAsync(scan, id, badges, stop).ConfigureAwait(false)
                )
                .ConfigureAwait(false);
        }
        finally
        {
            RobloxBadges.EndFriendScan();
        }
        return count;
    }

    private static async Task DetailFriendAsync(Scan scan, long id, IReadOnlyList<RobloxBadges.Badge> badges, CancellationToken token)
    {
        try
        {
            IReadOnlyDictionary<long, DateTime>? awarded = await RobloxBadges
                .GetAwardedForUserAsync(id, scan.UniverseId, badges, true, token)
                .ConfigureAwait(false);
            GameFriendRecord friend = scan.Friends.GetValueOrDefault(id) ?? new GameFriendRecord();
            scan.Friends[id] = friend with { DetailedAt = DateTime.UtcNow, Awarded = awarded is { Count: > 0 } ? awarded : friend.Awarded };
            scan.Changed = true;
            scan.Unpublished = true;
        }
        catch (RobloxBadges.RateLimitedException)
        {
            RobloxBadges.AwardedBudget.Drain();
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            MarkFailed(scan, id, ex);
        }
    }

    private static void MarkFailed(Scan scan, long id, Exception ex)
    {
        const string LOG_IDENT = "RobloxGameFriends::MarkFailed";

        scan.Failed[id] = true;
        if (Interlocked.Exchange(ref scan.FailureLogged, 1) == 0)
            App.Logger.WriteWarning(LOG_IDENT, "Badges of a friend could not be checked: " + ex.Message);
    }

    private static async Task<int> RunAsync(Scan scan, Task<int> work, CancellationToken token)
    {
        try
        {
            while (!work.IsCompleted && !token.IsCancellationRequested)
            {
                await Task.WhenAny(work, Task.Delay(PublishInterval, token)).ConfigureAwait(false);
                if (!work.IsCompleted && !token.IsCancellationRequested && scan.Unpublished)
                    await PublishAsync(scan, token).ConfigureAwait(false);
            }
        }
        finally
        {
            await work.ConfigureAwait(false);
        }
        return await work.ConfigureAwait(false);
    }

    private static async Task PublishAsync(Scan scan, CancellationToken token)
    {
        scan.Unpublished = false;
        await EnrichAsync(scan, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Publish(scan, Compose(scan), false);
    }

    private static void PublishFinal(Scan scan, GameFriendsStatus status, bool finished = true)
    {
        scan.ProbesDone = true;
        scan.DetailsDone = true;
        Publish(
            scan,
            status == GameFriendsStatus.Ready ? Compose(scan) : new GameFriendsReport { Status = status, Complete = true, ActivityComplete = true },
            finished && status == GameFriendsStatus.Ready && scan.Failed.IsEmpty && scan.BadgesKnown
        );
    }

    private static void Publish(Scan scan, GameFriendsReport report, bool finished)
    {
        Reports[scan.UniverseId] = (DateTime.UtcNow, scan.UserId, finished, report);
        ReportUpdated?.Invoke(scan.UniverseId, report);
    }

    private static async Task<IReadOnlyList<RobloxBadges.Badge>?> LoadBadgesAsync(long universeId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameFriends::LoadBadgesAsync";

        try
        {
            return await RobloxBadges.GetBadgeListAsync(universeId, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The badge list could not be loaded: " + ex.Message);
            return null;
        }
    }

    private static async Task<HashSet<long>?> LoadPlayingAsync(long userId, long universeId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameFriends::LoadPlayingAsync";

        await PresenceGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_presence is { } cached && cached.UserId == userId && Environment.TickCount64 - cached.FetchedAt < PresenceLifetime.TotalMilliseconds)
                return PlayingIn(cached.Friends, universeId);

            List<FriendPresence>? presences = await RobloxPresence.GetFriendPresencesAsync(userId, token, requireComplete: true).ConfigureAwait(false);
            if (presences == null || await RobloxBadges.GetSignedInUserIdAsync(token).ConfigureAwait(false) != userId)
                return null;

            _presence = (userId, Environment.TickCount64, presences);
            return PlayingIn(presences, universeId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Friend presence could not be loaded: " + ex.Message);
            return null;
        }
        finally
        {
            PresenceGate.Release();
        }
    }

    private static HashSet<long> PlayingIn(List<FriendPresence> presences, long universeId) =>
        presences.Where(presence => presence.InGame && presence.UniverseId == universeId).Select(presence => presence.UserId).ToHashSet();

    private static Task EnrichAsync(Scan scan, CancellationToken token) =>
        Task.WhenAll(EnrichProfilesAsync(scan, token), EnrichIconsAsync(scan, token));

    private static async Task EnrichIconsAsync(Scan scan, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameFriends::EnrichIconsAsync";

        DateTime now = DateTime.UtcNow;
        List<long> missingIcons = scan
            .Friends.Values.SelectMany(static friend => friend.Awarded)
            .Where(pair => pair.Value != DateTime.MinValue && now - pair.Value <= ActivityWindow)
            .Select(pair => pair.Key)
            .Where(id => scan.IconsTried.Add(id))
            .ToList();
        if (missingIcons.Count == 0)
            return;
        try
        {
            IReadOnlyDictionary<long, string> icons = await RobloxBadges.GetIconsAsync(missingIcons, token).ConfigureAwait(false);
            foreach ((long id, string url) in icons)
                scan.Icons[id] = url;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Badge icons could not be loaded: " + ex.Message);
        }
    }

    private static async Task EnrichProfilesAsync(Scan scan, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxGameFriends::EnrichProfilesAsync";

        List<long> missing = scan.Known.Where(id => scan.ProfilesTried.Add(id)).ToList();
        try
        {
            foreach (ServerFriend profile in await RobloxPresence.GetProfilesAsync(missing, token).ConfigureAwait(false))
                scan.Profiles.TryAdd(profile.UserId, profile);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            scan.ProfilesTried.ExceptWith(missing);
            App.Logger.WriteWarning(LOG_IDENT, "Names of friends could not be loaded: " + ex.Message);
        }
    }

    private static GameFriendsReport Compose(Scan scan)
    {
        DateTime now = DateTime.UtcNow;
        Dictionary<long, string> badgeNames = new();
        foreach (RobloxBadges.Badge badge in scan.Badges)
            badgeNames[badge.Id] = badge.Name;

        Dictionary<long, DateTime> lastSeen = scan
            .Visits.GroupBy(static visit => visit.UserId)
            .ToDictionary(static group => group.Key, static group => group.Max(static visit => visit.LastSeenUtc));

        List<GameFriend> friends = scan
            .Known.Select(id =>
            {
                GameFriendRecord? record = scan.Friends.GetValueOrDefault(id);
                DateTime awarded = record is { Awarded.Count: > 0 } ? record.Awarded.Values.Max() : DateTime.MinValue;
                DateTime seen = lastSeen.GetValueOrDefault(id);
                GameFriend friend = new()
                {
                    UserId = id,
                    InGame = scan.Playing.Contains(id),
                    Earned = record is { Detailed: true } && badgeNames.Count > 0 ? record.Awarded.Count : 0,
                    Total = badgeNames.Count,
                    LastPlayedUtc = seen > awarded ? seen : awarded,
                };
                ApplyProfile(scan.Profiles, id, name => friend.Name = name, url => friend.HeadshotUrl = url);
                return friend;
            })
            .ToList();

        List<GameFriendActivity> activity = new();
        HashSet<(long UserId, DateTime Day)> firstPlays = [];
        foreach ((long friendId, GameFriendRecord record) in scan.Friends)
        {
            DateTime first = DateTime.MaxValue;
            foreach ((long badgeId, DateTime when) in record.Awarded)
            {
                if (when == DateTime.MinValue)
                    continue;
                if (when < first)
                    first = when;
                if (now - when > ActivityWindow || !badgeNames.TryGetValue(badgeId, out string? badgeName))
                    continue;
                activity.Add(
                    new GameFriendActivity
                    {
                        UserId = friendId,
                        WhenUtc = when,
                        BadgeId = badgeId,
                        BadgeName = badgeName,
                        BadgeIconUrl = scan.Icons.GetValueOrDefault(badgeId, ""),
                    }
                );
            }
            if (record.Detailed && first != DateTime.MaxValue && now - first <= ActivityWindow)
            {
                activity.Add(new GameFriendActivity { UserId = friendId, WhenUtc = first.AddTicks(-1), FirstPlay = true });
                firstPlays.Add((friendId, first.ToLocalTime().Date));
            }
        }
        activity.AddRange(
            scan.Visits.GroupBy(static visit => (visit.UserId, Day: visit.StartedUtc.ToLocalTime().Date))
                .Where(group => !firstPlays.Contains(group.Key))
                .Select(static group => new GameFriendActivity
                {
                    UserId = group.Key.UserId,
                    WhenUtc = group.Max(static visit => visit.StartedUtc),
                    Visit = true,
                })
        );
        activity = activity.OrderByDescending(entry => entry.WhenUtc).Take(MaxActivity).ToList();
        foreach (GameFriendActivity entry in activity)
            ApplyProfile(scan.Profiles, entry.UserId, name => entry.Name = name, url => entry.HeadshotUrl = url);

        List<GameFriend> recent = friends
            .Where(friend => friend.InGame || now - friend.LastPlayedUtc <= RecentWindow)
            .OrderByDescending(friend => friend.InGame)
            .ThenByDescending(friend => friend.LastPlayedUtc)
            .ToList();
        List<GameFriend> previous = friends.Except(recent).OrderByDescending(friend => friend.LastPlayedUtc).ToList();
        return new GameFriendsReport
        {
            Status = GameFriendsStatus.Ready,
            Complete = scan.ProbesDone || scan.Saved || (scan.Waiting && friends.Count > 0),
            ActivityComplete = (scan.ProbesDone && scan.DetailsDone) || (scan.Waiting && activity.Count > 0),
            Waiting = scan.Waiting,
            Recent = recent,
            Previous = previous,
            Activity = activity,
        };
    }

    private static void ApplyProfile(Dictionary<long, ServerFriend> profiles, long userId, Action<string> setName, Action<string> setHeadshot)
    {
        if (!profiles.TryGetValue(userId, out ServerFriend? profile))
        {
            setName(userId.ToString(CultureInfo.InvariantCulture));
            return;
        }
        setName(profile.Label);
        setHeadshot(profile.HeadshotUrl);
    }

    private sealed class Scan
    {
        public long UniverseId { get; init; }

        public long UserId { get; set; }

        public ConcurrentDictionary<long, GameFriendRecord> Friends { get; set; } = new();

        public HashSet<long> Playing { get; set; } = [];

        public IReadOnlyList<RobloxBadges.Badge> Badges { get; set; } = [];

        public bool BadgesKnown { get; set; }

        public bool Saved { get; set; }

        public ConcurrentDictionary<long, bool> Failed { get; } = new();

        public Dictionary<long, ServerFriend> Profiles { get; } = new();

        public HashSet<long> ProfilesTried { get; } = [];

        public Dictionary<long, string> Icons { get; } = new();

        public HashSet<long> IconsTried { get; } = [];

        public bool ProbesDone { get; set; }

        public bool DetailsDone { get; set; }

        public IReadOnlyList<FriendVisit> Visits { get; set; } = [];

        public IReadOnlyDictionary<long, DateTimeOffset> LastOnline { get; set; } = new Dictionary<long, DateTimeOffset>();

        public ConcurrentDictionary<long, bool> HiddenInventories { get; } = new();

        public bool Waiting { get; set; }

        public volatile bool Changed;

        public int FailureLogged;

        public volatile bool Unpublished;

        public IEnumerable<long> Played => Friends.Where(static pair => pair.Value.Awarded.Count > 0).Select(static pair => pair.Key);

        public IEnumerable<long> Known => Played.Union(Playing).Union(Visits.Select(static visit => visit.UserId));

        public bool HasFriends => Known.Any();
    }
}
