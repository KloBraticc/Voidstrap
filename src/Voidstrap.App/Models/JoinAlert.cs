namespace Voidstrap.Models;

public sealed class JoinAlert
{
    public long UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Seen { get; set; }

    public long UniverseId { get; set; }

    public string GameId { get; set; } = string.Empty;

    public long InGameAt { get; set; }
}
