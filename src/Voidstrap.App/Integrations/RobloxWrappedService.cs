using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal static class RobloxWrappedService
{
    private const int MaxBadgePages = 5;
    private const int MaxSquadConversationPages = 10;
    private const int MaxFriendPages = 5;
    private const int MaxSidekickMessagePages = 10;
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromHours(6);

    private sealed class GameAccumulator
    {
        public long UniverseId { get; set; }
        public long PlaceId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string CreatorName { get; set; } = string.Empty;
        public string IconUrl { get; set; } = string.Empty;
        public string Genre { get; set; } = string.Empty;
        public int Badges2026 { get; set; }
        public double Hours2026 { get; set; }
        public int Sessions2026 { get; set; }
        public int LikePercent { get; set; } = -1;
        public long ActivePlayers { get; set; }
        public long TotalVisits { get; set; }
        public bool IsFavorite { get; set; }
        public bool InContinue { get; set; }
        public int ContinueRank { get; set; } = int.MaxValue;
    }

    private sealed class BadgeFetchSummary
    {
        public int Count2026 { get; init; }
        public bool Capped { get; init; }
        public bool Unavailable { get; init; }
        public string PeakMonth { get; init; } = string.Empty;
        public int PeakMonthCount { get; init; }
        public int DistinctGames { get; init; }
        public WrappedBadge? Rarest { get; init; }
        public Dictionary<long, (int Count, string Name)> PlaceBadgeCounts { get; init; } = new();
    }

    private sealed class FriendsSummary
    {
        public List<WrappedFriend> Squad { get; init; } = new();
        public WrappedFriend? Sidekick { get; init; }
    }

    private sealed class GroupsSummary
    {
        public int Count { get; init; }
        public WrappedGroup? Featured { get; init; }
    }

    private sealed class AvatarSummary
    {
        public string RigType { get; init; } = string.Empty;
        public int EquippedCount { get; init; }
        public int OutfitsCount { get; init; }
    }

    private sealed class ContinueAndFavoriteSummary
    {
        public List<(long UniverseId, long PlaceId, string Name, int Rank)> ContinueGames { get; init; } = new();
        public List<(long UniverseId, long PlaceId, string Name, string Creator, long Visits)> FavoriteGames { get; init; } = new();
    }

    private sealed class Local2026Stats
    {
        public double TotalHours { get; init; }
        public int TotalSessions { get; init; }
        public int BestStreakDays { get; init; }
        public int DaysPlayed { get; init; }
        public Dictionary<long, (double Hours, int Sessions, long PlaceId, string Name)> ByUniverse { get; init; } = new();
    }

    public static async Task<RobloxWrappedData> LoadAsync(string? explicitUserInput, CancellationToken token, bool forceRefresh = false)
    {
        const string LOG_IDENT = "RobloxWrappedService::LoadAsync";
        try
        {
            (long userId, bool isSignedIn, bool isLookup, string? cookie, string? error) = await ResolveTargetUserAsync(explicitUserInput, token)
                .ConfigureAwait(false);
            if (!string.IsNullOrEmpty(error))
                return new RobloxWrappedData { Status = WrappedLoadStatus.Failed, StatusMessage = error };
            if (userId <= 0)
            {
                return new RobloxWrappedData
                {
                    Status = WrappedLoadStatus.NeedsAccount,
                    StatusMessage = string.Format(Strings.Ui_Wrapped_NoAccountMessage, App.WrappedYear),
                };
            }

            if (!forceRefresh)
            {
                RobloxWrappedData? saved = TryLoadSnapshot(userId);
                if (saved != null && saved.IsSignedIn == isSignedIn && saved.IsLookupProfile == isLookup)
                {
                    App.Logger?.WriteLine(LOG_IDENT, $"Loaded saved Roblox Wrapped {App.WrappedYear} snapshot for user {userId}");
                    return saved;
                }
            }

            App.Logger?.WriteLine(LOG_IDENT, $"Loading Roblox Wrapped {App.WrappedYear} for user {userId} (signedIn: {isSignedIn}, lookup: {isLookup})");

            Task<JsonDocument?> userTask = GetJsonAsync($"https://users.roblox.com/v1/users/{userId}", null, token);
            Task<JsonDocument?> friendsCountTask = GetJsonAsync($"https://friends.roblox.com/v1/users/{userId}/friends/count", cookie, token);
            Task<JsonDocument?> followersCountTask = GetJsonAsync($"https://friends.roblox.com/v1/users/{userId}/followers/count", null, token);
            Task<JsonDocument?> followingCountTask = GetJsonAsync($"https://friends.roblox.com/v1/users/{userId}/followings/count", null, token);
            Task<JsonDocument?> premiumTask = isSignedIn
                ? GetJsonAsync($"https://premiumfeatures.roblox.com/v1/users/{userId}/validate-membership", cookie, token)
                : Task.FromResult<JsonDocument?>(null);
            Task<JsonDocument?> avatarFullTask = GetJsonAsync(
                $"https://thumbnails.roblox.com/v1/users/avatar?userIds={userId}&size=420x420&format=Png&isCircular=false",
                null,
                token
            );
            Task<JsonDocument?> headshotTask = GetJsonAsync(
                $"https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds={userId}&size=150x150&format=Png&isCircular=true",
                null,
                token
            );

            Task<BadgeFetchSummary> badgesTask = LoadBadges2026Async(userId, cookie, token);
            Task<ContinueAndFavoriteSummary> discoveryTask = LoadContinueAndFavoritesAsync(userId, cookie, token);
            Task<FriendsSummary> friendsTask = LoadFriendsAndSquadAsync(userId, isSignedIn, cookie, token);
            Task<GroupsSummary> groupsTask = LoadGroupsAsync(userId, cookie, token);
            Task<AvatarSummary> avatarTask = LoadAvatarDetailsAsync(userId, cookie, token);
            Task<(int Count, bool Capped)> purchasesTask = isSignedIn
                ? Load2026PurchaseCountAsync(userId, cookie, token)
                : Task.FromResult((0, false));
            Task<Local2026Stats> localStatsTask = Task.Run(() => ReadLocal2026Stats(userId, isLookup), token);

            try
            {
                await Task.WhenAll(
                    userTask,
                    friendsCountTask,
                    followersCountTask,
                    followingCountTask,
                    premiumTask,
                    avatarFullTask,
                    headshotTask,
                    badgesTask,
                    discoveryTask,
                    friendsTask,
                    groupsTask,
                    avatarTask,
                    purchasesTask,
                    localStatsTask
                ).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "One or more Wrapped sections failed: " + ex.GetBaseException().Message);
            }

            using JsonDocument? userDoc = ResultOrFallback(userTask, (JsonDocument?)null);
            using JsonDocument? friendsCountDoc = ResultOrFallback(friendsCountTask, (JsonDocument?)null);
            using JsonDocument? followersCountDoc = ResultOrFallback(followersCountTask, (JsonDocument?)null);
            using JsonDocument? followingCountDoc = ResultOrFallback(followingCountTask, (JsonDocument?)null);
            using JsonDocument? premiumDoc = ResultOrFallback(premiumTask, (JsonDocument?)null);
            using JsonDocument? avatarFullDoc = ResultOrFallback(avatarFullTask, (JsonDocument?)null);
            using JsonDocument? headshotDoc = ResultOrFallback(headshotTask, (JsonDocument?)null);

            JsonElement? userRoot = userDoc?.RootElement;
            string username = ReadString(userRoot, "name");
            string displayName = ReadString(userRoot, "displayName");
            if (username.Length == 0)
            {
                RobloxChatUser? cached = RobloxChat.GetCachedUser(userId);
                username = cached?.Name ?? userId.ToString(CultureInfo.InvariantCulture);
                if (displayName.Length == 0)
                    displayName = cached?.DisplayName ?? username;
            }
            if (displayName.Length == 0)
                displayName = username;

            DateTimeOffset? created = DateTimeOffset.TryParse(
                ReadString(userRoot, "created"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsedCreated
            )
                ? parsedCreated
                : null;
            int yearsOnRoblox = created.HasValue ? Math.Max(0, App.WrappedYear - created.Value.Year) : 0;
            bool verified =
                userRoot is { ValueKind: JsonValueKind.Object } ur
                && ur.TryGetProperty("hasVerifiedBadge", out JsonElement vb)
                && vb.ValueKind == JsonValueKind.True;
            bool premium = premiumDoc?.RootElement.ValueKind == JsonValueKind.True;

            BadgeFetchSummary badges = ResultOrFallback(badgesTask, new BadgeFetchSummary { Unavailable = true });
            ContinueAndFavoriteSummary discovery = ResultOrFallback(discoveryTask, new ContinueAndFavoriteSummary());
            FriendsSummary friends = ResultOrFallback(friendsTask, new FriendsSummary());
            GroupsSummary groups = ResultOrFallback(groupsTask, new GroupsSummary());
            AvatarSummary avatar = ResultOrFallback(avatarTask, new AvatarSummary());
            (int purchaseCount, bool purchasesCapped) = ResultOrFallback(purchasesTask, (0, false));
            Local2026Stats localStats = ResultOrFallback(localStatsTask, new Local2026Stats());

            List<WrappedExperience> topExperiences = new();
            string topGenre = string.Empty;
            try
            {
                (topExperiences, topGenre) = await BuildTopExperiencesAsync(
                    badges,
                    discovery,
                    localStats,
                    cookie,
                    token
                ).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "Top experiences failed: " + ex.GetBaseException().Message);
            }

            long friendsCount = ReadLong(friendsCountDoc?.RootElement, "count");
            if (friendsCount == 0 && friends.Squad.Count > 0)
                friendsCount = friends.Squad.Count;
            long followersCount = ReadLong(followersCountDoc?.RootElement, "count");
            long followingCount = ReadLong(followingCountDoc?.RootElement, "count");

            (string heroLabel, long heroValue, bool heroPlus, string heroSub, string heroBadge) = BuildHeroStat(
                badges,
                localStats,
                friendsCount,
                followersCount,
                yearsOnRoblox,
                created,
                topExperiences.Count
            );

            RobloxWrappedData result = new RobloxWrappedData
            {
                Status = WrappedLoadStatus.Ready,
                IsSignedIn = isSignedIn,
                IsLookupProfile = isLookup,
                UserId = userId,
                Username = username,
                DisplayName = displayName,
                Bio = ReadString(userRoot, "description"),
                AccountCreated = created,
                YearsOnRoblox = yearsOnRoblox,
                Verified = verified,
                Premium = premium,
                AvatarFullUrl = FirstImageUrl(avatarFullDoc),
                HeadshotUrl = FirstImageUrl(headshotDoc),
                FriendsCount = friendsCount,
                FollowersCount = followersCount,
                FollowingCount = followingCount,
                Badges2026Count = badges.Count2026,
                Badges2026Capped = badges.Capped,
                PeakBadgeMonth2026 = badges.PeakMonth,
                PeakBadgeMonthCount = badges.PeakMonthCount,
                DistinctBadgeGames2026 = badges.DistinctGames,
                BadgesPrivateOrUnavailable = badges.Unavailable,
                RarestBadge2026 = badges.Rarest,
                TopExperiences = topExperiences,
                TopGenre = topGenre,
                TotalHours2026 = localStats.TotalHours,
                TotalSessions2026 = localStats.TotalSessions,
                BestStreakDays2026 = localStats.BestStreakDays,
                DaysPlayed2026 = localStats.DaysPlayed,
                Squad = friends.Squad,
                Sidekick = friends.Sidekick,
                GroupCount = groups.Count,
                FeaturedGroup = groups.Featured,
                AvatarRigType = avatar.RigType,
                EquippedAssetsCount = avatar.EquippedCount,
                SavedOutfitsCount = avatar.OutfitsCount,
                Purchases2026Count = purchaseCount,
                Purchases2026Capped = purchasesCapped,
                HeroStatLabel = heroLabel,
                HeroStatValue = heroValue,
                HeroStatPlus = heroPlus,
                HeroStatSubtitle = heroSub,
                HeroStatBadgeText = heroBadge,
            };

            token.ThrowIfCancellationRequested();
            TrySaveSnapshot(userId, result);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
            return new RobloxWrappedData
            {
                Status = WrappedLoadStatus.Failed,
                StatusMessage = Strings.Ui_Wrapped_LoadFailedMessage,
            };
        }
    }

    private static async Task<(long UserId, bool IsSignedIn, bool IsLookup, string? Cookie, string? Error)> ResolveTargetUserAsync(
        string? explicitUserInput,
        CancellationToken token
    )
    {
        const string LOG_IDENT = "RobloxWrappedService::ResolveTargetUserAsync";
        RobloxChatResult<long> self = await RobloxChat.GetSelfAsync(token).ConfigureAwait(false);
        long signedInId = self.Status == RobloxChatStatus.Ready ? self.Value : 0;
        string? liveCookie = signedInId > 0 ? RobloxCookie.Get() : null;
        if (signedInId <= 0)
        {
            try
            {
                RobloxAccount? liveAccount = await RobloxCookie.GetAccountAsync(token).ConfigureAwait(false);
                if (liveAccount is { UserId: > 0 })
                {
                    signedInId = liveAccount.UserId;
                    liveCookie = RobloxCookie.Get();
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
            }
        }

        string trimmed = (explicitUserInput ?? string.Empty).Trim().TrimStart('@');
        if (trimmed.Length > 0)
        {
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedId) && parsedId > 0)
            {
                using JsonDocument? check = await GetJsonAsync($"https://users.roblox.com/v1/users/{parsedId}", null, token).ConfigureAwait(false);
                if (check == null || ReadLong(check.RootElement, "id") <= 0)
                    return (0, false, true, null, Strings.Ui_Wrapped_UserNotFound);
                bool matchesSelf = signedInId > 0 && parsedId == signedInId;
                return (parsedId, matchesSelf, !matchesSelf, matchesSelf ? liveCookie : null, null);
            }

            long lookedUp = await RobloxFriends.FindUserIdAsync(trimmed, token).ConfigureAwait(false);
            if (lookedUp <= 0)
                return (0, false, true, null, Strings.Ui_Wrapped_UserNotFound);
            bool sameAsSelf = signedInId > 0 && lookedUp == signedInId;
            return (lookedUp, sameAsSelf, !sameAsSelf, sameAsSelf ? liveCookie : null, null);
        }

        if (signedInId > 0)
            return (signedInId, true, false, liveCookie, null);

        try
        {
            List<SavedAccount> accounts = await SavedAccounts.LoadAsync(token).ConfigureAwait(false);
            long currentUserId = SavedAccounts.Current?.UserId ?? 0;
            SavedAccount? best = accounts
                .Where(a => a.UserId > 0)
                .OrderByDescending(a => a.UserId == currentUserId)
                .ThenByDescending(a => a.Pinned)
                .ThenByDescending(a => a.LastUsedUtc)
                .FirstOrDefault();
            if (best != null)
            {
                string? savedCookie = SavedAccounts.ReadCurrentCookie(best);
                bool validSaved = false;
                if (!string.IsNullOrEmpty(savedCookie))
                {
                    try
                    {
                        RobloxAccount? savedAccount = await RobloxCookie.VerifyAccountAsync(savedCookie, token).ConfigureAwait(false);
                        if (savedAccount != null)
                            validSaved = savedAccount.UserId == best.UserId;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        App.Logger?.WriteLine(
                            LOG_IDENT,
                            "The saved login could not be verified, keeping it: " + ex.GetBaseException().Message
                        );
                        validSaved = best.UserId > 0;
                    }
                }
                return (best.UserId, validSaved, false, validSaved ? savedCookie : null, null);
            }
        }
        catch
        {
        }

        if (SavedAccounts.Current is { UserId: > 0 } current)
            return (current.UserId, false, false, null, null);

        long appStorageId = ReadUserIdFromAppStorage();
        if (appStorageId > 0)
            return (appStorageId, false, false, null, null);

        long historyId = ReadUserIdFromHistory();
        if (historyId > 0)
            return (historyId, false, false, null, null);

        return (0, false, false, null, null);
    }

    private static long ReadUserIdFromAppStorage()
    {
        foreach (string path in AppStoragePaths())
        {
            long userId = ReadUserIdFromAppStorageFile(path);
            if (userId > 0)
                return userId;
        }
        return 0;
    }

    private static IEnumerable<string> AppStoragePaths()
    {
        yield return RobloxAppStorage.Location;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(
                home,
                ".var",
                "app",
                "org.vinegarhq.Sober",
                "data",
                "sober",
                "appData",
                "LocalStorage",
                "appStorage.json"
            );
        }
    }

    private static long ReadUserIdFromAppStorageFile(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxResponseBytes)
                return 0;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("UserId", out JsonElement el))
                return 0;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long num) && num > 0)
                return num;
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long strNum) && strNum > 0)
                return strNum;
        }
        catch
        {
        }
        return 0;
    }

    private static long ReadUserIdFromHistory()
    {
        try
        {
            string path = Paths.ServerHistory;
            if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024 * 1024)
                return 0;
            List<ActivityData> entries = JsonFile.Deserialize<List<ActivityData>>(path, JsonOptions.Tolerant, 16 * 1024 * 1024);
            return entries.FirstOrDefault(e => e.UserId > 0)?.UserId ?? 0;
        }
        catch
        {
        }
        return 0;
    }

    private static async Task<BadgeFetchSummary> LoadBadges2026Async(long userId, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxWrappedService::LoadBadges2026Async";
        List<(long Id, string Name, string Description, double WinRate, bool WinRateKnown, long AwardedCount, long AwarderPlaceId, string AwarderName, DateTimeOffset AwardedUtc)> earned2026 = new();
        Dictionary<long, (int Count, string Name)> placeCounts = new();
        string? cursor = null;
        bool capped = false;
        bool refused = false;
        bool unavailable = false;
        bool datesMissing = false;

        try
        {
            for (int page = 0; page < MaxBadgePages; page++)
            {
                string url = $"https://badges.roblox.com/v1/users/{userId}/badges?limit=100&sortOrder=Desc";
                if (!string.IsNullOrEmpty(cursor))
                    url += "&cursor=" + Uri.EscapeDataString(cursor);

                RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
                if (res.StatusCode is 401 or 403)
                {
                    refused = page == 0;
                    if (page == 0)
                        unavailable = true;
                    if (page > 0)
                        capped = true;
                    break;
                }
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                {
                    if (page == 0)
                        unavailable = true;
                    if (page > 0)
                        capped = true;
                    break;
                }

                using JsonDocument doc = ParseJsonSafe(res.Body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                {
                    if (page == 0)
                        unavailable = true;
                    break;
                }

                List<(long Id, string Name, string Description, double WinRate, bool WinRateKnown, long AwardedCount, long PlaceId, string PlaceName)> batch = new();
                foreach (JsonElement item in data.EnumerateArray())
                {
                    long id = ReadLong(item, "id");
                    if (id <= 0)
                        continue;
                    string name = ReadString(item, "displayName");
                    if (name.Length == 0)
                        name = ReadString(item, "name");
                    string desc = ReadString(item, "displayDescription");
                    if (desc.Length == 0)
                        desc = ReadString(item, "description");
                    double winRate = 0;
                    bool winRateKnown = false;
                    long awardedCount = 0;
                    if (item.TryGetProperty("statistics", out JsonElement stats) && stats.ValueKind == JsonValueKind.Object)
                    {
                        if (stats.TryGetProperty("winRatePercentage", out JsonElement wr) && wr.ValueKind == JsonValueKind.Number)
                        {
                            winRate = wr.GetDouble();
                            winRateKnown = true;
                        }
                        awardedCount = ReadLong(stats, "awardedCount");
                    }
                    long placeId = 0;
                    string placeName = string.Empty;
                    if (item.TryGetProperty("awarder", out JsonElement awarder) && awarder.ValueKind == JsonValueKind.Object)
                    {
                        placeId = ReadLong(awarder, "id");
                        placeName = ReadString(awarder, "name");
                    }
                    batch.Add((id, name, desc.Trim(), winRate, winRateKnown, awardedCount, placeId, placeName));
                }

                if (batch.Count == 0)
                    break;

                if (page > 0)
                    await Task.Delay(350, token).ConfigureAwait(false);
                Dictionary<long, DateTimeOffset> dates = await FetchBadgeAwardedDatesAsync(
                    userId,
                    batch.Select(b => b.Id),
                    cookie,
                    token
                ).ConfigureAwait(false);

                bool pageHadUnknownDate = false;
                foreach (var badge in batch)
                {
                    if (!dates.TryGetValue(badge.Id, out DateTimeOffset awarded))
                    {
                        pageHadUnknownDate = true;
                        continue;
                    }
                    int localYear = awarded.ToLocalTime().Year;
                    if (localYear == App.WrappedYear)
                    {
                        earned2026.Add((badge.Id, badge.Name, badge.Description, badge.WinRate, badge.WinRateKnown, badge.AwardedCount, badge.PlaceId, badge.PlaceName, awarded));
                        if (badge.PlaceId > 0)
                        {
                            if (placeCounts.TryGetValue(badge.PlaceId, out var existing))
                                placeCounts[badge.PlaceId] = (existing.Count + 1, existing.Name.Length > 0 ? existing.Name : badge.PlaceName);
                            else
                                placeCounts[badge.PlaceId] = (1, badge.PlaceName);
                        }
                    }
                }

                if (pageHadUnknownDate)
                    datesMissing = true;

                string nextCursor = ReadString(doc.RootElement, "nextPageCursor");
                if (string.IsNullOrEmpty(nextCursor))
                    break;
                if (string.Equals(nextCursor, cursor, StringComparison.Ordinal))
                {
                    capped = true;
                    break;
                }
                cursor = nextCursor;

                if (page == MaxBadgePages - 1)
                    capped = true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Badge loading fell back safely: " + ex.Message);
            capped = true;
            if (earned2026.Count == 0)
                datesMissing = true;
        }

        if (earned2026.Count == 0)
        {
            return new BadgeFetchSummary
            {
                Capped = capped,
                Unavailable = unavailable || refused || datesMissing,
                PlaceBadgeCounts = placeCounts,
            };
        }

        var peakMonthGroup = earned2026
            .GroupBy(b => b.AwardedUtc.ToLocalTime().Month)
            .OrderByDescending(g => g.Count())
            .First();
        string peakMonthName = CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(peakMonthGroup.Key);

        var rarestCandidate = earned2026
            .Where(b => b.WinRateKnown)
            .OrderBy(b => b.WinRate)
            .ThenBy(b => b.AwardedCount)
            .FirstOrDefault();
        if (rarestCandidate.Id <= 0)
        {
            rarestCandidate = earned2026
                .OrderBy(b => b.AwardedCount == 0 ? long.MaxValue : b.AwardedCount)
                .First();
        }

        string rarestIcon = string.Empty;
        if (rarestCandidate.Id > 0)
        {
            try
            {
                IReadOnlyDictionary<long, string> icons = await RobloxBadges.GetIconsAsync(new[] { rarestCandidate.Id }, token).ConfigureAwait(false);
                icons.TryGetValue(rarestCandidate.Id, out rarestIcon!);
                rarestIcon ??= string.Empty;
            }
            catch
            {
            }
        }

        WrappedBadge rarest = new()
        {
            Id = rarestCandidate.Id,
            Name = rarestCandidate.Name,
            Description = rarestCandidate.Description,
            GameName = rarestCandidate.AwarderName,
            PlaceId = rarestCandidate.AwarderPlaceId,
            WinRatePercent = rarestCandidate.WinRate * 100,
            WinRateKnown = rarestCandidate.WinRateKnown || rarestCandidate.WinRate > 0,
            AwardedCount = rarestCandidate.AwardedCount,
            AwardedUtc = rarestCandidate.AwardedUtc,
            IconUrl = rarestIcon,
        };

        return new BadgeFetchSummary
        {
            Count2026 = earned2026.Count,
            Capped = capped || datesMissing,
            Unavailable = false,
            PeakMonth = peakMonthName,
            PeakMonthCount = peakMonthGroup.Count(),
            DistinctGames = placeCounts.Count,
            Rarest = rarest,
            PlaceBadgeCounts = placeCounts,
        };
    }

    private static async Task<Dictionary<long, DateTimeOffset>> FetchBadgeAwardedDatesAsync(
        long userId,
        IEnumerable<long> badgeIds,
        string? cookie,
        CancellationToken token
    )
    {
        Dictionary<long, DateTimeOffset> result = new();
        bool firstChunk = true;
        foreach (long[] chunk in badgeIds.Distinct().Chunk(100))
        {
            if (!firstChunk)
                await Task.Delay(350, token).ConfigureAwait(false);
            firstChunk = false;
            string url = $"https://badges.roblox.com/v1/users/{userId}/badges/awarded-dates?badgeIds=" + string.Join(",", chunk);
            RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
            if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                continue;
            using (JsonDocument doc = ParseJsonSafe(res.Body))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    long id = ReadLong(item, "badgeId");
                    string rawDate = ReadString(item, "awardedDate");
                    if (
                        id > 0
                        && DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
                    )
                        result[id] = parsed;
                }
            }
        }
        return result;
    }

    private static async Task<ContinueAndFavoriteSummary> LoadContinueAndFavoritesAsync(long userId, string? cookie, CancellationToken token)
    {
        List<(long UniverseId, long PlaceId, string Name, int Rank)> continueGames = new();
        List<(long UniverseId, long PlaceId, string Name, string Creator, long Visits)> favoriteGames = new();

        Task omniTask = Task.Run(async () =>
        {
            if (string.IsNullOrEmpty(cookie))
                return;
            try
            {
                string body = "{\"pageType\":\"Home\",\"sessionId\":\"" + Guid.NewGuid().ToString() + "\"}";
                RobloxApiResponse res = await RobloxCookie.SendPostWithCookieAsync(
                    "https://apis.roblox.com/discovery-api/omni-recommendation",
                    body,
                    cookie,
                    token
                ).ConfigureAwait(false);
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                    return;
                using JsonDocument doc = ParseJsonSafe(res.Body);
                JsonElement root = doc.RootElement;
                if (
                    root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("contentMetadata", out JsonElement metadata)
                    || metadata.ValueKind != JsonValueKind.Object
                    || !metadata.TryGetProperty("Game", out JsonElement gameData)
                    || gameData.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("sorts", out JsonElement sorts)
                    || sorts.ValueKind != JsonValueKind.Array
                )
                    return;

                foreach (JsonElement sort in sorts.EnumerateArray())
                {
                    string topic = ReadString(sort, "topic");
                    if (!topic.Contains("Continue", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!sort.TryGetProperty("recommendationList", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
                        continue;
                    int rank = 0;
                    foreach (JsonElement item in list.EnumerateArray())
                    {
                        if (ReadString(item, "contentType") != "Game")
                            continue;
                        if (!item.TryGetProperty("contentId", out JsonElement contentId))
                            continue;
                        string key = contentId.ToString();
                        if (!gameData.TryGetProperty(key, out JsonElement game))
                            continue;
                        long universeId = ReadLong(game, "universeId");
                        long placeId = ReadLong(game, "rootPlaceId");
                        string name = ReadString(game, "name");
                        if (universeId > 0 && placeId > 0 && name.Length > 0)
                            continueGames.Add((universeId, placeId, name, rank++));
                    }
                    break;
                }
            }
            catch
            {
            }
        }, token);

        Task favTask = Task.Run(async () =>
        {
            try
            {
                string url = $"https://games.roblox.com/v2/users/{userId}/favorite/games?accessFilter=2&limit=50&sortOrder=Desc";
                RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                    return;
                using JsonDocument doc = ParseJsonSafe(res.Body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    return;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    long universeId = ReadLong(item, "id");
                    string name = ReadString(item, "name");
                    long placeId = item.TryGetProperty("rootPlace", out JsonElement rp) ? ReadLong(rp, "id") : 0;
                    string creator = item.TryGetProperty("creator", out JsonElement cr) ? ReadString(cr, "name") : string.Empty;
                    long visits = ReadLong(item, "placeVisits");
                    if (universeId > 0 && name.Length > 0)
                        favoriteGames.Add((universeId, placeId, name, creator, visits));
                }
            }
            catch
            {
            }
        }, token);

        await Task.WhenAll(omniTask, favTask).ConfigureAwait(false);
        return new ContinueAndFavoriteSummary
        {
            ContinueGames = continueGames,
            FavoriteGames = favoriteGames,
        };
    }

    private static Local2026Stats ReadLocal2026Stats(long userId, bool isLookup)
    {
        Dictionary<long, (double Hours, int Sessions, long PlaceId, string Name)> byUniverse = new();
        if (isLookup || userId <= 0)
            return new Local2026Stats { ByUniverse = byUniverse };

        try
        {
            List<PlaySessionLog.Entry> entries2026 = PlaySessionLog.ForAccount(userId)
                .Where(e => e.StartUtc.ToLocalTime().Year == App.WrappedYear)
                .ToList();
            if (entries2026.Count == 0)
                return new Local2026Stats { ByUniverse = byUniverse };

            PlayStatistics stats = new(entries2026, DateTime.Today);
            Dictionary<long, long> placeByUniverse = new();
            foreach (PlaySessionLog.Entry entry in entries2026)
            {
                if (entry.UniverseId > 0 && entry.PlaceId > 0 && !placeByUniverse.ContainsKey(entry.UniverseId))
                    placeByUniverse[entry.UniverseId] = entry.PlaceId;
            }
            foreach (PlayStatistics.GameTotal game in stats.Games)
            {
                if (game.UniverseId > 0)
                {
                    long placeId = placeByUniverse.TryGetValue(game.UniverseId, out long knownPlaceId) ? knownPlaceId : 0;
                    byUniverse[game.UniverseId] = (game.Time.TotalHours, game.Joins, placeId, game.Name);
                }
            }

            return new Local2026Stats
            {
                TotalHours = stats.Total.TotalHours,
                TotalSessions = stats.Sessions.Count,
                BestStreakDays = stats.BestStreak,
                DaysPlayed = stats.DaysPlayed,
                ByUniverse = byUniverse,
            };
        }
        catch
        {
            return new Local2026Stats { ByUniverse = byUniverse };
        }
    }

    private static async Task<(List<WrappedExperience> Top, string TopGenre)> BuildTopExperiencesAsync(
        BadgeFetchSummary badges,
        ContinueAndFavoriteSummary discovery,
        Local2026Stats localStats,
        string? cookie,
        CancellationToken token
    )
    {
        const string LOG_IDENT = "RobloxWrappedService::BuildTopExperiencesAsync";
        Dictionary<long, GameAccumulator> byUniverse = new();
        Dictionary<long, GameAccumulator> byPlacePending = new();

        GameAccumulator GetOrCreateUniverse(long universeId)
        {
            if (!byUniverse.TryGetValue(universeId, out GameAccumulator? acc))
            {
                acc = new GameAccumulator { UniverseId = universeId };
                byUniverse[universeId] = acc;
            }
            return acc;
        }

        foreach (var entry in localStats.ByUniverse)
        {
            GameAccumulator acc = GetOrCreateUniverse(entry.Key);
            if (acc.PlaceId == 0)
                acc.PlaceId = entry.Value.PlaceId;
            if (acc.Name.Length == 0)
                acc.Name = entry.Value.Name;
            acc.Hours2026 += entry.Value.Hours;
            acc.Sessions2026 += entry.Value.Sessions;
        }

        foreach (var item in discovery.ContinueGames)
        {
            GameAccumulator acc = GetOrCreateUniverse(item.UniverseId);
            if (acc.PlaceId == 0)
                acc.PlaceId = item.PlaceId;
            if (acc.Name.Length == 0)
                acc.Name = item.Name;
            acc.InContinue = true;
            acc.ContinueRank = Math.Min(acc.ContinueRank, item.Rank);
        }

        foreach (var item in discovery.FavoriteGames.Take(15))
        {
            GameAccumulator acc = GetOrCreateUniverse(item.UniverseId);
            if (acc.PlaceId == 0)
                acc.PlaceId = item.PlaceId;
            if (acc.Name.Length == 0)
                acc.Name = item.Name;
            if (acc.CreatorName.Length == 0)
                acc.CreatorName = item.Creator;
            acc.TotalVisits = Math.Max(acc.TotalVisits, item.Visits);
            acc.IsFavorite = true;
        }

        foreach (KeyValuePair<long, (int Count, string Name)> kv in badges.PlaceBadgeCounts.OrderByDescending(k => k.Value.Count).Take(12))
        {
            GameAccumulator? existing = byUniverse.Values
                .Where(g => g.PlaceId == kv.Key)
                .OrderByDescending(g => g.Hours2026)
                .ThenByDescending(g => g.Sessions2026)
                .FirstOrDefault();
            if (existing != null)
            {
                existing.Badges2026 += kv.Value.Count;
                if (existing.Name.Length == 0 && kv.Value.Name.Length > 0)
                    existing.Name = kv.Value.Name;
            }
            else
                byPlacePending[kv.Key] = new GameAccumulator { PlaceId = kv.Key, Name = kv.Value.Name, Badges2026 = kv.Value.Count };
        }

        if (byPlacePending.Count > 0)
        {
            Dictionary<long, long> resolved = await ResolvePlacesToUniversesAsync(byPlacePending.Keys.ToList(), cookie, token)
                .ConfigureAwait(false);
            foreach (KeyValuePair<long, long> map in resolved)
            {
                if (!byPlacePending.TryGetValue(map.Key, out GameAccumulator? pending))
                    continue;
                GameAccumulator acc = GetOrCreateUniverse(map.Value);
                if (acc.PlaceId == 0)
                    acc.PlaceId = map.Key;
                if (acc.Name.Length == 0 && pending.Name.Length > 0)
                    acc.Name = pending.Name;
                acc.Badges2026 += pending.Badges2026;
            }

            foreach (KeyValuePair<long, GameAccumulator> unresolved in byPlacePending)
            {
                if (resolved.ContainsKey(unresolved.Key))
                    continue;
                GameAccumulator acc = GetOrCreateUniverse(-unresolved.Key);
                if (acc.PlaceId == 0)
                    acc.PlaceId = unresolved.Key;
                if (acc.Name.Length == 0 && unresolved.Value.Name.Length > 0)
                    acc.Name = unresolved.Value.Name;
                acc.Badges2026 += unresolved.Value.Badges2026;
            }
        }

        List<GameAccumulator> candidates = byUniverse.Values
            .Where(g => g.UniverseId != 0 && (g.Hours2026 > 0 || g.Badges2026 > 0 || g.Sessions2026 > 0))
            .OrderByDescending(g => g.Hours2026)
            .ThenByDescending(g => g.Badges2026)
            .ThenByDescending(ScoreExperience)
            .Take(12)
            .ToList();

        if (candidates.Count == 0)
            return (new List<WrappedExperience>(), string.Empty);

        List<long> universeIds = candidates.Select(c => c.UniverseId).Where(id => id > 0).Distinct().ToList();
        try
        {
            await Task.WhenAll(
                EnrichUniverseDetailsAsync(universeIds, byUniverse, cookie, token),
                EnrichUniverseVotesAsync(universeIds, byUniverse, cookie, token),
                EnrichUniverseIconsAsync(universeIds, byUniverse, token)
            ).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Some experience details could not be loaded: " + ex.GetBaseException().Message);
        }

        List<GameAccumulator> ranked = candidates
            .Where(c => c.Name.Length > 0)
            .OrderByDescending(c => c.Hours2026)
            .ThenByDescending(c => c.Badges2026)
            .ThenByDescending(ScoreExperience)
            .ThenByDescending(c => c.TotalVisits)
            .ToList();

        string topGenre = ranked
            .Select(g => g.Genre)
            .Where(g => g.Length > 0 && !string.Equals(g, "All", StringComparison.OrdinalIgnoreCase))
            .GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.First())
            .FirstOrDefault() ?? string.Empty;

        List<WrappedExperience> top = ranked.Take(3).Select(c =>
        {
            (string primary, string subtitle) = FormatExperienceSummary(c);
            return new WrappedExperience
            {
                UniverseId = c.UniverseId > 0 ? c.UniverseId : 0,
                PlaceId = c.PlaceId,
                Name = c.Name,
                CreatorName = c.CreatorName,
                IconUrl = c.IconUrl,
                Genre = c.Genre,
                Badges2026 = c.Badges2026,
                Hours2026 = c.Hours2026,
                Sessions2026 = c.Sessions2026,
                LikePercent = c.LikePercent,
                ActivePlayers = c.ActivePlayers,
                TotalVisits = c.TotalVisits,
                IsFavorite = c.IsFavorite,
                InContinue = c.InContinue,
                PrimaryMetric = primary,
                Subtitle = subtitle,
            };
        }).ToList();

        return (top, topGenre);
    }

    private static double ScoreExperience(GameAccumulator g)
    {
        double score = g.Hours2026 * 12.0 + g.Badges2026 * 6.0 + g.Sessions2026 * 4.0;
        if (g.InContinue)
            score += Math.Max(4, 24 - g.ContinueRank * 2);
        if (g.IsFavorite)
            score += 10.0;
        return score;
    }

    private static (string Primary, string Subtitle) FormatExperienceSummary(GameAccumulator c)
    {
        string byCreator = c.CreatorName.Length > 0 ? string.Format(Strings.Ui_Wrapped_ByCreator, c.CreatorName) : string.Empty;
        List<string> parts = new();
        if (byCreator.Length > 0)
            parts.Add(byCreator);

        string primary;
        if (c.Badges2026 > 0)
        {
            primary = c.Badges2026 == 1
                ? string.Format(Strings.Ui_Wrapped_BadgeOne, c.Badges2026)
                : string.Format(Strings.Ui_Wrapped_Badges, c.Badges2026);
            if (c.LikePercent >= 0)
                parts.Add(string.Format(Strings.Ui_Wrapped_LikedPercent, c.LikePercent));
        }
        else if (c.Sessions2026 > 0)
        {
            primary = c.LikePercent >= 0 ? string.Format(Strings.Ui_Wrapped_LikedPercent, c.LikePercent) : Strings.Ui_Wrapped_Played;
            parts.Add(c.Sessions2026 == 1
                ? string.Format(Strings.Ui_Wrapped_SessionOne, c.Sessions2026)
                : string.Format(Strings.Ui_Wrapped_Sessions, c.Sessions2026));
        }
        else if (c.InContinue)
        {
            primary = c.LikePercent >= 0 ? string.Format(Strings.Ui_Wrapped_LikedPercent, c.LikePercent) : Strings.Ui_Wrapped_RecentPick;
            parts.Add(Strings.Ui_Wrapped_OnContinue);
        }
        else
        {
            primary = c.IsFavorite ? Strings.Ui_Wrapped_Favorite : Strings.Ui_Wrapped_Experience;
            if (c.LikePercent >= 0)
                parts.Add(string.Format(Strings.Ui_Wrapped_LikedPercent, c.LikePercent));
        }

        return (primary, string.Join(" · ", parts));
    }

    private static async Task<Dictionary<long, long>> ResolvePlacesToUniversesAsync(
        IReadOnlyList<long> placeIds,
        string? cookie,
        CancellationToken token
    )
    {
        Dictionary<long, long> map = new();
        if (placeIds.Count == 0)
            return map;

        if (!string.IsNullOrEmpty(cookie))
        {
            foreach (long[] chunk in placeIds.Chunk(50))
            {
                string url = "https://games.roblox.com/v1/games/multiget-place-details?placeIds=" + string.Join(",", chunk);
                RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                    continue;
                using JsonDocument doc = ParseJsonSafe(res.Body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    long placeId = ReadLong(item, "placeId");
                    long universeId = ReadLong(item, "universeId");
                    if (placeId > 0 && universeId > 0)
                        map[placeId] = universeId;
                }
            }
        }

        List<long> remaining = placeIds.Where(id => !map.ContainsKey(id)).Take(12).ToList();
        if (remaining.Count == 0)
            return map;

        using SemaphoreSlim gate = new(4, 4);
        ConcurrentDictionary<long, long> resolved = new();
        await Task.WhenAll(remaining.Select(async placeId =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                string url = $"https://apis.roblox.com/universes/v1/places/{placeId}/universe";
                RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                    return;
                using JsonDocument doc = ParseJsonSafe(res.Body);
                long universeId = ReadLong(doc.RootElement, "universeId");
                if (universeId > 0)
                    resolved[placeId] = universeId;
            }
            catch
            {
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        foreach (KeyValuePair<long, long> kv in resolved)
            map[kv.Key] = kv.Value;
        return map;
    }

    private static async Task EnrichUniverseDetailsAsync(
        IReadOnlyList<long> universeIds,
        Dictionary<long, GameAccumulator> byUniverse,
        string? cookie,
        CancellationToken token
    )
    {
        foreach (long[] chunk in universeIds.Chunk(50))
        {
            string url = "https://games.roblox.com/v1/games?universeIds=" + string.Join(",", chunk);
            RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
            if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                continue;
            using JsonDocument doc = ParseJsonSafe(res.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement item in data.EnumerateArray())
            {
                long id = ReadLong(item, "id");
                if (!byUniverse.TryGetValue(id, out GameAccumulator? acc))
                    continue;
                string name = ReadString(item, "name");
                if (name.Length > 0)
                    acc.Name = name;
                long rootPlace = ReadLong(item, "rootPlaceId");
                if (rootPlace > 0 && acc.PlaceId == 0)
                    acc.PlaceId = rootPlace;
                if (item.TryGetProperty("creator", out JsonElement creator))
                {
                    string creatorName = ReadString(creator, "name");
                    if (creatorName.Length > 0)
                        acc.CreatorName = creatorName;
                }
                acc.ActivePlayers = ReadLong(item, "playing");
                acc.TotalVisits = Math.Max(acc.TotalVisits, ReadLong(item, "visits"));
                string genre = ReadString(item, "genre_l1");
                if (genre.Length == 0)
                    genre = ReadString(item, "genre");
                if (genre.Length > 0)
                    acc.Genre = genre;
            }
        }
    }

    private static async Task EnrichUniverseVotesAsync(
        IReadOnlyList<long> universeIds,
        Dictionary<long, GameAccumulator> byUniverse,
        string? cookie,
        CancellationToken token
    )
    {
        foreach (long[] chunk in universeIds.Chunk(50))
        {
            string url = "https://games.roblox.com/v1/games/votes?universeIds=" + string.Join(",", chunk);
            RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
            if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                continue;
            using JsonDocument doc = ParseJsonSafe(res.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement item in data.EnumerateArray())
            {
                long id = ReadLong(item, "id");
                if (!byUniverse.TryGetValue(id, out GameAccumulator? acc))
                    continue;
                long up = ReadLong(item, "upVotes");
                long down = ReadLong(item, "downVotes");
                if (up + down > 0)
                    acc.LikePercent = (int)Math.Round(up * 100.0 / (up + down));
            }
        }
    }

    private static async Task EnrichUniverseIconsAsync(
        IReadOnlyList<long> universeIds,
        Dictionary<long, GameAccumulator> byUniverse,
        CancellationToken token
    )
    {
        foreach (long[] chunk in universeIds.Chunk(50))
        {
            string url = "https://thumbnails.roblox.com/v1/games/icons?universeIds=" + string.Join(",", chunk) + "&size=512x512&format=Png&isCircular=false";
            RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, null, token).ConfigureAwait(false);
            if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                continue;
            using JsonDocument doc = ParseJsonSafe(res.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement item in data.EnumerateArray())
            {
                long id = ReadLong(item, "targetId");
                string imageUrl = ReadString(item, "imageUrl");
                if (byUniverse.TryGetValue(id, out GameAccumulator? acc) && imageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    acc.IconUrl = imageUrl;
            }
        }
    }

    private static async Task<FriendsSummary> LoadFriendsAndSquadAsync(long userId, bool isSignedIn, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxWrappedService::LoadFriendsAndSquadAsync";
        List<(long Id, string Name, string DisplayName, bool Verified)> rawFriends = new();
        try
        {
            string? friendsCursor = null;
            HashSet<long> seenFriends = new();
            for (int friendPage = 0; friendPage < MaxFriendPages; friendPage++)
            {
                string url = $"https://friends.roblox.com/v1/users/{userId}/friends";
                if (!string.IsNullOrEmpty(friendsCursor))
                    url += "?cursor=" + Uri.EscapeDataString(friendsCursor);
                RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                    break;
                using JsonDocument doc = ParseJsonSafe(res.Body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    break;
                if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in data.EnumerateArray())
                    {
                        long id = ReadLong(item, "id");
                        if (id <= 0 || id == userId || !seenFriends.Add(id))
                            continue;
                        string name = ReadString(item, "name");
                        string display = ReadString(item, "displayName");
                        bool verified = item.TryGetProperty("hasVerifiedBadge", out JsonElement v) && v.ValueKind == JsonValueKind.True;
                        rawFriends.Add((id, name, display, verified));
                    }
                }
                string nextCursor = ReadString(doc.RootElement, "nextPageCursor");
                if (string.IsNullOrEmpty(nextCursor) || string.Equals(nextCursor, friendsCursor, StringComparison.Ordinal))
                    break;
                friendsCursor = nextCursor;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        if (rawFriends.Count == 0)
            return new FriendsSummary();

        Dictionary<long, int> chatScores = new();
        Dictionary<long, int> chatConvos = new();
        Dictionary<long, string> directConvoIds = new();
        Dictionary<long, string> nicknames = new();
        Dictionary<long, FriendPresenceInfo> presences = new();

        if (isSignedIn)
        {
            Task chatsTask = Task.Run(async () =>
            {
                try
                {
                    string? cursor = null;
                    for (int page = 0; page < MaxSquadConversationPages; page++)
                    {
                        token.ThrowIfCancellationRequested();
                        RobloxChatResult<List<RobloxConversation>> convos = await RobloxChat.GetConversationsAsync(cursor, token, cookie).ConfigureAwait(false);
                        if (convos.Status != RobloxChatStatus.Ready || convos.Value == null || convos.Value.Count == 0)
                            break;
                        foreach (RobloxConversation c in convos.Value)
                        {
                            if (c.UpdatedUtc.ToLocalTime().Year != App.WrappedYear)
                                continue;

                            bool isDirect = c.ParticipantIds.Count <= 2;
                            int weight = isDirect ? 180 : 75;
                            foreach (long pid in c.ParticipantIds)
                            {
                                if (pid <= 0 || pid == userId)
                                    continue;
                                chatScores[pid] = chatScores.TryGetValue(pid, out int s) ? s + weight : weight;
                                chatConvos[pid] = chatConvos.TryGetValue(pid, out int cnt) ? cnt + 1 : 1;
                                if (isDirect && !string.IsNullOrEmpty(c.Id) && !directConvoIds.ContainsKey(pid))
                                    directConvoIds[pid] = c.Id;
                            }
                        }
                        if (string.IsNullOrEmpty(convos.Cursor) || string.Equals(convos.Cursor, cursor, StringComparison.Ordinal))
                            break;
                        cursor = convos.Cursor;
                    }
                }
                catch
                {
                }
            }, token);

            await chatsTask.ConfigureAwait(false);
        }

        List<(long Id, string Name, string DisplayName, int Score, string Nick, bool HasChat, int Convos)> scored = rawFriends
            .Select(f =>
            {
                chatScores.TryGetValue(f.Id, out int cScore);
                chatConvos.TryGetValue(f.Id, out int cCount);
                return (f.Id, f.Name, f.DisplayName, cScore, string.Empty, cScore > 0, cCount);
            })
            .OrderByDescending(x => x.cScore)
            .ThenBy(x => x.Id)
            .ToList();

        List<long> candidateIds = scored.Take(12).Select(x => x.Id).ToList();
        if (isSignedIn && candidateIds.Count > 0)
        {
            Task<Dictionary<long, string>> nickTask = RobloxFriends.GetNicknamesAsync(candidateIds, token, cookie);
            Task<Dictionary<long, FriendPresenceInfo>> presenceTask = RobloxFriends.GetPresenceAsync(candidateIds, token, cookie);
            try
            {
                await Task.WhenAll(nickTask, presenceTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "Some friend details could not be loaded: " + ex.GetBaseException().Message);
            }
            nicknames = ResultOrFallback(nickTask, new Dictionary<long, string>()) ?? new Dictionary<long, string>();
            presences = ResultOrFallback(presenceTask, new Dictionary<long, FriendPresenceInfo>()) ?? new Dictionary<long, FriendPresenceInfo>();
        }

        scored = scored
            .Select(x =>
            {
                int score = x.Score;
                string nick = string.Empty;
                if (nicknames.TryGetValue(x.Id, out string? foundNick) && foundNick.Length > 0)
                {
                    score += 90;
                    nick = foundNick;
                }
                return (x.Id, x.Name, x.DisplayName, score, nick, x.HasChat, x.Convos);
            })
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.Id)
            .ToList();

        List<long> needNames = scored
            .Take(3)
            .Where(x => x.Name.Length == 0 && x.DisplayName.Length == 0)
            .Select(x => x.Id)
            .ToList();
        if (needNames.Count > 0)
        {
            try
            {
                await RobloxChat.ResolveUsersAsync(needNames, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "Friend names could not be resolved: " + ex.GetBaseException().Message);
            }
        }

        List<long> topIds = scored.Take(3).Select(x => x.Id).ToList();
        Dictionary<long, string> heads;
        try
        {
            heads = await FetchCircularHeadshotsAsync(topIds, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Friend headshots could not be loaded: " + ex.GetBaseException().Message);
            heads = new Dictionary<long, string>();
        }

        int sidekickMessageCount = 0;
        if (topIds.Count > 0 && directConvoIds.TryGetValue(topIds[0], out string? sidekickConvoId))
        {
            try
            {
                string? messageCursor = null;
                for (int messagePage = 0; messagePage < MaxSidekickMessagePages; messagePage++)
                {
                    RobloxChatResult<List<RobloxChatMessage>> msgs = await RobloxChat.GetMessagesAsync(sidekickConvoId, messageCursor, token).ConfigureAwait(false);
                    if (msgs.Status != RobloxChatStatus.Ready || msgs.Value == null || msgs.Value.Count == 0)
                        break;
                    sidekickMessageCount += msgs.Value.Count(m => m.CreatedUtc.ToLocalTime().Year == App.WrappedYear);
                    if (msgs.Value.Any(m => m.CreatedUtc.ToLocalTime().Year < App.WrappedYear))
                        break;
                    if (string.IsNullOrEmpty(msgs.Cursor) || string.Equals(msgs.Cursor, messageCursor, StringComparison.Ordinal))
                        break;
                    messageCursor = msgs.Cursor;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
            }
        }

        List<WrappedFriend> squad = scored.Take(3).Select((x, idx) =>
        {
            RobloxChatUser? cached = RobloxChat.GetCachedUser(x.Id);
            string uname = x.Name.Length > 0 ? x.Name : cached?.Name ?? x.Id.ToString(CultureInfo.InvariantCulture);
            string dname = x.DisplayName.Length > 0 ? x.DisplayName : cached?.DisplayName ?? uname;
            heads.TryGetValue(x.Id, out string? head);
            presences.TryGetValue(x.Id, out FriendPresenceInfo? presence);
            return new WrappedFriend
            {
                UserId = x.Id,
                Username = uname,
                DisplayName = dname,
                HeadshotUrl = head ?? string.Empty,
                Nickname = x.Nick,
                PresenceKind = presence?.Kind ?? FriendPresenceKind.Offline,
                LastLocation = presence?.LastLocation ?? string.Empty,
                HasRecentChat = x.HasChat,
                ChatConversations = x.Convos,
                ChatMessages = idx == 0 ? sidekickMessageCount : 0,
                AffinityScore = x.Score,
            };
        }).ToList();

        return new FriendsSummary
        {
            Squad = squad,
            Sidekick = squad.FirstOrDefault(),
        };
    }

    private static async Task<Dictionary<long, string>> FetchCircularHeadshotsAsync(IReadOnlyList<long> userIds, CancellationToken token)
    {
        Dictionary<long, string> urls = new();
        if (userIds.Count == 0)
            return urls;
        string url =
            "https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds="
            + string.Join(",", userIds)
            + "&size=150x150&format=Png&isCircular=true";
        RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, null, token).ConfigureAwait(false);
        if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
            return urls;
        using JsonDocument doc = ParseJsonSafe(res.Body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            return urls;
        foreach (JsonElement item in data.EnumerateArray())
        {
            long id = ReadLong(item, "targetId");
            string imageUrl = ReadString(item, "imageUrl");
            if (id > 0 && imageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                urls[id] = imageUrl;
        }
        return urls;
    }

    private static async Task<GroupsSummary> LoadGroupsAsync(long userId, string? cookie, CancellationToken token)
    {
        try
        {
            RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(
                $"https://groups.roblox.com/v1/users/{userId}/groups/roles",
                cookie,
                token
            ).ConfigureAwait(false);
            if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                return new GroupsSummary();

            using JsonDocument doc = ParseJsonSafe(res.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                return new GroupsSummary();

            List<WrappedGroup> groups = new();
            foreach (JsonElement item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("group", out JsonElement g) || g.ValueKind != JsonValueKind.Object)
                    continue;
                long groupId = ReadLong(g, "id");
                string name = ReadString(g, "name");
                if (groupId <= 0 || name.Length == 0)
                    continue;
                long members = ReadLong(g, "memberCount");
                bool isPrimary = item.TryGetProperty("isPrimaryGroup", out JsonElement primary) && primary.ValueKind == JsonValueKind.True;
                string roleName = item.TryGetProperty("role", out JsonElement r) ? ReadString(r, "name") : string.Empty;
                int rank = item.TryGetProperty("role", out JsonElement rr) ? (int)ReadLong(rr, "rank") : 0;
                groups.Add(new WrappedGroup
                {
                    GroupId = groupId,
                    Name = name,
                    RoleName = roleName,
                    Rank = rank,
                    MemberCount = members,
                    IsPrimary = isPrimary,
                });
            }

            if (groups.Count == 0)
                return new GroupsSummary();

            WrappedGroup pick = groups
                .OrderByDescending(g => g.IsPrimary)
                .ThenByDescending(g => g.Rank)
                .ThenByDescending(g => g.MemberCount)
                .First();

            string iconUrl = string.Empty;
            using JsonDocument? iconDoc = await GetJsonAsync(
                $"https://thumbnails.roblox.com/v1/groups/icons?groupIds={pick.GroupId}&size=150x150&format=Png&isCircular=false",
                null,
                token
            ).ConfigureAwait(false);
            iconUrl = FirstImageUrl(iconDoc);

            WrappedGroup featured = new()
            {
                GroupId = pick.GroupId,
                Name = pick.Name,
                RoleName = pick.RoleName,
                Rank = pick.Rank,
                MemberCount = pick.MemberCount,
                IsPrimary = pick.IsPrimary,
                IconUrl = iconUrl,
            };
            return new GroupsSummary { Count = groups.Count, Featured = featured };
        }
        catch
        {
            return new GroupsSummary();
        }
    }

    private static async Task<AvatarSummary> LoadAvatarDetailsAsync(long userId, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxWrappedService::LoadAvatarDetailsAsync";
        Task<JsonDocument?> avatarTask = GetJsonAsync($"https://avatar.roblox.com/v1/users/{userId}/avatar", cookie, token);
        Task<JsonDocument?> outfitsTask = GetJsonAsync($"https://avatar.roblox.com/v1/users/{userId}/outfits?page=1&itemsPerPage=50", cookie, token);
        try
        {
            await Task.WhenAll(avatarTask, outfitsTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "One or more avatar sections failed: " + ex.GetBaseException().Message);
        }
        using JsonDocument? avatarDoc = ResultOrFallback<JsonDocument?>(avatarTask, null);
        using JsonDocument? outfitsDoc = ResultOrFallback<JsonDocument?>(outfitsTask, null);

        JsonElement avatarRoot = avatarDoc?.RootElement ?? default;
        string rigType = ReadString(avatarRoot, "playerAvatarType");
        int equipped = 0;
        if (avatarRoot.ValueKind == JsonValueKind.Object && avatarRoot.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
            equipped = assets.GetArrayLength();

        int outfitsCount = 0;
        JsonElement outfitsRoot = outfitsDoc?.RootElement ?? default;
        if (outfitsRoot.ValueKind == JsonValueKind.Object)
        {
            long total = ReadLong(outfitsRoot, "total");
            long filtered = ReadLong(outfitsRoot, "filteredCount");
            if (total > 0)
                outfitsCount = (int)total;
            else if (filtered > 0)
                outfitsCount = (int)filtered;
            else if (outfitsRoot.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                outfitsCount = data.GetArrayLength();
        }

        return new AvatarSummary
        {
            RigType = rigType,
            EquippedCount = equipped,
            OutfitsCount = outfitsCount,
        };
    }

    private static async Task<(int Count, bool Capped)> Load2026PurchaseCountAsync(long userId, string? cookie, CancellationToken token)
    {
        if (string.IsNullOrEmpty(cookie))
            return (0, false);
        int count = 0;
        string? cursor = null;
        bool sawOlder = false;
        bool capped = false;

        try
        {
            for (int page = 0; page < 2; page++)
            {
                string url = $"https://economy.roblox.com/v2/users/{userId}/transactions?transactionType=Purchase&limit=100";
                if (!string.IsNullOrEmpty(cursor))
                    url += "&cursor=" + Uri.EscapeDataString(cursor);
                RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
                if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                    break;
                using JsonDocument doc = ParseJsonSafe(res.Body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    break;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    string rawCreated = ReadString(item, "created");
                    if (!DateTimeOffset.TryParse(rawCreated, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset created))
                        continue;
                    int year = created.ToLocalTime().Year;
                    if (year == App.WrappedYear)
                        count++;
                    else if (year < App.WrappedYear)
                        sawOlder = true;
                }
                cursor = ReadString(doc.RootElement, "nextPageCursor");
                if (string.IsNullOrEmpty(cursor) || sawOlder)
                    break;
                if (page == 1 && !sawOlder)
                    capped = true;
            }
        }
        catch
        {
        }
        return (count, capped);
    }

    private static (string Label, long Value, bool Plus, string Subtitle, string BadgeText) BuildHeroStat(
        BadgeFetchSummary badges,
        Local2026Stats localStats,
        long friendsCount,
        long followersCount,
        int yearsOnRoblox,
        DateTimeOffset? created,
        int topExperiencesCount
    )
    {
        if (badges.Count2026 > 0)
        {
            string sub = badges.PeakMonth.Length > 0
                ? string.Format(Strings.Ui_Wrapped_HeroBadgesPeak, badges.PeakMonth, badges.PeakMonthCount, Math.Max(1, badges.DistinctGames))
                : string.Format(Strings.Ui_Wrapped_HeroBadgesSub, Math.Max(1, badges.DistinctGames), App.WrappedYear);
            string tag = badges.PeakMonth.Length > 0 ? badges.PeakMonth.ToUpperInvariant() : string.Format(Strings.Ui_Wrapped_HeroBadgesTag, App.WrappedYear);
            return (string.Format(Strings.Ui_Wrapped_HeroBadgesLabel, App.WrappedYear), badges.Count2026, badges.Capped, sub, tag);
        }

        if (localStats.TotalHours >= 1.0)
        {
            long hrs = (long)Math.Round(localStats.TotalHours);
            string sub = string.Format(Strings.Ui_Wrapped_HeroHoursSub, localStats.TotalSessions, localStats.DaysPlayed, App.WrappedYear);
            string tag = localStats.BestStreakDays > 1 ? string.Format(Strings.Ui_Wrapped_HeroStreakTag, localStats.BestStreakDays) : string.Format(Strings.Ui_Wrapped_HeroPlaytimeTag, App.WrappedYear);
            return (string.Format(Strings.Ui_Wrapped_HeroHoursLabel, App.WrappedYear), hrs, false, sub, tag);
        }

        if (friendsCount > 0 || followersCount > 0)
        {
            string sub = string.Format(Strings.Ui_Wrapped_HeroSocialSub, friendsCount, followersCount, App.WrappedYear);
            string tag = yearsOnRoblox > 0 ? string.Format(Strings.Ui_Wrapped_HeroYearsTag, yearsOnRoblox) : string.Format(Strings.Ui_Wrapped_HeroCircleTag, App.WrappedYear);
            return (Strings.Ui_Wrapped_HeroSocialLabel, friendsCount + followersCount, false, sub, tag);
        }

        if (created.HasValue)
        {
            long accountDays = Math.Max(1, (long)(DateTimeOffset.UtcNow - created.Value).TotalDays);
            string createdSub = string.Format(Strings.Ui_Wrapped_HeroAccountSub, created.Value.UtcDateTime.ToString("MMMM d, yyyy", CultureInfo.CurrentCulture), App.WrappedYear);
            string createdTag = yearsOnRoblox >= 1
                ? (yearsOnRoblox == 1 ? string.Format(Strings.Ui_Wrapped_HeroYearTag, yearsOnRoblox) : string.Format(Strings.Ui_Wrapped_HeroYearsTagLong, yearsOnRoblox))
                : Strings.Ui_Wrapped_HeroNewTag;
            return (Strings.Ui_Wrapped_HeroAccountLabel, accountDays, false, createdSub, createdTag);
        }

        return (string.Format(Strings.Ui_Wrapped_HeroFallbackLabel, App.WrappedYear), App.WrappedYear, false, string.Format(Strings.Ui_Wrapped_HeroFallbackSub, App.WrappedYear), Strings.Ui_Wrapped_HeroWrappedTag);
    }

    private static async Task<JsonDocument?> GetJsonAsync(string url, string? cookie, CancellationToken token)
    {
        try
        {
            RobloxApiResponse res = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token).ConfigureAwait(false);
            if (res.StatusCode != 200 || string.IsNullOrEmpty(res.Body))
                return null;
            return ParseJsonSafe(res.Body);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string FirstImageUrl(JsonDocument? doc)
    {
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            return string.Empty;
        foreach (JsonElement item in data.EnumerateArray())
        {
            string url = ReadString(item, "imageUrl");
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return url;
        }
        return string.Empty;
    }

    private static T ResultOrFallback<T>(Task<T> task, T fallback)
    {
        const string LOG_IDENT = "RobloxWrappedService::ResultOrFallback";
        if (task.IsCompletedSuccessfully)
            return task.Result;
        if (task.IsFaulted)
            App.Logger?.WriteLine(LOG_IDENT, "Wrapped section failed: " + task.Exception?.GetBaseException().Message);
        return fallback;
    }

    private static string? GetSnapshotPath(long userId)
    {
        try
        {
            string root = Paths.Cache;
            if (string.IsNullOrWhiteSpace(root) || userId <= 0)
                return null;
            return Path.Combine(root, "Wrapped", $"wrapped-{App.WrappedYear.ToString(CultureInfo.InvariantCulture)}-{userId.ToString(CultureInfo.InvariantCulture)}-v5.json");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxWrappedService::GetSnapshotPath", "Snapshot path unavailable: " + ex.Message);
            return null;
        }
    }

    public static bool HasSnapshot(long userId)
    {
        string? path = GetSnapshotPath(userId);
        try
        {
            return path != null && File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    private static RobloxWrappedData? TryLoadSnapshot(long userId)
    {
        const string LOG_IDENT = "RobloxWrappedService::TryLoadSnapshot";
        string? path = GetSnapshotPath(userId);
        if (path == null)
            return null;

        try
        {
            if (!File.Exists(path))
                return null;

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > SnapshotMaxAge)
                return null;

            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            RobloxWrappedData? data = JsonSerializer.Deserialize<RobloxWrappedData>(json);
            if (data == null || data.Status != WrappedLoadStatus.Ready || data.UserId != userId)
                return null;

            return data;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Ignoring unreadable Wrapped snapshot: " + ex.Message);
            try
            {
                File.Delete(path);
            }
            catch
            {
            }
            return null;
        }
    }

    private static void TrySaveSnapshot(long userId, RobloxWrappedData data)
    {
        const string LOG_IDENT = "RobloxWrappedService::TrySaveSnapshot";
        string? path = GetSnapshotPath(userId);
        if (path == null || data.Status != WrappedLoadStatus.Ready)
            return;

        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir))
                return;
            Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(data);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json);
                File.Move(temp, path, true);
            }
            finally
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                }
            }
            App.Logger?.WriteLine(LOG_IDENT, $"Saved Roblox Wrapped {App.WrappedYear} snapshot for user {userId}");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Could not save Wrapped snapshot: " + ex.Message);
        }
    }

    private static JsonDocument ParseJsonSafe(string? body)
    {
        try
        {
            return JsonDocument.Parse(string.IsNullOrEmpty(body) ? "null" : body);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("null");
        }
    }

    private static string ReadString(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e
        && e.TryGetProperty(name, out JsonElement val)
        && val.ValueKind == JsonValueKind.String
            ? val.GetString() ?? string.Empty
            : string.Empty;

    private static long ReadLong(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e
        && e.TryGetProperty(name, out JsonElement val)
        && val.ValueKind == JsonValueKind.Number
        && val.TryGetInt64(out long num)
            ? num
            : 0;
}
