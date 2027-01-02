namespace Voidstrap.Models;

public sealed class RobloxConversation
{
    public string Id { get; init; } = string.Empty;

    public bool IsGroup { get; init; }

    public string Name { get; init; } = string.Empty;

    public List<long> ParticipantIds { get; init; } = [];

    public RobloxChatMessage? LastMessage { get; init; }

    public int Unread { get; init; }

    public DateTimeOffset UpdatedUtc { get; init; }

    public long PartnerOf(long userId) => ParticipantIds.Find(id => id != userId);
}
