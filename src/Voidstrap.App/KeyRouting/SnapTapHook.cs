using System.Runtime;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.Overlays;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Voidstrap.KeyRouting;

public static unsafe partial class SnapTapHook
{
    private sealed class Session
    {
        public readonly ManualResetEvent StopEvent = new(false);

        public Thread? Worker;

        public volatile uint ThreadId;
    }

    private sealed record Config(List<int[]> Groups, OpposingKeyPriority Priority);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public uint Type;
        public KeybdInput Ki;
        private readonly ulong _unionPadding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    private const string LOG_IDENT = "SnapTap";
    private const string MutexName = "Local\\VoidstrapSnapTap";
    private const uint StopMessage = 0x8000 + 0x5354;
    private const uint TimerMessage = 0x0113;
    private const uint CheckIntervalMs = 1000;
    private const uint EventSystemForeground = 3;
    private const uint WinEventOutOfContext = 0;
    private const uint SlashScanCode = 0x35;
    private const uint LlkhfExtended = 0x01;
    private const uint LlkhfInjected = 0x10;
    private const uint InputKeyboard = 1;
    private const uint KeyeventfExtendedKey = 0x01;
    private const uint KeyeventfKeyUp = 0x02;
    private const uint KeyeventfScanCode = 0x08;
    private const uint MapvkVscToVk = 1;
    private const uint MapvkVkToVscEx = 4;
    private const uint ExtendedPrefix = 0xE000;
    private const uint PmNoRemove = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const nuint InjectedTag = 0x56535450;
    private const int MaxBatch = 16;

    private static readonly Lock _gate = new();
    private static readonly HOOKPROC _hookProc = OnKeyboardEvent;
    private static readonly WINEVENTPROC _foregroundProc = OnForegroundChanged;
    private static readonly Func<int, bool> _isKeyDown = IsKeyDown;
    private static readonly OpposingKeyResolver _resolver = new();
    private static readonly ChatTypingGuard _typing = new();
    private static readonly bool[] _positional = new bool[256];
    private static readonly List<RoutedKey> _routed = new(MaxBatch);
    private static readonly ushort[] _scanCodes = new ushort[256];
    private static readonly ushort[] _virtualKeys = new ushort[256];
    private static readonly bool[] _extended = new bool[256];
    private static readonly char[] _classBuffer = new char[32];
    private static readonly char[] _pathBuffer = new char[1024];
    private static readonly WaitCallback _writeLog = WriteLog;

    private static Session? _session;
    private static volatile Config? _config;
    private static string? _configDescription;
    private static Config? _appliedConfig;
    private static UnhookWindowsHookExSafeHandle? _hook;
    private static HWND _robloxWindow;
    private static GCLatencyMode _latencyBefore;
    private static bool _swapReported;
    private static bool _injectFailureReported;
    private static bool _hookFailureReported;
    private static bool _eventFailureReported;

    public static void ApplyFromSettings()
    {
        if (App.Settings.Prop.SnapTapEnabled)
            Start();
        else
            Stop();
    }

