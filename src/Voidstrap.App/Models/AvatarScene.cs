namespace Voidstrap.Models;

public sealed class AvatarScene
{
    private readonly AvatarSceneHandle _handle;

    private AvatarScene(AvatarSceneHandle handle, bool complete)
    {
        _handle = handle;
        Complete = complete;
    }

    internal AvatarSceneHandle Handle => _handle;

    public bool Complete { get; }

    internal static AvatarScene? From(nint scene)
    {
        if (scene == 0)
            return null;
        AvatarSceneHandle handle = new();
        handle.Adopt(scene);
        return new AvatarScene(handle, true);
    }

    internal AvatarScene AsIncomplete() => new(_handle, false);
}
