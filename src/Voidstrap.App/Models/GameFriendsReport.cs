namespace Voidstrap.Models;

public sealed class GameFriendsReport
{
    public GameFriendsStatus Status { get; init; }

    public bool Complete { get; init; }

    public bool ActivityComplete { get; init; }

    public bool Waiting { get; init; }

    public IReadOnlyList<GameFriend> Recent { get; init; } = [];

    public IReadOnlyList<GameFriend> Previous { get; init; } = [];

    public IReadOnlyList<GameFriendActivity> Activity { get; init; } = [];
}
