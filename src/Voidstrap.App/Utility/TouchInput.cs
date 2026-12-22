using System;
using System.Linq;
using Windows.Win32;
using Windows.Win32.UI.Input.Pointer;

namespace Voidstrap.Utility;

internal static class TouchInput
{
    internal static void SelectStack()
    {
        if (OperatingSystem.IsWindows() && !HasTouchHardware())
            AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", true);
    }

    private static bool HasTouchHardware()
    {
        uint count = 0;
        if (!PInvoke.GetPointerDevices(ref count, null) || count == 0)
            return false;
        POINTER_DEVICE_INFO[] devices = new POINTER_DEVICE_INFO[count];
        return !PInvoke.GetPointerDevices(ref count, devices)
            || devices.Any(device => !device.productString.ToString().Contains("VIRTUAL_DIGITIZER", StringComparison.Ordinal));
    }
}
