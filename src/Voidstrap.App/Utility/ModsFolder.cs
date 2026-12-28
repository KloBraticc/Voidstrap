namespace Voidstrap.Utility;

internal static class ModsFolder
{
    // Everything that lists or changes the mods folder takes turns, so a launch never picks up half written files
    public static readonly SemaphoreSlim Gate = new(1, 1);
}
