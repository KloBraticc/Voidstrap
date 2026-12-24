namespace Voidstrap.Models;

public sealed class SavedAccount
{
    public long UserId { get; set; }

    public string Username { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string Note { get; set; } = "";

    public string DatFile { get; set; } = "";

    public bool Pinned { get; set; }

    public bool Expired { get; set; }

    public int Order { get; set; }

    public DateTime AddedUtc { get; set; }

    public DateTime LastUsedUtc { get; set; }
}
