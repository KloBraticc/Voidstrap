namespace Voidstrap.Models;

public sealed record FriendSuggestion(long Id, string Name, string DisplayName, string? Avatar)
{
    public string Title => DisplayName.Length > 0 ? DisplayName : Name;

    public string Handle => "@" + Name;
}
