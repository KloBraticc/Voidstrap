using System.Runtime.InteropServices;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.Integrations.Keystrokes;

internal static partial class KeystrokeInputService
{
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private const uint MacLeftDown = 1;
    private const uint MacLeftUp = 2;
    private const uint MacRightDown = 3;
    private const uint MacRightUp = 4;
    private const uint MacMouseMoved = 5;
    private const uint MacLeftDragged = 6;
    private const uint MacRightDragged = 7;
    private const uint MacKeyDown = 10;
    private const uint MacKeyUp = 11;
    private const uint MacFlagsChanged = 12;
    private const uint MacOtherDown = 25;
    private const uint MacOtherUp = 26;
    private const uint MacOtherDragged = 27;
    private const uint MacTapDisabledByTimeout = 0xFFFFFFFE;
    private const uint MacTapDisabledByUser = 0xFFFFFFFF;
    private const int MacButtonField = 3;
    private const int MacDeltaXField = 4;
    private const int MacDeltaYField = 5;
    private const int MacRepeatField = 8;
    private const int MacKeycodeField = 9;
    private const int MacButtonCode = 0x1000;
    private const int MacCapsLock = 57;
    private const int MacAccessCheckMilliseconds = 2000;

    private static readonly uint[] MacEvents =
    [
        MacLeftDown, MacLeftUp, MacRightDown, MacRightUp, MacMouseMoved, MacLeftDragged, MacRightDragged,
        MacKeyDown, MacKeyUp, MacFlagsChanged, MacOtherDown, MacOtherUp, MacOtherDragged,
    ];

    private static readonly HashSet<int> MacHeldModifiers = [];
    private static CancellationToken _macSession;
    private static nint _macTap;

    [LibraryImport(ApplicationServices, EntryPoint = "CGEventTapCreate")]
    private static unsafe partial nint CGEventTapCreate(
        uint tap,
        uint place,
        uint options,
        ulong eventsOfInterest,
        delegate* unmanaged<nint, uint, nint, nint, nint> callback,
        nint userInfo
    );

    [LibraryImport(ApplicationServices, EntryPoint = "CGEventTapEnable")]
    private static partial void CGEventTapEnable(nint tap, [MarshalAs(UnmanagedType.U1)] bool enable);

    [LibraryImport(ApplicationServices, EntryPoint = "CGEventGetIntegerValueField")]
    private static partial long CGEventGetIntegerValueField(nint ev, int field);

    [LibraryImport(ApplicationServices, EntryPoint = "CGEventGetFlags")]
    private static partial ulong CGEventGetFlags(nint ev);

    [LibraryImport(CoreFoundation, EntryPoint = "CFMachPortCreateRunLoopSource")]
    private static partial nint CFMachPortCreateRunLoopSource(nint allocator, nint port, nint order);

    [LibraryImport(CoreFoundation, EntryPoint = "CFMachPortInvalidate")]
    private static partial void CFMachPortInvalidate(nint port);

    [LibraryImport(CoreFoundation, EntryPoint = "CFRunLoopGetCurrent")]
    private static partial nint CFRunLoopGetCurrent();

    [LibraryImport(CoreFoundation, EntryPoint = "CFRunLoopAddSource")]
    private static partial void CFRunLoopAddSource(nint loop, nint source, nint mode);

    [LibraryImport(CoreFoundation, EntryPoint = "CFRunLoopRunInMode")]
    private static partial int CFRunLoopRunInMode(nint mode, double seconds, [MarshalAs(UnmanagedType.U1)] bool returnAfterSourceHandled);

    [LibraryImport(CoreFoundation, EntryPoint = "CFRunLoopStop")]
    private static partial void CFRunLoopStop(nint loop);

    [LibraryImport(CoreFoundation, EntryPoint = "CFRelease")]
    private static partial void CFRelease(nint value);

    public static bool MacNeedsInputAccess => Voidstrap.Utility.Platform.IsMacOS && !MacOSInputAccess.CanListen;

    public static Task GrantMacInputAccessAsync() => AskMacAsync(MacOSInputAccess.RequestListening);

    public static Task ShowInMacListAsync() => MacNeedsInputAccess ? AskMacAsync(MacOSInputAccess.ShowInList) : Task.CompletedTask;

