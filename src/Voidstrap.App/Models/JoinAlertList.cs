namespace Voidstrap.Models;

public sealed class JoinAlertList
{
    public long CheckedAt { get; set; }

    public List<JoinAlert> Users { get; set; } = [];
}
