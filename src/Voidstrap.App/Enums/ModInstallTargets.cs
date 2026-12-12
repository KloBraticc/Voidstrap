namespace Voidstrap.Enums;

[Flags]
public enum ModInstallTargets
{
    None = 0,
    Roblox = 1,
    Studio = 2,
    All = Roblox | Studio,
}
