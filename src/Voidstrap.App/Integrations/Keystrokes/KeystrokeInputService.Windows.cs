using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Voidstrap.Integrations.Keystrokes;

internal static partial class KeystrokeInputService
{
    private const int RawInputMessage = 0x00FF;
    private const uint RawInputData = 0x10000003;
    private const uint RawInputRemove = 0x1;
    private const uint RawInputInBackground = 0x100;
    private const uint RawMouseType = 0;
    private const uint RawKeyboardType = 1;
    private const int SwapButtonsMetric = 23;
    private const int HeldCheckMilliseconds = 500;

    private static readonly (ushort Down, ushort Up, int Code)[] RawButtons =
    [
        (0x001, 0x002, 0x01),
        (0x004, 0x008, 0x02),
        (0x010, 0x020, 0x04),
        (0x040, 0x080, 0x05),
        (0x100, 0x200, 0x06),
    ];

    private static CancellationToken _windowsSession;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint Parameter;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(4)] public ushort ButtonFlags;
        [FieldOffset(12)] public int DeltaX;
        [FieldOffset(16)] public int DeltaY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VirtualKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool RegisterRawInputDevices(RawInputDevice* devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputData(nint input, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int virtualKey);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    private static void RunWindowsInput(CancellationToken session)
    {
        const string LOG_IDENT = "KeystrokeInputService::RunWindowsInput";

        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        _windowsSession = session;
        using HwndSource source = new(new HwndSourceParameters("Voidstrap key input") { ParentWindow = new IntPtr(-3) });
        source.AddHook(OnWindowsMessage);
        DispatcherTimer heldCheck = new(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(HeldCheckMilliseconds) };
        heldCheck.Tick += OnHeldCheck;
        try
        {
            if (!RegisterRawInput(RawInputInBackground, source.Handle))
            {
                App.Logger.WriteLine(LOG_IDENT, "Windows refused the key input registration, error " + Marshal.GetLastPInvokeError());
                return;
            }
            heldCheck.Start();
            using CancellationTokenRegistration stop = session.Register(() => dispatcher.BeginInvokeShutdown(DispatcherPriority.Send));
            Dispatcher.Run();
        }
        finally
        {
            heldCheck.Stop();
            heldCheck.Tick -= OnHeldCheck;
            RegisterRawInput(RawInputRemove, 0);
            source.RemoveHook(OnWindowsMessage);
        }
    }

    private static unsafe bool RegisterRawInput(uint flags, nint target)
    {
        RawInputDevice* devices = stackalloc RawInputDevice[2];
        devices[0] = new() { UsagePage = 1, Usage = 2, Flags = flags, Target = target };
        devices[1] = new() { UsagePage = 1, Usage = 6, Flags = flags, Target = target };
        return RegisterRawInputDevices(devices, 2, (uint)sizeof(RawInputDevice));
    }

    private static void OnHeldCheck(object? sender, EventArgs e) => ReleaseWhere(static code => GetAsyncKeyState(code & 0xFF) >= 0);

    private static unsafe nint OnWindowsMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != RawInputMessage)
            return 0;

        uint headerSize = (uint)sizeof(RawInputHeader);
        uint size = headerSize + (uint)sizeof(RawMouse);
        byte* buffer = stackalloc byte[(int)size];
        uint read = GetRawInputData(lParam, RawInputData, buffer, ref size, headerSize);
        if (read == uint.MaxValue || read <= headerSize)
            return 0;

        switch (((RawInputHeader*)buffer)->Type)
        {
            case RawMouseType:
                ReadRawMouse(*(RawMouse*)(buffer + headerSize));
                break;
            case RawKeyboardType:
                ReadRawKeyboard(*(RawKeyboard*)(buffer + headerSize));
                break;
        }
        return 0;
    }

    private static void ReadRawMouse(in RawMouse mouse)
    {
        if ((mouse.Flags & 1) == 0)
            AddMouseMotion(mouse.DeltaX, mouse.DeltaY);
        if (mouse.ButtonFlags == 0)
            return;

        foreach ((ushort down, ushort up, int code) in RawButtons)
        {
            if ((mouse.ButtonFlags & down) != 0)
                Report(code, WindowsButtonName(code), true, _windowsSession);
            if ((mouse.ButtonFlags & up) != 0)
                Report(code, WindowsButtonName(code), false, _windowsSession);
        }
    }

    private static string? WindowsButtonName(int code) =>
        code switch
        {
            0x01 or 0x02 => code == 0x01 == (GetSystemMetrics(SwapButtonsMetric) == 0) ? KeystrokeKeyNames.LeftMouse : KeystrokeKeyNames.RightMouse,
            0x04 => KeystrokeKeyNames.MiddleMouse,
            0x05 => KeystrokeKeyNames.BackMouse,
            0x06 => KeystrokeKeyNames.ForwardMouse,
            _ => null,
        };

    private static void ReadRawKeyboard(in RawKeyboard keyboard)
    {
        if (keyboard.VirtualKey is 0 or >= 0xFF)
            return;
        int code = keyboard.VirtualKey | (keyboard.MakeCode & 0xFF) << 8 | (keyboard.Flags & 2) << 15;
        Report(code, KeystrokeKeyNames.FromVirtualKey(keyboard.VirtualKey), (keyboard.Flags & 1) == 0, _windowsSession);
    }
}
