using Voidstrap.Models.Attributes;

namespace Voidstrap.Enums;

public enum LauncherUiMode
{
    [EnumName(FromTranslation = "LauncherChoice.Native.Title")]
    Native,
    [EnumName(FromTranslation = "LauncherChoice.GameClient.Title")]
    GameClient
}
