namespace Voidstrap.Models;

public sealed class RobloxChatMessage
{
    public string Id { get; init; } = string.Empty;

    public long SenderId { get; init; }

    public string Content { get; init; } = string.Empty;

    public DateTimeOffset CreatedUtc { get; init; }

    public bool Moderated { get; init; }
}
