namespace Voidstrap.Models;

public sealed record PrivateServerMember(long Id, string Name, string DisplayName, string? Avatar = null)
{
    public string Label => DisplayName.Length > 0 && !string.Equals(DisplayName, Name, StringComparison.Ordinal) ? $"{DisplayName} (@{Name})" : "@" + Name;
}

public sealed record PrivateServerSettings
{
    public long Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public bool Active { get; init; }

    public string Link { get; init; } = string.Empty;

    public bool FriendsAllowed { get; init; }

    public bool ClanAllowed { get; init; }

    public long? EnemyClanId { get; init; }

    public List<PrivateServerMember> Users { get; init; } = [];

    public bool RenewActive { get; init; }

    public bool Expired { get; init; }

    public DateTime? Expires { get; init; }

    public long Price { get; init; }
}
