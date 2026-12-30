using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal static partial class ShellNotify
{
    private const int ItemUpdated = 0x00002000;

    private const int AssociationsChanged = 0x08000000;

    private const uint PathsAsUnicode = 0x0005;

    public static void RefreshItem(string path)
    {
        if (!Platform.IsWindows)
            return;
        nint name = Marshal.StringToHGlobalUni(path);
        try
        {
            SHChangeNotify(ItemUpdated, PathsAsUnicode, name, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    public static void RefreshIcons()
    {
        if (Platform.IsWindows)
            SHChangeNotify(AssociationsChanged, 0, 0, 0);
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
