using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.Linux;

namespace Voidstrap.KeyRouting;

internal static class LinuxSnapTap
{
    private const string LOG_IDENT = "SnapTap";

    private static readonly object Gate = new();
    private static readonly ushort[] VirtualToEvdev = BuildVirtualToEvdev();

    private static LinuxKeyboardInterceptor? _interceptor;
    private static Router? _router;

    public static LinuxInputAccessState Access => LinuxKeyboardInterceptor.CheckAccess();

    public static bool Start(List<int[]> groups, OpposingKeyPriority priority)
    {
        List<int[]> supported = FilterSupported(groups);
        if (supported.Count == 0)
        {
            App.Logger?.WriteLine(LOG_IDENT, "None of the configured Snap Tap keys exist on Linux keyboards, Snap Tap stays off");
            Stop();
            return false;
        }

        lock (Gate)
        {
            if (_interceptor != null && _router != null)
            {
                _router.Configure(supported, priority);
                return true;
            }

            LinuxInputAccessState access = LinuxKeyboardInterceptor.CheckAccess();
            if (access != LinuxInputAccessState.Ready)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Snap Tap cannot start, keyboard access is " + access);
                return false;
            }

            _router = new Router();
            _router.Configure(supported, priority);
            _interceptor = new LinuxKeyboardInterceptor(_router, message => App.Logger?.WriteLine(LOG_IDENT, message));
            if (_interceptor.Start())
                return true;

            _interceptor.Dispose();
            _interceptor = null;
            _router = null;
            return false;
        }
    }

    public static void Stop()
    {
        LinuxKeyboardInterceptor? interceptor;
        lock (Gate)
        {
            interceptor = _interceptor;
            _interceptor = null;
            _router = null;
        }
        // Closing every keyboard takes the kernel up to half a second, the window does not wait for it
        if (interceptor is not null)
            _ = Task.Run(interceptor.Dispose);
    }

    public static string DescribeAccess(LinuxInputAccessState access)
    {
        return access == LinuxInputAccessState.NoKeyboards
            ? Strings.Ui_Integrations_SnapTapAccess_NoKeyboard
            : Strings.Ui_Integrations_SnapTapAccess_NotAllowed;
    }

    private static List<int[]> FilterSupported(List<int[]> groups)
    {
        List<int[]> supported = new(groups.Count);
        foreach (int[] group in groups)
        {
            List<int> keys = new(group.Length);
            foreach (int key in group)
            {
                if ((uint)key < VirtualToEvdev.Length && VirtualToEvdev[key] != 0)
                    keys.Add(key);
                else
                    App.Logger?.WriteWarning(LOG_IDENT, OpposingKeyResolver.KeyName(key) + " has no Linux key mapping and is skipped");
            }
            if (keys.Count >= 2)
                supported.Add([.. keys]);
        }
        return supported;
    }

    private sealed class Router : ILinuxKeyRouter
    {
        private sealed record Settings(List<int[]> Groups, OpposingKeyPriority Priority);

        private const long FocusCacheMilliseconds = 2000;

        private readonly OpposingKeyResolver _resolver = new();
        private readonly ChatTypingGuard _typing = new();
        private readonly List<RoutedKey> _routed = new(16);
        private readonly ushort[] _codes = new ushort[256];
        private readonly int[] _keys = new int[LinuxKeyboardInterceptor.KeyCodeCount];

        private volatile Settings? _pending;
        private bool _focused;
        private bool _swapReported;
        private nint _focusWindow;
        private bool _focusResult;
        private long _focusCheckedAt;
        private bool _hasX11Window;
        private long _windowsCheckedAt = -FocusCacheMilliseconds;

        public void Configure(List<int[]> groups, OpposingKeyPriority priority)
        {
            _pending = new Settings(groups, priority);
        }

        public bool IsTargetFocused()
        {
            nint active = LinuxWindowInterop.GetActiveTopLevelWindow();
            long now = Environment.TickCount64;
            bool focused;
            if (active != 0 && active == _focusWindow && now - _focusCheckedAt < FocusCacheMilliseconds)
            {
                focused = _focusResult;
            }
            else
            {
                focused = active != 0 && LinuxWindowInterop.IsRuntimeWindowHandle(active);
                _focusWindow = active;
                _focusResult = focused;
                _focusCheckedAt = now;
            }
            focused |= IsNativeSoberFocused(now);
            if (focused != _focused)
                _swapReported = false;
            _focused = focused;
            return focused;
        }

        private bool IsNativeSoberFocused(long now)
        {
            if (!(OverlayHub.InGame || LinuxGameOverlay.Active) || !OverlaySettings.LinuxSessionIsWayland)
                return false;
            if (now - _windowsCheckedAt >= FocusCacheMilliseconds)
            {
                _hasX11Window = LinuxWindowInterop.FindRuntimeWindow().Valid;
                _windowsCheckedAt = now;
            }
            if (_hasX11Window)
                return false;
            nint focus = LinuxWindowInterop.GetSessionFocusWindow();
            return LinuxWindowInterop.IsNativeSessionForeground(focus, OverlayDiagnostics.IsOverlayHandle(focus));
        }

        public void Route(LinuxKeyEvent input, bool focused, List<LinuxKeyEvent> output)
        {
            ApplyPending();
            int key = _keys[input.Code];
            bool down = input.Value != 0;
            if (!focused)
                _typing.Reset();
            bool typing = focused && _typing.Observe(TypedKey(input.Code), key != 0, _resolver.IsHeld(key), down, Environment.TickCount64);
            if (key == 0)
            {
                output.Add(input);
                return;
            }

            _routed.Clear();
            bool forward = _resolver.Route(key, down, focused && !typing, _routed) == KeyRouteDecision.Forward;
            int released = -1;
            int pressed = -1;
            foreach (RoutedKey routed in _routed)
            {
                output.Add(new LinuxKeyEvent(_codes[routed.VirtualKey], routed.Down ? 1 : 0));
                if (routed.Down)
                    pressed = routed.VirtualKey;
                else
                    released = routed.VirtualKey;
            }
            if (forward)
            {
                output.Add(input);
                if (down)
                    pressed = key;
            }

            if (!_swapReported && released >= 0 && pressed >= 0)
            {
                _swapReported = true;
                App.Logger?.WriteLine(LOG_IDENT, "Snap Tap switched " + OpposingKeyResolver.KeyName(released) + " to " + OpposingKeyResolver.KeyName(pressed));
            }
        }

        public void Reset()
        {
            ApplyPending();
            _resolver.Reset();
            _typing.Reset();
        }

        private void ApplyPending()
        {
            Settings? settings = _pending;
            if (settings == null)
                return;
            _pending = null;
            _resolver.Configure(settings.Groups, settings.Priority);
            Array.Clear(_codes);
            Array.Clear(_keys);
            foreach (int[] group in settings.Groups)
            {
                bool positional = OpposingKeyResolver.IsMovementGroup(group);
                foreach (int key in group)
                {
                    ushort code = positional ? (ushort)0 : LinuxGlobalHotkey.GetKeyCode((uint)key);
                    if (code == 0 || code >= _keys.Length || _keys[code] != 0)
                        code = VirtualToEvdev[key];
                    _codes[key] = code;
                    _keys[code] = key;
                }
            }
            App.Logger?.WriteLine(LOG_IDENT, "Snap Tap on Linux uses " + settings.Priority + " on " + OpposingKeyResolver.FormatGroups(settings.Groups));
        }

        private static int TypedKey(ushort code)
        {
            return code switch
            {
                28 or 96 => ChatTypingGuard.EnterKey,
                1 => ChatTypingGuard.EscapeKey,
                53 => ChatTypingGuard.ChatKey,
                _ => 0
            };
        }
    }

    private static ushort[] BuildVirtualToEvdev()
    {
        ushort[] map = new ushort[256];
        ushort[] letters = [30, 48, 46, 32, 18, 33, 34, 35, 23, 36, 37, 38, 50, 49, 24, 25, 16, 19, 31, 20, 22, 47, 17, 45, 21, 44];
        for (int index = 0; index < letters.Length; index++)
            map['A' + index] = letters[index];
        map['0'] = 11;
        for (int digit = 1; digit <= 9; digit++)
            map['0' + digit] = (ushort)(1 + digit);

        map[0x08] = 14;
        map[0x09] = 15;
        map[0x0D] = 28;
        map[0x14] = 58;
        map[0x1B] = 1;
        map[0x20] = 57;
        map[0x21] = 104;
        map[0x22] = 109;
        map[0x23] = 107;
        map[0x24] = 102;
        map[0x25] = 105;
        map[0x26] = 103;
        map[0x27] = 106;
        map[0x28] = 108;
        map[0x2D] = 110;
        map[0x2E] = 111;

        ushort[] keypad = [82, 79, 80, 81, 75, 76, 77, 71, 72, 73];
        for (int index = 0; index < keypad.Length; index++)
            map[0x60 + index] = keypad[index];
        map[0x6A] = 55;
        map[0x6B] = 78;
        map[0x6D] = 74;
        map[0x6E] = 83;
        map[0x6F] = 98;

        ushort[] functions = [59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 87, 88];
        for (int index = 0; index < functions.Length; index++)
            map[0x70 + index] = functions[index];

        map[0xBA] = 39;
        map[0xBB] = 13;
        map[0xBC] = 51;
        map[0xBD] = 12;
        map[0xBE] = 52;
        map[0xBF] = 53;
        map[0xC0] = 41;
        map[0xDB] = 26;
        map[0xDC] = 43;
        map[0xDD] = 27;
        map[0xDE] = 40;
        return map;
    }
}
