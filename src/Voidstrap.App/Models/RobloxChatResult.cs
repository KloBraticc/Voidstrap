namespace Voidstrap.Models;

public sealed class RobloxChatResult<T>
{
    public RobloxChatStatus Status { get; init; }

    public T? Value { get; init; }

    public string? Cursor { get; init; }

    public static RobloxChatResult<T> Fail(RobloxChatStatus status) => new() { Status = status };
}