    private static async Task AskMacAsync(Action ask)
    {
        const string LOG_IDENT = "KeystrokeInputService::AskMacAsync";

        try
        {
            await Task.Run(ask);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private static void RunMacInput(CancellationToken session)
    {
        const string LOG_IDENT = "KeystrokeInputService::RunMacInput";

        _macSession = session;
        MacHeldModifiers.Clear();
        if (!MacOSInputAccess.CanListen)
            MacOSInputAccess.PromptForListening();

        bool? reported = null;
        while (!session.IsCancellationRequested)
        {
            bool access = MacOSInputAccess.CanListen;
            if (reported != access)
            {
                reported = access;
                App.Logger.WriteLine(
                    LOG_IDENT,
                    access ? "Reading keys through the macOS event tap" : "macOS hides key presses until Voidstrap is allowed under Input Monitoring"
                );
            }
            if (!RunMacTap(access, session))
                session.WaitHandle.WaitOne(MacAccessCheckMilliseconds);
        }
    }

    private static unsafe bool RunMacTap(bool access, CancellationToken session)
    {
        ulong mask = 0;
        foreach (uint type in MacEvents)
            mask |= 1UL << (int)type;
        nint tap = CGEventTapCreate(1, 0, 1, mask, &MacTapCallback, 0);
        if (tap == 0)
            return false;

        nint source = 0;
        nint loop = CFRunLoopGetCurrent();
        using CancellationTokenRegistration stop = session.Register(() => CFRunLoopStop(loop));
        try
        {
            source = CFMachPortCreateRunLoopSource(0, tap, 0);
            nint defaultMode = ReadCoreFoundationConstant("kCFRunLoopDefaultMode");
            CFRunLoopAddSource(loop, source, ReadCoreFoundationConstant("kCFRunLoopCommonModes"));
            Volatile.Write(ref _macTap, tap);
            CGEventTapEnable(tap, true);
            while (!session.IsCancellationRequested && MacOSInputAccess.CanListen == access)
                CFRunLoopRunInMode(defaultMode, MacAccessCheckMilliseconds / 1000.0, false);
        }
        finally
        {
            Volatile.Write(ref _macTap, 0);
            CGEventTapEnable(tap, false);
            CFMachPortInvalidate(tap);
            CFRelease(tap);
            if (source != 0)
                CFRelease(source);
        }
        return true;
    }

    private static nint ReadCoreFoundationConstant(string name) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CoreFoundation), name));

    [UnmanagedCallersOnly]
    private static nint MacTapCallback(nint proxy, uint type, nint ev, nint userInfo)
    {
        const string LOG_IDENT = "KeystrokeInputService::MacTapCallback";

        try
        {
            ReadMacEvent(type, ev);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        return ev;
    }

    private static void ReadMacEvent(uint type, nint ev)
    {
        switch (type)
        {
            case MacTapDisabledByTimeout or MacTapDisabledByUser:
                ReleaseAll();
                MacHeldModifiers.Clear();
                if (Volatile.Read(ref _macTap) is var tap and not 0)
                    CGEventTapEnable(tap, true);
                break;
            case MacKeyDown or MacKeyUp:
                if (type == MacKeyUp || CGEventGetIntegerValueField(ev, MacRepeatField) == 0)
                    ReportMacKey((int)CGEventGetIntegerValueField(ev, MacKeycodeField), type == MacKeyDown);
                break;
            case MacFlagsChanged:
                ReadMacModifier((int)CGEventGetIntegerValueField(ev, MacKeycodeField), CGEventGetFlags(ev));
                break;
            case MacLeftDown or MacLeftUp:
                Report(MacButtonCode, KeystrokeKeyNames.LeftMouse, type == MacLeftDown, _macSession);
                break;
            case MacRightDown or MacRightUp:
                Report(MacButtonCode + 1, KeystrokeKeyNames.RightMouse, type == MacRightDown, _macSession);
                break;
            case MacOtherDown or MacOtherUp:
                ReadMacButton((int)CGEventGetIntegerValueField(ev, MacButtonField), type == MacOtherDown);
                break;
            default:
                AddMouseMotion((int)CGEventGetIntegerValueField(ev, MacDeltaXField), (int)CGEventGetIntegerValueField(ev, MacDeltaYField));
                break;
        }
    }

    private static void ReportMacKey(int code, bool isDown) => Report(code, KeystrokeKeyNames.FromMacCode(code), isDown, _macSession);

    private static void ReadMacButton(int button, bool isDown)
    {
        string? name = button switch
        {
            2 => KeystrokeKeyNames.MiddleMouse,
            3 => KeystrokeKeyNames.BackMouse,
            4 => KeystrokeKeyNames.ForwardMouse,
            _ => null,
        };
        if (name != null)
            Report(MacButtonCode + button, name, isDown, _macSession);
    }

    private static void ReadMacModifier(int code, ulong flags)
    {
        ulong flag = MacModifierFlag(code);
        if (flag == 0)
            return;
        if (code == MacCapsLock)
        {
            ReportMacKey(code, true);
            ReportMacKey(code, false);
            return;
        }
        bool isDown = (flags & flag) != 0 && !MacHeldModifiers.Contains(code);
        if (isDown)
            MacHeldModifiers.Add(code);
        else
            MacHeldModifiers.Remove(code);
        ReportMacKey(code, isDown);
    }

    private static ulong MacModifierFlag(int code) =>
        code switch
        {
            56 or 60 => 0x20000,
            59 or 62 => 0x40000,
            58 or 61 => 0x80000,
            55 or 54 => 0x100000,
            MacCapsLock => 0x10000,
            _ => 0,
        };
}
