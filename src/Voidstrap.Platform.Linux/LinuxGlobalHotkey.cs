using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public sealed partial class LinuxGlobalHotkey : IDisposable
{
    private const string X11 = "libX11.so.6";
    private const int KeyEventType = 1;
    private const int ListenMilliseconds = 5000;
    private const int ReleaseMilliseconds = 50;
    private static readonly nuint EviocSetMask = HostSystem.IsFreeBSD ? 0x80104593U : 0x40104593U;
    private static readonly ConcurrentDictionary<nint, LinuxGlobalHotkey> Instances = new();
    private readonly object _displayLock = new();
    private readonly int[] _wake = [-1, -1];
    private readonly Action _pressed;
    private nint _display;
    private readonly nint _root;
    private readonly int _key;
    private readonly uint[] _masks;
    private readonly uint _modifiers;
    private Task? _pump;
    private volatile bool _disposed;
    private bool _failed;

    private LinuxGlobalHotkey(uint modifiers, uint key, Action pressed)
    {
        _pressed = pressed;
        _modifiers = modifiers;
        _masks = [];
        if (!HostSystem.UsesLinuxHost || !LinuxWindowInterop.IsAvailable)
            return;
        _display = XOpenDisplay(0);
        if (_display == 0)
            return;
        _root = XDefaultRootWindow(_display);
        _key = XKeysymToKeycode(_display, KeySym(key));
        uint mask = ((modifiers & 1) != 0 ? 8u : 0) | ((modifiers & 2) != 0 ? 4u : 0)
            | ((modifiers & 4) != 0 ? 1u : 0) | ((modifiers & 8) != 0 ? 64u : 0);
        HashSet<uint> variants = [0, 2];
        nint map = XGetModifierMapping(_display);
        if (map != 0)
        {
            ModifierMap mapping = Marshal.PtrToStructure<ModifierMap>(map);
            foreach (nuint symbol in new nuint[] { 0xFF7F, 0xFF14 })
            {
                byte code = XKeysymToKeycode(_display, symbol);
                for (int slot = 0; slot < 8 && code != 0; slot++)
                    for (int i = 0; i < mapping.Count; i++)
                        if (Marshal.ReadByte(mapping.Keys, slot * mapping.Count + i) == code)
                            foreach (uint existing in variants.ToArray())
                                variants.Add(existing | (1u << slot));
            }
            XFreeModifiermap(map);
        }
        _masks = variants.Select(value => value | mask).Distinct().ToArray();
        Instances[_display] = this;
        LinuxWindowInterop.KeepIgnoringXErrors();
        if (_key == 0)
            return;
        foreach (uint variant in _masks)
            XGrabKey(_display, _key, variant, _root, false, 1, 1);
        XSync(_display, false);
        IsRegistered = !_failed;
        if (IsRegistered)
        {
            XkbSetDetectableAutoRepeat(_display, true, out _);
            _ = Pipe(_wake, Voidstrap.Core.UnixSystem.OpenCloseOnExec);
            _pump = Task.Factory.StartNew(Pump, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && _key > 8)
                NativeKeys.Add(this);
        }
    }

    public bool IsRegistered { get; }

    public static LinuxGlobalHotkey? Register(uint modifiers, uint key, Action pressed)
    {
        LinuxGlobalHotkey hotkey = new(modifiers, key, pressed);
        if (hotkey.IsRegistered)
            return hotkey;
        hotkey.Dispose();
        return null;
    }

    public static string? FindPlasmaOwner(uint modifiers, uint key)
    {
        uint code = QtKey(key);
        if (code == 0)
            return null;
        code |= ((modifiers & 1) != 0 ? 0x08000000u : 0) | ((modifiers & 2) != 0 ? 0x04000000u : 0)
            | ((modifiers & 4) != 0 ? 0x02000000u : 0) | ((modifiers & 8) != 0 ? 0x10000000u : 0);
        try
        {
            string? reply = CallPlasma("globalShortcutsByKey", "(ai)(i)", "4", code.ToString(CultureInfo.InvariantCulture), "0", "0", "0", "0");
            if (reply is null)
                return null;
            using JsonDocument document = JsonDocument.Parse(reply);
            JsonElement owners = document.RootElement.GetProperty("data")[0];
            return owners.GetArrayLength() == 0 ? null : owners[0][1].GetString() + " (" + owners[0][3].GetString() + ")";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    public static void PausePlasmaShortcuts(bool pause)
    {
        if (_plasmaPaused == pause)
            return;
        _plasmaPaused = pause;
        AppDomain.CurrentDomain.ProcessExit -= ResumePlasmaShortcuts;
        if (pause)
            AppDomain.CurrentDomain.ProcessExit += ResumePlasmaShortcuts;
        if (UsesPlasma)
            _plasmaCalls = _plasmaCalls.ContinueWith(_ => BlockPlasmaShortcuts(pause), TaskScheduler.Default);
    }

    public static void RestorePlasmaShortcuts()
    {
        if (UsesPlasma && File.Exists(PlasmaPauseMarker))
            BlockPlasmaShortcuts(false);
    }

    private const int PlasmaExitWaitMilliseconds = 3000;

    private static bool _plasmaPaused;

    private static Task _plasmaCalls = Task.CompletedTask;

    private static bool UsesPlasma =>
        HostSystem.UsesLinuxHost
        && (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Contains("KDE", StringComparison.OrdinalIgnoreCase);

    private static string PlasmaPauseMarker =>
        Path.Combine(LinuxFlatpakHost.GetHostXdgDirectory("XDG_STATE_HOME", ".local", "state"), "voidstrap", "plasma-shortcuts-paused");

    private static void ResumePlasmaShortcuts(object? sender, EventArgs e)
    {
        PausePlasmaShortcuts(false);
        _plasmaCalls.Wait(PlasmaExitWaitMilliseconds);
    }

    private static void BlockPlasmaShortcuts(bool block)
    {
        try
        {
            string marker = PlasmaPauseMarker;
            if (block)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, string.Empty);
            }
            if (CallPlasma("blockGlobalShortcuts", "b", block ? "true" : "false") is not null && !block)
                File.Delete(marker);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string? CallPlasma(string method, params string[] arguments)
    {
        if (!UsesPlasma)
            return null;
        return LinuxX11CompositorController.RunHostOutput(new SystemProcessService(), "busctl",
            ["--user", "--json=short", "call", "org.kde.kglobalaccel", "/kglobalaccel", "org.kde.KGlobalAccel", method, .. arguments]);
    }

    internal static void ObserveError(nint display)
    {
        if (Instances.TryGetValue(display, out LinuxGlobalHotkey? instance))
            instance._failed = true;
    }

    private void Pump()
    {
        try
        {
            Listen();
        }
        finally
        {
            CloseDisplay();
            _ = Close(_wake[0]);
        }
    }

    private void Notify()
    {
        if (_disposed)
            return;
        try
        {
            _pressed();
        }
        catch (Exception)
        {
        }
    }

    private void Listen()
    {
        bool down = false;
        PollDescriptor[] sources = [new() { File = XConnectionNumber(_display), Events = 1 }, new() { File = _wake[0] }];
        while (!_disposed)
        {
            if (XPending(_display) == 0)
            {
                PollMany(sources, (nuint)sources.Length, down ? ReleaseMilliseconds : ListenMilliseconds);
                // The release goes missing when the shortcut itself moves the keyboard to another window
                if (down && XPending(_display) == 0 && !IsKeyHeld())
                    down = false;
                continue;
            }
            XNextEvent(_display, out KeyEvent item);
            if (item.KeyCode != _key)
                continue;
            if (item.Type == 3)
            {
                if (XPending(_display) > 0)
                {
                    XPeekEvent(_display, out KeyEvent next);
                    if (next.Type == 2 && next.KeyCode == item.KeyCode && next.Time == item.Time)
                    {
                        XNextEvent(_display, out _);
                        continue;
                    }
                }
                down = false;
                continue;
            }
            if (item.Type != 2 || down)
                continue;
            down = true;
            Notify();
        }
    }

    private bool IsKeyHeld()
    {
        byte[] keys = new byte[32];
        XQueryKeymap(_display, keys);
        return (keys[_key / 8] & (1 << (_key % 8))) != 0;
    }

    // Shortcuts pressed in native Wayland windows never reach X11. All shortcuts share these open devices, because
    // opening and closing every input device of the PC takes the kernel up to a quarter of a second.
    private static class NativeKeys
    {
        private const int KeepOpenMilliseconds = 10000;
        private const int RescanMilliseconds = 5000;
        private const int WaitMilliseconds = 1000;
        private static readonly object Gate = new();
        private static readonly List<LinuxGlobalHotkey> Hotkeys = [];
        private static bool _running;

        public static void Add(LinuxGlobalHotkey hotkey)
        {
            lock (Gate)
            {
                Hotkeys.Add(hotkey);
                if (_running)
                    return;
                _running = true;
            }
            new Thread(Run) { IsBackground = true, Name = "Voidstrap native shortcuts" }.Start();
        }

        public static void Remove(LinuxGlobalHotkey hotkey)
        {
            lock (Gate)
                Hotkeys.Remove(hotkey);
        }

        private static bool TryStop(long lastUsed)
        {
            lock (Gate)
            {
                if (Hotkeys.Count > 0 || Environment.TickCount64 - lastUsed < KeepOpenMilliseconds)
                    return false;
                _running = false;
                return true;
            }
        }

        private static LinuxGlobalHotkey[] Current()
        {
            lock (Gate)
                return Hotkeys.ToArray();
        }

        private static void Run()
        {
            Dictionary<string, int> devices = new(StringComparer.Ordinal);
            HashSet<int> held = [];
            byte[] buffer = new byte[24 * 64];
            long nextScan = 0;
            long lastUsed = Environment.TickCount64;
            try
            {
                while (true)
                {
                    if (Current().Length > 0)
                        lastUsed = Environment.TickCount64;
                    else if (TryStop(lastUsed))
                        return;
                    if (Environment.TickCount64 >= nextScan)
                    {
                        nextScan = Environment.TickCount64 + RescanMilliseconds;
                        OpenNewDevices(devices);
                    }
                    if (devices.Count == 0)
                    {
                        Thread.Sleep(WaitMilliseconds);
                        continue;
                    }
                    PollDescriptor[] descriptors = devices.Values.Select(file => new PollDescriptor { File = file, Events = 1 }).ToArray();
                    if (PollMany(descriptors, (nuint)descriptors.Length, WaitMilliseconds) <= 0)
                        continue;
                    foreach (PollDescriptor descriptor in descriptors)
                    {
                        if ((descriptor.Returned & 1) != 0)
                        {
                            long count = Read(descriptor.File, buffer, (nuint)buffer.Length);
                            for (int offset = 0; offset + 24 <= count; offset += 24)
                                Receive(buffer, offset, held);
                        }
                        else if ((descriptor.Returned & 0x18) != 0)
                        {
                            string node = devices.First(pair => pair.Value == descriptor.File).Key;
                            Close(descriptor.File);
                            devices.Remove(node);
                        }
                    }
                }
            }
            catch (Exception)
            {
                lock (Gate)
                    _running = false;
            }
            finally
            {
                foreach (int file in devices.Values)
                    Close(file);
            }
        }

        private static void OpenNewDevices(Dictionary<string, int> devices)
        {
            try
            {
                foreach (string node in Directory.GetFiles("/dev/input", "event*"))
                {
                    if (devices.ContainsKey(node))
                        continue;
                    int opened = Open(node, Voidstrap.Core.UnixSystem.OpenNonBlocking | Voidstrap.Core.UnixSystem.OpenCloseOnExec, 0);
                    if (opened < 0)
                        continue;
                    ReceiveKeysOnly(opened);
                    devices[node] = opened;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        private static void Receive(byte[] buffer, int offset, HashSet<int> held)
        {
            if (BitConverter.ToUInt16(buffer, offset + 16) != KeyEventType)
                return;
            int code = BitConverter.ToUInt16(buffer, offset + 18);
            int value = BitConverter.ToInt32(buffer, offset + 20);
            if (value == 0)
            {
                held.Remove(code);
                return;
            }
            if (value != 1 || !held.Add(code))
                return;
            LinuxGlobalHotkey[] pressed = Array.FindAll(Current(), hotkey => hotkey._key - 8 == code && hotkey.ModifiersHeld(held));
            if (pressed.Length == 0 || !LinuxWindowInterop.IsNativeWindowActive())
                return;
            foreach (LinuxGlobalHotkey hotkey in pressed)
                hotkey.Notify();
        }
    }

    private static unsafe void ReceiveKeysOnly(int device)
    {
        ulong types = 1UL << KeyEventType;
        EventMask mask = new() { Size = sizeof(ulong), Codes = (ulong)&types };
        _ = SetEventMask(device, EviocSetMask, ref mask);
    }

    private bool ModifiersHeld(HashSet<int> held)
    {
        bool alt = held.Contains(56) || held.Contains(100);
        bool control = held.Contains(29) || held.Contains(97);
        bool shift = held.Contains(42) || held.Contains(54);
        bool super = held.Contains(125) || held.Contains(126);
        return alt == ((_modifiers & 1) != 0) && control == ((_modifiers & 2) != 0)
            && shift == ((_modifiers & 4) != 0) && super == ((_modifiers & 8) != 0);
    }

    // The thread that listens closes the connection by itself, waiting for it here froze the window for half a second
    public void Dispose()
    {
        if (_disposed)
            return;
        NativeKeys.Remove(this);
        lock (_displayLock)
        {
            if (_display != 0)
            {
                foreach (uint mask in _masks)
                    if (_key != 0)
                        XUngrabKey(_display, _key, mask, _root);
                XSync(_display, false);
            }
            _disposed = true;
        }
        if (_pump is null)
            CloseDisplay();
        else
            _ = Close(_wake[1]);
        GC.SuppressFinalize(this);
    }

    private void CloseDisplay()
    {
        lock (_displayLock)
        {
            if (_display == 0)
                return;
            Instances.TryRemove(_display, out _);
            XCloseDisplay(_display);
            _display = 0;
        }
    }

    public static ushort GetKeyCode(uint key)
    {
        nuint symbol = KeySym(key);
        if (symbol == 0)
            return 0;
        try
        {
            nint display = XOpenDisplay(0);
            if (display == 0)
                return 0;
            byte code = XKeysymToKeycode(display, symbol);
            XCloseDisplay(display);
            return code > 8 ? (ushort)(code - 8) : (ushort)0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    private static uint QtKey(uint key) => key switch
    {
        >= 0x41 and <= 0x5A => key,
        >= 0x70 and <= 0x87 => 0x01000030 + key - 0x70,
        >= 0x60 and <= 0x69 => 0x20000030 + key - 0x60,
        0x08 => 0x01000003, 0x09 => 0x01000001, 0x0D => 0x01000004, 0x1B => 0x01000000,
        0x21 => 0x01000016, 0x22 => 0x01000017, 0x23 => 0x01000011,
        0x24 => 0x01000010, 0x25 => 0x01000012, 0x26 => 0x01000013, 0x27 => 0x01000014,
        0x28 => 0x01000015, 0x2D => 0x01000006, 0x2E => 0x01000007,
        _ => (uint)KeySym(key)
    };

    private static nuint KeySym(uint key) => key switch
    {
        >= 0x41 and <= 0x5A => key + 32,
        >= 0x30 and <= 0x39 => key,
        >= 0x70 and <= 0x87 => 0xFFBE + key - 0x70,
        >= 0x60 and <= 0x69 => 0xFFB0 + key - 0x60,
        0x08 => 0xFF08, 0x09 => 0xFF09, 0x0D => 0xFF0D, 0x1B => 0xFF1B,
        0x20 => 0x20, 0x21 => 0xFF55, 0x22 => 0xFF56, 0x23 => 0xFF57,
        0x24 => 0xFF50, 0x25 => 0xFF51, 0x26 => 0xFF52, 0x27 => 0xFF53,
        0x28 => 0xFF54, 0x2D => 0xFF63, 0x2E => 0xFFFF,
        0xBA => 0x3B, 0xBB => 0x3D, 0xBC => 0x2C, 0xBD => 0x2D,
        0xBE => 0x2E, 0xBF => 0x2F, 0xC0 => 0x60, 0xDB => 0x5B,
        0xDC => 0x5C, 0xDD => 0x5D, 0xDE => 0x27, 0xE2 => 0x3C,
        _ => 0
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct ModifierMap { public int Count; public nint Keys; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor { public int File; public short Events; public short Returned; }
    [StructLayout(LayoutKind.Sequential)]
    private struct EventMask { public uint Type; public uint Size; public ulong Codes; }
    [StructLayout(LayoutKind.Sequential, Size = 192)]
    private struct KeyEvent
    {
        public int Type;
        public nuint Serial;
        public int Sent;
        public nint Display;
        public nuint Window;
        public nuint Root;
        public nuint Subwindow;
        public nuint Time;
        public int X;
        public int Y;
        public int RootX;
        public int RootY;
        public uint State;
        public uint KeyCode;
    }

    [LibraryImport(X11)] private static partial nint XOpenDisplay(nint name);
    [LibraryImport(X11)] private static partial int XCloseDisplay(nint display);
    [LibraryImport(X11)] private static partial nint XDefaultRootWindow(nint display);
    [LibraryImport(X11)] private static partial byte XKeysymToKeycode(nint display, nuint symbol);
    [LibraryImport(X11)] private static partial nint XGetModifierMapping(nint display);
    [LibraryImport(X11)] private static partial int XFreeModifiermap(nint map);
    [LibraryImport(X11)] private static partial int XGrabKey(nint display, int key, uint modifiers, nint window, [MarshalAs(UnmanagedType.Bool)] bool owner, int pointer, int keyboard);
    [LibraryImport(X11)] private static partial int XUngrabKey(nint display, int key, uint modifiers, nint window);
    [LibraryImport(X11)] private static partial int XSync(nint display, [MarshalAs(UnmanagedType.Bool)] bool discard);
    [LibraryImport(X11)] private static partial int XPending(nint display);
    [LibraryImport(X11)] private static partial int XPeekEvent(nint display, out KeyEvent item);
    [LibraryImport(X11)] private static partial int XNextEvent(nint display, out KeyEvent item);
    [LibraryImport(X11)] private static partial int XQueryKeymap(nint display, [Out] byte[] keys);
    [LibraryImport(X11)] private static partial int XConnectionNumber(nint display);
    [LibraryImport(X11)] private static partial int XkbSetDetectableAutoRepeat(nint display, [MarshalAs(UnmanagedType.Bool)] bool enabled, out int supported);
    [LibraryImport("libc", EntryPoint = "poll")] private static partial int PollMany([In, Out] PollDescriptor[] descriptors, nuint count, int timeout);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)] private static partial int Open(string path, int flags, int mode);
    [LibraryImport("libc", EntryPoint = "read")] private static partial long Read(int file, [Out] byte[] buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int Close(int file);
    [LibraryImport("libc", EntryPoint = "ioctl")] private static partial int SetEventMask(int file, nuint request, ref EventMask mask);
    [LibraryImport("libc", EntryPoint = "pipe2")] private static partial int Pipe([Out] int[] ends, int flags);
}