    public static bool Start()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            Config macConfig = ReadConfig();
            return MacSnapTap.Start(macConfig.Groups, macConfig.Priority);
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            Config linuxConfig = ReadConfig();
            if (linuxConfig.Groups.Count == 0)
            {
                App.Logger?.WriteLine(LOG_IDENT, "No valid key groups configured, Snap Tap stays off");
                LinuxSnapTap.Stop();
                return false;
            }
            return LinuxSnapTap.Start(linuxConfig.Groups, linuxConfig.Priority);
        }

        if (!Voidstrap.Utility.Platform.SupportsInputHooks)
            return false;

        Config config = ReadConfig();
        if (config.Groups.Count == 0)
        {
            App.Logger?.WriteLine(LOG_IDENT, "No valid key groups configured, Snap Tap stays off");
            Stop();
            return false;
        }

        string description = Describe(config);
        lock (_gate)
        {
            if (_session != null)
            {
                if (description != _configDescription)
                {
                    _configDescription = description;
                    _config = config;
                    App.Logger?.WriteLine(LOG_IDENT, "Settings updated: " + description);
                }
                return true;
            }
            _configDescription = description;
            _config = config;
            Session session = new()
            {
                Worker = new Thread(RunSession)
                {
                    Name = "SnapTap",
                    IsBackground = true,
                    Priority = ThreadPriority.Highest
                }
            };
            _session = session;
            session.Worker.Start(session);
        }
        App.Logger?.WriteLine(LOG_IDENT, "Snap Tap starting: " + description);
        return true;
    }

    public static void Stop()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            MacSnapTap.Stop();
            return;
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            LinuxSnapTap.Stop();
            return;
        }

        Session? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }
        if (session == null)
            return;

        session.StopEvent.Set();
        uint threadId = session.ThreadId;
        if (threadId != 0)
            _ = PostThreadMessageW(threadId, StopMessage, 0, 0);
        if (session.Worker != null && session.Worker.Join(1000))
            session.StopEvent.Dispose();
        else
            App.Logger?.WriteWarning(LOG_IDENT, "Snap Tap thread did not exit in time");
        App.Logger?.WriteLine(LOG_IDENT, "Snap Tap stopped");
    }

    public static void Shutdown()
    {
        Stop();
    }

    public static List<int[]> ToKeyboardLayout(List<int[]> groups)
    {
        return groups.ConvertAll(static group => OpposingKeyResolver.IsMovementGroup(group) ? Array.ConvertAll(group, LayoutKey) : group);
    }

    public static List<int[]> FromKeyboardLayout(List<int[]> groups)
    {
        int[] movement = ['W', 'A', 'S', 'D'];
        int[] local = Array.ConvertAll(movement, LayoutKey);
        return groups.ConvertAll(group =>
            Array.TrueForAll(group, key => Array.IndexOf(local, key) >= 0)
                ? Array.ConvertAll(group, key => movement[Array.IndexOf(local, key)])
                : group
        );
    }

    private static int LayoutKey(int key)
    {
        uint local = Voidstrap.Utility.Platform.IsWindows ? MapVirtualKeyW(PositionScanCode(key), MapvkVscToVk) : 0;
        return local != 0 ? (int)local : key;
    }

    private static Config ReadConfig()
    {
        int mode = App.Settings.Prop.SnapTapMode;
        OpposingKeyPriority priority = Enum.IsDefined(typeof(OpposingKeyPriority), mode) ? (OpposingKeyPriority)mode : OpposingKeyPriority.LastPressed;
        return new Config(OpposingKeyResolver.ParseGroups(App.Settings.Prop.SnapTapKeys), priority);
    }

    private static string Describe(Config config)
    {
        return config.Priority + " on " + OpposingKeyResolver.FormatGroups(config.Groups);
    }

    private static void RunSession(object? state)
    {
        var session = (Session)state!;
        Mutex? mutex = null;
        bool owned = false;
        nuint timer = 0;
        UnhookWinEventSafeHandle? foregroundEvents = null;
        try
        {
            mutex = new Mutex(false, MutexName);
            owned = AcquireOwnership(mutex, session.StopEvent);
            if (!owned)
                return;

            PeekMessageW(out _, 0, 0, 0, PmNoRemove);
            CompositorPriority.SetThread(CompositorPriority.TimeCritical);
            CompositorPriority.LeaveEfficiencyMode();
            _appliedConfig = null;
            _robloxWindow = HWND.Null;
            _swapReported = false;
            _injectFailureReported = false;
            _hookFailureReported = false;
            _eventFailureReported = false;
            ApplyPendingConfig();
            foregroundEvents = PInvoke.SetWinEventHook(
                EventSystemForeground,
                EventSystemForeground,
                null,
                _foregroundProc,
                0,
                0,
                WinEventOutOfContext
            );
            timer = SetTimer(0, 0, CheckIntervalMs, 0);

            session.ThreadId = GetCurrentThreadId();
            if (session.StopEvent.WaitOne(0))
                return;

            App.Logger?.WriteLine(LOG_IDENT, "Snap Tap ready, waiting for Roblox focus");
            UpdateFocus();
            while (GetMessageW(out Msg msg, 0, 0, 0) > 0)
            {
                if (msg.Message == StopMessage)
                    break;
                if (msg.Message == TimerMessage)
                    Check();
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException("SnapTapHook::RunSession", ex);
        }
        finally
        {
            session.ThreadId = 0;
            if (timer != 0)
                _ = KillTimer(0, timer);
            foregroundEvents?.Dispose();
            if (_robloxWindow != HWND.Null)
                Disengage();
            if (owned)
            {
                try
                {
                    mutex!.ReleaseMutex();
                }
                catch
                {
                }
            }
            mutex?.Dispose();
        }
    }

    private static void InstallHook()
    {
        using var module = new FreeLibrarySafeHandle(GetModuleHandleW(null), ownsHandle: false);
        UnhookWindowsHookExSafeHandle replacement = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _hookProc, module, 0);
        if (replacement.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            replacement.Dispose();
            if (!_hookFailureReported)
                Report("Keyboard hook could not be installed, error " + error);
            _hookFailureReported = true;
            return;
        }
        UnhookWindowsHookExSafeHandle? previous = _hook;
        _hook = replacement;
        previous?.Dispose();
    }

    private static void Check()
    {
        UpdateFocus();
        if (_robloxWindow == HWND.Null)
            return;
        InstallHook();
        ApplyPendingConfig();
        if (_resolver.ReleaseMissed(_isKeyDown))
            Report("A key release was missed, Snap Tap let go of the key");
    }

    private static void OnForegroundChanged(HWINEVENTHOOK hook, uint eventType, HWND window, int objectId, int childId, uint thread, uint time)
    {
        UpdateFocus();
    }

    private static void UpdateFocus()
    {
        HWND foreground = PInvoke.GetForegroundWindow();
        if (foreground == _robloxWindow)
            return;
        bool engaged = _robloxWindow != HWND.Null;
        if (foreground != HWND.Null && IsRobloxWindow(foreground))
        {
            _robloxWindow = foreground;
            ApplyPendingConfig();
            _typing.Reset();
            _resolver.Synchronize(_isKeyDown);
            if (engaged)
                return;
            _latencyBefore = GCSettings.LatencyMode;
            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            InstallHook();
            Report("Roblox focused, Snap Tap engaged");
        }
        else if (engaged)
        {
            Disengage();
        }
    }

    private static void Disengage()
    {
        _robloxWindow = HWND.Null;
        _hook?.Dispose();
        _hook = null;
        _resolver.Reset();
        _swapReported = false;
        GCSettings.LatencyMode = _latencyBefore;
        Report("Roblox unfocused, Snap Tap idle");
    }

    private static bool IsKeyDown(int key)
    {
        uint virtualKey = _virtualKeys[key];
        if (virtualKey == 0)
            virtualKey = _positional[key] ? MapVirtualKeyW(PositionScanCode(key), MapvkVscToVk) : (uint)key;
        return virtualKey != 0 && GetAsyncKeyState((int)virtualKey) < 0;
    }

    private static bool AcquireOwnership(Mutex mutex, WaitHandle stop)
    {
        WaitHandle[] handles = [stop, mutex];
        bool logged = false;
        while (true)
        {
            try
            {
                int index = WaitHandle.WaitAny(handles, logged ? Timeout.Infinite : 0);
                if (index != WaitHandle.WaitTimeout)
                    return index == 1;
            }
            catch (AbandonedMutexException ex) when (ex.MutexIndex == 1)
            {
                return true;
            }
            App.Logger?.WriteLine(LOG_IDENT, "Another Voidstrap process owns Snap Tap, taking over when it exits");
            logged = true;
        }
    }

    private static void ApplyPendingConfig()
    {
        Config? config = _config;
        if (config == null || ReferenceEquals(config, _appliedConfig))
            return;
        _resolver.Configure(config.Groups, config.Priority);
        Array.Clear(_positional);
        Array.Clear(_virtualKeys);
        Array.Clear(_scanCodes);
        Array.Clear(_extended);
        foreach (int[] group in config.Groups)
        {
            if (!OpposingKeyResolver.IsMovementGroup(group))
                continue;
            foreach (int key in group)
                _positional[key] = true;
        }
        _appliedConfig = config;
        if (_robloxWindow != HWND.Null)
            _resolver.Synchronize(_isKeyDown);
    }

    private static uint PositionScanCode(int key)
    {
        return key switch
        {
            'W' => 0x11,
            'A' => 0x1E,
            'S' => 0x1F,
            'D' => 0x20,
            _ => 0
        };
    }

    private static int MovementKeyAt(uint scanCode)
    {
        return scanCode switch
        {
            0x11 => 'W',
            0x1E => 'A',
            0x1F => 'S',
            0x20 => 'D',
            _ => 0
        };
    }

    private static int IdentifyKey(int virtualKey, uint scanCode, bool extended)
    {
        int position = scanCode == 0 ? virtualKey : extended ? 0 : MovementKeyAt(scanCode);
        if (position != 0 && _positional[position])
            return position;
        return _resolver.IsMapped(virtualKey) && !_positional[virtualKey] ? virtualKey : 0;
    }

    private static LRESULT OnKeyboardEvent(int code, WPARAM wParam, LPARAM lParam)
    {
        if (code >= 0)
        {
            var data = (KBDLLHOOKSTRUCT*)lParam.Value;
            uint flags = (uint)data->flags;
            uint message = (uint)wParam.Value;
            bool down = message == PInvoke.WM_KEYDOWN || message == PInvoke.WM_SYSKEYDOWN;
            bool up = message == PInvoke.WM_KEYUP || message == PInvoke.WM_SYSKEYUP;
            bool ours = (flags & LlkhfInjected) != 0 && data->dwExtraInfo == InjectedTag;
            if (!ours && (down || up) && data->vkCode < 256 && PInvoke.GetForegroundWindow() == _robloxWindow)
            {
                try
                {
                    if (RouteKey((int)data->vkCode, data->scanCode, (flags & LlkhfExtended) != 0, down))
                        return (LRESULT)1;
                }
                catch (Exception ex)
                {
                    _resolver.Reset();
                    if (!_eventFailureReported)
                        Report("A key could not be processed: " + ex.Message);
                    _eventFailureReported = true;
                }
            }
        }
        return PInvoke.CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool RouteKey(int virtualKey, uint scanCode, bool extended, bool down)
    {
        ApplyPendingConfig();
        int key = IdentifyKey(virtualKey, scanCode, extended);
        int typedKey = scanCode == SlashScanCode && !extended ? ChatTypingGuard.ChatKey : virtualKey == ChatTypingGuard.ChatKey ? 0 : virtualKey;
        bool typing = _typing.Observe(typedKey, key != 0, _resolver.IsHeld(key), down, Environment.TickCount64);
        if (key == 0)
            return false;

        _virtualKeys[key] = (ushort)virtualKey;
        _scanCodes[key] = (ushort)scanCode;
        _extended[key] = extended;
        _routed.Clear();
        bool swallow = _resolver.Route(key, down, !typing, _routed) == KeyRouteDecision.Swallow;
        if (_routed.Count == 0)
            return swallow;
        RoutedKey first = _routed[0];
        RoutedKey last = swallow ? _routed[^1] : new RoutedKey(key, down);
        uint sent = Inject(_routed);
        if (sent != (uint)_routed.Count)
        {
            _resolver.Reset();
            return swallow && sent != 0;
        }
        if (!_swapReported && !first.Down && last.Down)
        {
            _swapReported = true;
            Report("Snap Tap switched " + OpposingKeyResolver.KeyName(first.VirtualKey) + " to " + OpposingKeyResolver.KeyName(last.VirtualKey));
        }
        return swallow;
    }

    private static uint Inject(List<RoutedKey> keys)
    {
        int count = Math.Min(keys.Count, MaxBatch);
        KeyboardInput* inputs = stackalloc KeyboardInput[count];
        for (int i = 0; i < count; i++)
        {
            (int key, bool down) = keys[i];
            uint scan = _extended[key] ? _scanCodes[key] | ExtendedPrefix : _scanCodes[key];
            if (scan == 0)
                scan = _positional[key] ? PositionScanCode(key) : MapVirtualKeyW((uint)key, MapvkVkToVscEx);
            uint keyFlags = KeyeventfScanCode;
            if (scan >= ExtendedPrefix)
                keyFlags |= KeyeventfExtendedKey;
            if (!down)
                keyFlags |= KeyeventfKeyUp;
            inputs[i] = new KeyboardInput
            {
                Type = InputKeyboard,
                Ki = new KeybdInput
                {
                    Vk = _virtualKeys[key] != 0 ? _virtualKeys[key] : (ushort)key,
                    Scan = (ushort)(scan & 0xFF),
                    Flags = keyFlags,
                    ExtraInfo = InjectedTag
                }
            };
        }

        uint sent = SendInput((uint)count, inputs, sizeof(KeyboardInput));
        if (sent != (uint)count && !_injectFailureReported)
        {
            _injectFailureReported = true;
            Report("Windows rejected the Snap Tap key event, error " + Marshal.GetLastWin32Error() + ". Run Voidstrap with the same rights as Roblox");
        }
        return sent;
    }

    private static void Report(string message)
    {
        ThreadPool.UnsafeQueueUserWorkItem(_writeLog, message);
    }

    private static void WriteLog(object? message)
    {
        App.Logger?.WriteLine(LOG_IDENT, (string)message!);
    }

    private static bool IsRobloxWindow(HWND hwnd)
    {
        int classLength;
        fixed (char* buffer = _classBuffer)
            classLength = GetClassNameW(hwnd, buffer, _classBuffer.Length);
        if (!_classBuffer.AsSpan(0, Math.Max(0, classLength)).SequenceEqual("WINDOWSCLIENT"))
            return false;

        PInvoke.GetWindowThreadProcessId(hwnd, out uint pid);
        nint process = OpenProcess(ProcessQueryLimitedInformation, 0, pid);
        if (process == 0)
            return true;
        try
        {
            uint length = (uint)_pathBuffer.Length;
            fixed (char* buffer = _pathBuffer)
            {
                if (QueryFullProcessImageNameW(process, 0, buffer, &length) == 0)
                    return true;
            }
            ReadOnlySpan<char> path = _pathBuffer.AsSpan(0, (int)length);
            ReadOnlySpan<char> name = path[(path.LastIndexOf('\\') + 1)..];
            return name.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase)
                || name.Equals(App.RobloxRenamedExecutable, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, KeyboardInput* inputs, int size);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static partial uint MapVirtualKeyW(uint code, uint mapType);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int virtualKey);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessageW(out Msg msg, nint hwnd, uint filterMin, uint filterMax);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    private static partial int PeekMessageW(out Msg msg, nint hwnd, uint filterMin, uint filterMax, uint remove);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    private static partial int PostThreadMessageW(uint threadId, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint hwnd, nuint id, uint elapse, nint timerProc);

    [LibraryImport("user32.dll")]
    private static partial int KillTimer(nint hwnd, nuint id);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static partial int GetClassNameW(nint hwnd, char* className, int maxCount);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? moduleName);

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, int inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    private static partial int QueryFullProcessImageNameW(nint process, uint flags, char* exeName, uint* size);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);
}
