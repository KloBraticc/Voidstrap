namespace Voidstrap.Models;

internal enum UserProfileState
{
    Ready,
    NotFound,
    Unavailable,
}

internal enum ProfileFriendship
{
    Unknown,
    None,
    Friends,
    RequestSent,
    RequestReceived,
    Self,
}

internal enum ProfilePeopleKind
{
    Friends,
    Followers,
    Following,
}

internal sealed class UserProfileInfo
{
    public long UserId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public DateTimeOffset? Created { get; init; }

    public bool Verified { get; init; }

    public bool Premium { get; init; }

    public bool Banned { get; init; }

    public long? Friends { get; init; }

    public long? Followers { get; init; }

    public long? Following { get; init; }

    public long MutualFriends { get; init; }

    public long BackgroundAssetId { get; init; }

    public ProfileFriendship Friendship { get; init; }
}
