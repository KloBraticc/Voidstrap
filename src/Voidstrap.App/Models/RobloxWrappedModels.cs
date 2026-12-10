using Voidstrap.Integrations;

namespace Voidstrap.Models;

public enum WrappedLoadStatus
{
    Ready,
    NeedsAccount,
    Failed,
}

public sealed class WrappedExperience
{
    public long UniverseId { get; init; }

    public long PlaceId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string CreatorName { get; init; } = string.Empty;

    public string IconUrl { get; init; } = string.Empty;

    public string Genre { get; init; } = string.Empty;

    public int Badges2026 { get; init; }

    public double Hours2026 { get; init; }

    public int Sessions2026 { get; init; }

    public int LikePercent { get; init; }

    public long ActivePlayers { get; init; }

    public long TotalVisits { get; init; }

    public bool IsFavorite { get; init; }

    public bool InContinue { get; init; }

    public string Subtitle { get; init; } = string.Empty;

    public string PrimaryMetric { get; init; } = string.Empty;
}

public sealed class WrappedBadge
{
    public long Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string GameName { get; init; } = string.Empty;

    public long PlaceId { get; init; }

    public double WinRatePercent { get; init; }

    public bool WinRateKnown { get; init; }

    public long AwardedCount { get; init; }

    public DateTimeOffset AwardedUtc { get; init; }

    public string IconUrl { get; init; } = string.Empty;
}

public sealed class WrappedFriend
{
    public long UserId { get; init; }

    public string Username { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string HeadshotUrl { get; init; } = string.Empty;

    public string Nickname { get; init; } = string.Empty;

    public FriendPresenceKind PresenceKind { get; init; }

    public string LastLocation { get; init; } = string.Empty;

    public bool HasRecentChat { get; init; }

    public int ChatMessages { get; init; }

    public int ChatConversations { get; init; }

    public int AffinityScore { get; init; }

    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;
}

public sealed class WrappedGroup
{
    public long GroupId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string RoleName { get; init; } = string.Empty;

    public int Rank { get; init; }

    public long MemberCount { get; init; }

    public bool IsPrimary { get; init; }

    public string IconUrl { get; init; } = string.Empty;
}

public sealed class RobloxWrappedData
{
    public WrappedLoadStatus Status { get; init; }

    public string StatusMessage { get; init; } = string.Empty;

    public bool IsSignedIn { get; init; }

    public bool IsLookupProfile { get; init; }

    public long UserId { get; init; }

    public string Username { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string Bio { get; init; } = string.Empty;

    public DateTimeOffset? AccountCreated { get; init; }

    public int YearsOnRoblox { get; init; }

    public bool Verified { get; init; }

    public bool Premium { get; init; }

    public string AvatarFullUrl { get; init; } = string.Empty;

    public string HeadshotUrl { get; init; } = string.Empty;

    public long FriendsCount { get; init; }

    public long FollowersCount { get; init; }

    public long FollowingCount { get; init; }

    public int Badges2026Count { get; init; }

    public bool Badges2026Capped { get; init; }

    public string PeakBadgeMonth2026 { get; init; } = string.Empty;

    public int PeakBadgeMonthCount { get; init; }

    public int DistinctBadgeGames2026 { get; init; }

    public bool BadgesPrivateOrUnavailable { get; init; }

    public WrappedBadge? RarestBadge2026 { get; init; }

    public List<WrappedExperience> TopExperiences { get; init; } = new();

    public string TopGenre { get; init; } = string.Empty;

    public double TotalHours2026 { get; init; }

    public int TotalSessions2026 { get; init; }

    public int BestStreakDays2026 { get; init; }

    public int DaysPlayed2026 { get; init; }

    public List<WrappedFriend> Squad { get; init; } = new();

    public WrappedFriend? Sidekick { get; init; }

    public int GroupCount { get; init; }

    public WrappedGroup? FeaturedGroup { get; init; }

    public string AvatarRigType { get; init; } = string.Empty;

    public int EquippedAssetsCount { get; init; }

    public int SavedOutfitsCount { get; init; }

    public int Purchases2026Count { get; init; }

    public bool Purchases2026Capped { get; init; }

    public string HeroStatLabel { get; init; } = string.Empty;

    public long HeroStatValue { get; init; }

    public bool HeroStatPlus { get; init; }

    public string HeroStatSubtitle { get; init; } = string.Empty;

    public string HeroStatBadgeText { get; init; } = string.Empty;

    public string DisplayLabel => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;
}
