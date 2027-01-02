namespace Voidstrap.Models;

public sealed class RobloxChatUser
{
    public long Id { get; init; }

    public string Name { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;
}
