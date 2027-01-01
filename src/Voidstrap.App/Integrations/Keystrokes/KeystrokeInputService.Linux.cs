using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Keystrokes;

internal static partial class KeystrokeInputService
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXi = "libXi.so.6";
    private const string LinuxInputFolder = "/dev/input";
    private const int LinuxPollMilliseconds = 500;
    private const int LinuxRescanMilliseconds = 2000;
    private const int LinuxDeviceLost = 0x38;
    private const int LinuxReadAccess = 4;
    private const int LinuxKeyW = 17;
    private const int LinuxLeftButton = 272;
    private const int XRawKeyPress = 13;
    private const int XRawKeyRelease = 14;
    private const int XRawButtonPress = 15;
    private const int XRawButtonRelease = 16;
    private const int XRawMotion = 17;
    private const int XGenericEvent = 35;

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxInputEvent
    {
        public nint Seconds;
        public nint Microseconds;
        public ushort Type;
        public ushort Code;
        public int Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XIEventMask
    {
        public int DeviceId;
        public int MaskLen;
        public nint Mask;
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenLinux(string path, int flags, int mode);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int CloseLinux(int fd);

    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int AccessLinux(string path, int mode);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static unsafe partial nint ReadLinux(int fd, void* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int PollLinux([In, Out] PollFd[] fds, nuint count, int timeout);

    [LibraryImport(LibX11, EntryPoint = "XOpenDisplay")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport(LibX11, EntryPoint = "XCloseDisplay")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport(LibX11, EntryPoint = "XDefaultRootWindow")]
    private static partial nuint XDefaultRootWindow(nint display);

    [LibraryImport(LibX11, EntryPoint = "XQueryExtension", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int XQueryExtension(nint display, string name, out int opcode, out int firstEvent, out int firstError);

    [LibraryImport(LibX11, EntryPoint = "XConnectionNumber")]
    private static partial int XConnectionNumber(nint display);

    [LibraryImport(LibX11, EntryPoint = "XPending")]
    private static partial int XPending(nint display);

    [LibraryImport(LibX11, EntryPoint = "XNextEvent")]
    private static partial int XNextEvent(nint display, nint ev);

    [LibraryImport(LibX11, EntryPoint = "XGetEventData")]
    private static partial int XGetEventData(nint display, nint cookie);

    [LibraryImport(LibX11, EntryPoint = "XFreeEventData")]
    private static partial void XFreeEventData(nint display, nint cookie);

    [LibraryImport(LibX11, EntryPoint = "XFlush")]
    private static partial int XFlush(nint display);

    [LibraryImport(LibXi, EntryPoint = "XIQueryVersion")]
    private static partial int XIQueryVersion(nint display, ref int major, ref int minor);

    [LibraryImport(LibXi, EntryPoint = "XISelectEvents")]
    private static partial int XISelectEvents(nint display, nuint window, ref XIEventMask masks, int count);

    public static bool LinuxNeedsInputAccess =>
        Voidstrap.Utility.Platform.UsesLinuxHost
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
        && !CanReadLinuxKeyboard();

    // Only asks for permission, closing a device takes the kernel around 15 ms and the settings page would wait for all of them
    private static bool CanReadLinuxKeyboard() =>
        ListLinuxDevices().Any(node => DescribeLinuxDevice(node).Keyboard && AccessLinux(node, LinuxReadAccess) == 0);

    private static void RunLinuxInput(CancellationToken session)
    {
        const string LOG_IDENT = "KeystrokeInputService::RunLinuxInput";

        Dictionary<string, int> devices = new(StringComparer.Ordinal);
        try
        {
            if (!OpenLinuxDevices(devices))
            {
                App.Logger.WriteLine(LOG_IDENT, "No keyboard can be read directly, trying X11 input");
                if (RunX11Input(session))
                    return;
                App.Logger.WriteWarning(LOG_IDENT, "X11 input is not available, waiting for access to the input devices");
            }
            ReadLinuxDevices(devices, session);
        }
        finally
        {
            CloseLinuxDevices(devices);
        }
    }

    private static unsafe void ReadLinuxDevices(Dictionary<string, int> devices, CancellationToken session)
    {
        LinuxInputEvent* events = stackalloc LinuxInputEvent[32];
        PollFd[] polled = BuildPollSet(devices);
        long nextScan = Environment.TickCount64 + LinuxRescanMilliseconds;
        while (!session.IsCancellationRequested)
        {
            if (Environment.TickCount64 >= nextScan)
            {
                nextScan = Environment.TickCount64 + LinuxRescanMilliseconds;
                int known = devices.Count;
                OpenLinuxDevices(devices);
                if (devices.Count != known)
                    polled = BuildPollSet(devices);
            }
            if (polled.Length == 0)
            {
                session.WaitHandle.WaitOne(LinuxRescanMilliseconds);
                continue;
            }
            if (PollLinux(polled, (nuint)polled.Length, LinuxPollMilliseconds) <= 0)
                continue;

            bool lost = false;
            foreach (PollFd device in polled)
            {
                if ((device.Revents & LinuxDeviceLost) != 0)
                {
                    lost = true;
                    CloseLinux(device.Fd);
                    foreach (string path in devices.Where(entry => entry.Value == device.Fd).Select(entry => entry.Key).ToArray())
                        devices.Remove(path);
                }
                else if ((device.Revents & 1) != 0)
                {
                    nint bytes = ReadLinux(device.Fd, events, 32 * sizeof(LinuxInputEvent));
                    for (int i = 0; i < bytes / sizeof(LinuxInputEvent); i++)
                        ReadLinuxEvent(events[i], session);
                }
            }
            if (lost)
            {
                ReleaseAll();
                polled = BuildPollSet(devices);
            }
        }
    }

    private static void ReadLinuxEvent(in LinuxInputEvent input, CancellationToken session)
    {
        switch (input.Type)
        {
            case 0 when input.Code == 3:
                ReleaseAll();
                break;
            case 1:
                Report(input.Code, KeystrokeKeyNames.FromLinuxCode(input.Code), input.Value != 0, session);
                break;
            case 2 when input.Code == 0:
                AddMouseMotion(input.Value, 0);
                break;
            case 2 when input.Code == 1:
                AddMouseMotion(0, input.Value);
                break;
        }
    }

    private static string[] ListLinuxDevices()
    {
        const string LOG_IDENT = "KeystrokeInputService::ListLinuxDevices";

        try
        {
            return Directory.Exists(LinuxInputFolder) ? Directory.GetFiles(LinuxInputFolder, "event*") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The input devices could not be listed: " + ex.Message);
            return [];
        }
    }

    private static bool OpenLinuxDevices(Dictionary<string, int> devices)
    {
        bool keyboard = false;
        foreach (string node in ListLinuxDevices())
        {
            (bool isKeyboard, bool isMouse) = DescribeLinuxDevice(node);
            if (!isKeyboard && !isMouse)
                continue;
            if (!devices.ContainsKey(node))
            {
                int fd = OpenLinux(node, Voidstrap.Core.UnixSystem.OpenNonBlocking | Voidstrap.Core.UnixSystem.OpenCloseOnExec, 0);
                if (fd < 0)
                    continue;
                devices[node] = fd;
            }
            keyboard |= isKeyboard;
        }
        return keyboard;
    }

    private static (bool Keyboard, bool Mouse) DescribeLinuxDevice(string node)
    {
        try
        {
            string[] words = File.ReadAllText($"/sys/class/input/{Path.GetFileName(node)}/device/capabilities/key").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return (HasLinuxKey(words, LinuxKeyW), HasLinuxKey(words, LinuxLeftButton));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (true, true);
        }
    }

    private static bool HasLinuxKey(string[] words, int key)
    {
        int index = words.Length - 1 - key / 64;
        return index >= 0
            && ulong.TryParse(words[index], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong bits)
            && (bits >> key % 64 & 1) != 0;
    }

    private static void CloseLinuxDevices(Dictionary<string, int> devices)
    {
        foreach (int fd in devices.Values)
            CloseLinux(fd);
        devices.Clear();
    }

    private static PollFd[] BuildPollSet(Dictionary<string, int> devices) =>
        devices.Values.Select(static fd => new PollFd { Fd = fd, Events = 1 }).ToArray();

    private static bool RunX11Input(CancellationToken session)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return false;

        nint display = 0;
        try
        {
            display = XOpenDisplay(0);
            if (display == 0 || !SelectX11Input(display, out int opcode))
                return false;
            ReadX11Input(display, opcode, session);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (display != 0)
                XCloseDisplay(display);
        }
    }

    private static unsafe bool SelectX11Input(nint display, out int opcode)
    {
        int major = 2;
        int minor = 0;
        if (XQueryExtension(display, "XInputExtension", out opcode, out _, out _) == 0 || XIQueryVersion(display, ref major, ref minor) != 0)
            return false;

        byte* bits = stackalloc byte[3];
        new Span<byte>(bits, 3).Clear();
        for (int raw = XRawKeyPress; raw <= XRawMotion; raw++)
            bits[raw >> 3] |= (byte)(1 << (raw & 7));
        XIEventMask mask = new() { DeviceId = 1, MaskLen = 3, Mask = (nint)bits };
        if (XISelectEvents(display, XDefaultRootWindow(display), ref mask, 1) != 0)
            return false;
        XFlush(display);
        return true;
    }

    private static unsafe void ReadX11Input(nint display, int opcode, CancellationToken session)
    {
        byte* ev = stackalloc byte[192];
        PollFd[] connection = [new PollFd { Fd = XConnectionNumber(display), Events = 1 }];
        while (!session.IsCancellationRequested)
        {
            if (XPending(display) == 0)
            {
                connection[0].Revents = 0;
                PollLinux(connection, 1, LinuxPollMilliseconds);
                continue;
            }

            XNextEvent(display, (nint)ev);
            if (*(int*)ev != XGenericEvent || *(int*)(ev + 32) != opcode || XGetEventData(display, (nint)ev) == 0)
                continue;
            try
            {
                nint data = *(nint*)(ev + 48);
                if (data != 0)
                    ReadX11Event(*(int*)(ev + 36), data, session);
            }
            finally
            {
                XFreeEventData(display, (nint)ev);
            }
        }
    }

    private static void ReadX11Event(int type, nint data, CancellationToken session)
    {
        int detail = Marshal.ReadInt32(data, 56);
        int code = type switch
        {
            XRawKeyPress or XRawKeyRelease when detail >= 8 => detail - 8,
            XRawButtonPress or XRawButtonRelease => detail switch
            {
                1 => 272,
                2 => 274,
                3 => 273,
                8 => 275,
                9 => 276,
                _ => 0,
            },
            _ => 0,
        };
        if (type == XRawMotion)
            ReadX11Motion(data);
        else if (code != 0)
            Report(code, KeystrokeKeyNames.FromLinuxCode(code), type is XRawKeyPress or XRawButtonPress, session);
    }

    private static void ReadX11Motion(nint data)
    {
        int maskLength = Marshal.ReadInt32(data, 64);
        nint mask = Marshal.ReadIntPtr(data, 72);
        nint values = Marshal.ReadIntPtr(data, 88);
        if (maskLength <= 0 || mask == 0 || values == 0)
            return;

        int axes = Marshal.ReadByte(mask);
        bool hasX = (axes & 1) != 0;
        bool hasY = (axes & 2) != 0;
        int x = hasX ? (int)BitConverter.Int64BitsToDouble(Marshal.ReadInt64(values)) : 0;
        int y = hasY ? (int)BitConverter.Int64BitsToDouble(Marshal.ReadInt64(values, hasX ? 8 : 0)) : 0;
        AddMouseMotion(x, y);
    }
}
