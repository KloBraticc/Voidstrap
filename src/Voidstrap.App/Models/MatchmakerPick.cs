namespace Voidstrap.Models;

internal sealed class MatchmakerPick
{
    public string JobId { get; set; } = "";

    public string City { get; set; } = "";

    public int PingMs { get; set; }

    public bool MeetsGoal { get; set; }
}
