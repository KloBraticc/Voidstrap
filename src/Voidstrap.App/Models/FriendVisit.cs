namespace Voidstrap.Models;

public sealed record FriendVisit
{
    public long UserId { get; init; }

    public long UniverseId { get; init; }

    public DateTime StartedUtc { get; init; }

    public DateTime LastSeenUtc { get; init; }
}
