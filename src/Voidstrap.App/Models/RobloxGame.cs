namespace Voidstrap.Models;

public sealed record RobloxGame(long PlaceId, long UniverseId, string Name, string Creator, long Players, long UpVotes, long DownVotes)
{
    public int Rating => UpVotes + DownVotes > 0 ? (int)(UpVotes * 100 / (UpVotes + DownVotes)) : -1;
}
