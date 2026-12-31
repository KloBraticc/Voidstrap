using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using Voidstrap.Integrations;
using Voidstrap.KeyRouting;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.Utility;

internal static partial class WindowAudit
{
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct MacFrame(double X, double Y, double Width, double Height);

    private static void AuditMacKeyboard()
    {
        if (!Platform.IsMacOS)
            return;
        AuditModStep("mac keyboard layout", CheckMacKeyboardLayout);
        AuditModStep("mac keyboard functions", CheckMacKeyboardFunctions);
        AuditModStep("mac snap tap", CheckMacSnapTap);
    }

    private static string? CheckMacKeyboardLayout()
    {
        ushort[] fallback = new ushort[256];
        Array.Fill(fallback, ushort.MaxValue);
        using MacOSKeyboardLayout layout = new();
        if (!layout.Refresh(fallback, 0, out ushort[] keys))
            return null;
        string missing = string.Concat(Enumerable.Range('A', 26).Where(key => keys[key] >= 128).Select(key => (char)key));
        if (missing.Length > 0)
            throw new InvalidOperationException("no key was found for " + missing);
        return layout.Refresh(fallback, 0, out _) ? throw new InvalidOperationException("an unchanged layout was read again") : "every letter has a key";
    }

    private static string? CheckMacKeyboardFunctions()
    {
        (string Library, string[] Functions)[] needed =
        [
            (
                "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics",
                [
                    "CGEventTapCreate",
                    "CGEventTapEnable",
                    "CGEventTapIsEnabled",
                    "CGEventGetIntegerValueField",
                    "CGEventSetIntegerValueField",
                    "CGEventSetType",
                    "CGEventCreateCopy",
                    "CGEventCreateKeyboardEvent",
                    "CGEventTapPostEvent",
                    "CGEventPostToPid",
                    "CGEventSourceKeyState",
                    "CGRequestPostEventAccess",
                ]
            ),
            (
                "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation",
                [
                    "CFMachPortCreateRunLoopSource",
                    "CFMachPortInvalidate",
                    "CFStringCreateWithCString",
                    "CFRunLoopGetCurrent",
                    "CFRunLoopAddSource",
                    "CFRunLoopRemoveSource",
                    "CFRunLoopRunInMode",
                    "CFRelease",
                ]
            ),
            ("/System/Library/Frameworks/Carbon.framework/Carbon", ["IsSecureEventInputEnabled"]),
            ("/usr/lib/libproc.dylib", ["proc_pidpath"]),
        ];
        foreach ((string library, string[] functions) in needed)
        {
            nint handle = NativeLibrary.Load(library);
            try
            {
                foreach (string function in functions)
                    NativeLibrary.GetExport(handle, function);
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }
        return needed.Sum(entry => entry.Functions.Length) + " system functions are available";
    }

    private static string? CheckMacSnapTap()
    {
        FieldInfo field = typeof(MacSnapTap).GetField("_session", BindingFlags.NonPublic | BindingFlags.Static)!;
        if (field.GetValue(null) != null)
            return "skipped, Snap Tap is in use";
        bool granted = MacOSInputAccess.IsGranted;
        bool started = MacSnapTap.Start([[65, 68]], OpposingKeyPriority.LastPressed);
        try
        {
            if (started != granted)
                throw new InvalidOperationException("the start did not follow the Accessibility permission");
            if (started)
            {
                Pump(750);
                object session = field.GetValue(null)!;
                if (!(bool)session.GetType().GetField("Ready")!.GetValue(session)!)
                    throw new InvalidOperationException("the key filter stopped while starting");
            }
        }
        finally
        {
            MacSnapTap.Stop();
            MacSnapTap.Stop();
        }
        if (field.GetValue(null) != null)
            throw new InvalidOperationException("the key filter was not cleaned up");
        return started ? "started and stopped" : "refused to start without the Accessibility permission";
    }

    private static void AuditMacMods()
    {
        if (!Platform.IsMacOS)
            return;
        AuditModStep("mac mods", CheckMacMods);
        AuditModStep("mac cookies", CheckMacCookies);
        AuditModStep("mac launch links", CheckMacLaunchLinks);
    }

    private static string? CheckMacMods()
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VoidstrapMacMods_" + Guid.NewGuid().ToString("N"));
        PropertyInfo dataPath = typeof(Paths).GetProperty(nameof(Paths.Data))!;
        PropertyInfo modsPath = typeof(Paths).GetProperty(nameof(Paths.Mods))!;
        string data = Paths.Data;
        string mods = Paths.Mods;
        try
        {
            dataPath.SetValue(null, System.IO.Path.Combine(root, "Data"));
            modsPath.SetValue(null, System.IO.Path.Combine(root, "Mods"));
            string resources = System.IO.Path.Combine(root, "Roblox.app", "Contents", "Resources");
            string texture = "content/textures/test.png";
            string installed = WriteText(System.IO.Path.Combine(resources, texture), "original");
            string swap = WriteText(System.IO.Path.Combine(root, "swap.png"), "swap");
            Dictionary<string, string> swaps = new() { [texture] = swap, ["content/textures/swap.png"] = swap };
            WriteText(System.IO.Path.Combine(Paths.Mods, "Content", "textures", "test.png"), "loose");
            Bootstrapper.RepairModRootCase();
            Expect(System.IO.File.ReadAllText(System.IO.Path.Combine(Paths.Mods, texture)) == "loose", "the folder name was not repaired");

            string first = ManagedModStore.Create("First").Id;
            string second = ManagedModStore.Create("Second").Id;
            WriteText(System.IO.Path.Combine(ManagedModStore.GetFolder(first), texture), "first");
            WriteText(System.IO.Path.Combine(ManagedModStore.GetFolder(second), texture), "second");
            WriteText(System.IO.Path.Combine(ManagedModStore.GetFolder(second), "content/textures/added.png"), "added");
            WriteText(System.IO.Path.Combine(ManagedModStore.GetFolder(second), "unsafe.dll"), "excluded");
            MacModSync.Apply(resources, MacModSync.Collect(true, null, swaps));
            Expect(System.IO.File.ReadAllText(installed) == "second", "the last mod did not win");
            Expect(System.IO.File.Exists(System.IO.Path.Combine(resources, "content/textures/swap.png")), "a replacement is missing");
            Expect(!System.IO.File.Exists(System.IO.Path.Combine(resources, "unsafe.dll")), "a program file was copied");

            ManagedModStore.MoveRelative(first, second, false);
            MacModSync.Apply(resources, MacModSync.Collect(true, null, swaps));
            Expect(System.IO.File.ReadAllText(installed) == "first", "the new order was ignored");

            ManagedModStore.SetEnabled(first, false);
            ManagedModStore.SetEnabled(second, false);
            MacModSync.Apply(resources, MacModSync.Collect(true, null, swaps));
            Expect(System.IO.File.ReadAllText(installed) == "loose", "a disabled mod stayed");
            Expect(!System.IO.File.Exists(System.IO.Path.Combine(resources, "content/textures/added.png")), "an added file stayed");

            MacModSync.Apply(resources, new Dictionary<string, string>());
            Expect(System.IO.File.ReadAllText(installed) == "original", "the original file was not restored");
            return "applied, reordered, disabled and restored";
        }
        finally
        {
            dataPath.SetValue(null, data);
            modsPath.SetValue(null, mods);
            if (System.IO.Directory.Exists(root))
                System.IO.Directory.Delete(root, true);
        }
    }

    private static string? CheckMacCookies()
    {
        byte[] valid = MacCookie(".roblox.com", 4e9);
        Expect(FindMacCookie(valid) == "synthetic", "a valid cookie was not found");
        Expect(FindMacCookie(MacCookie("www.roblox.com", 4e9)) == "synthetic", "a cookie of a subdomain was not found");
        Expect(FindMacCookie(MacCookie("evilroblox.com", 4e9)) == null, "a cookie of another site was accepted");
        Expect(FindMacCookie(MacCookie(".roblox.com", 1)) == null, "an expired cookie was accepted");
        Expect(FindMacCookie(MacCookie(".roblox.com", double.PositiveInfinity)) == null, "a cookie without a real date was accepted");
        BinaryPrimitives.WriteInt32LittleEndian(valid.AsSpan(20), int.MaxValue);
        for (int length = 0; length <= valid.Length; length++)
            Expect(FindMacCookie(valid[..length]) == null, "a damaged file was accepted");
        return "valid, foreign, expired and damaged files";
    }

    private static string? FindMacCookie(byte[] file) => MacOSBinaryCookies.Find(file, ".ROBLOSECURITY", "roblox.com");

    private static byte[] MacCookie(string domain, double expiry)
    {
        byte[] record = new byte[160];
        foreach ((int offset, int value) in new[] { (0, record.Length), (16, 56), (20, 90), (28, 120) })
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(offset), value);
        foreach ((int offset, string text) in new[] { (56, domain), (90, ".ROBLOSECURITY"), (120, "synthetic") })
            Encoding.UTF8.GetBytes(text + "\0").CopyTo(record, offset);
        BinaryPrimitives.WriteDoubleLittleEndian(record.AsSpan(40), expiry);
        byte[] file = new byte[28 + record.Length];
        "cook"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8), file.Length - 12);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(20), 16);
        record.CopyTo(file, 28);
        return file;
    }

    private static string? CheckMacLaunchLinks()
    {
        string job = LaunchInterceptor.BuildExperienceUri(1818, "11111111-1111-1111-1111-111111111111");
        string hidden = LaunchInterceptor.BuildExperienceUri(1818, accessCode: "synthetic&code=1");
        Expect(hidden.EndsWith("accessCode=synthetic%26code%3D1", StringComparison.Ordinal), "the access code was not escaped");
        Expect(LaunchInterceptor.ContainsSpecificGameInstance(hidden), "a private server was not recognized");
        Expect(LaunchInterceptor.ExtractPlaceId(job) == 1818, "the place was not read");
        Expect(LaunchInterceptor.MaybeRewriteForClosestAsync(hidden).GetAwaiter().GetResult() == null, "a private server link was changed");
        Expect(LaunchInterceptor.MaybeRewriteForClosestAsync(job).GetAwaiter().GetResult() == null, "a server link was changed");
        return "private and chosen servers are kept";
    }

    private static void AuditMacOverlayWindow()
    {
        if (!Platform.IsMacOS)
            return;
        AuditModStep("mac overlay window", CheckMacOverlayWindow);
    }

    private static string? CheckMacOverlayWindow()
    {
        nint window = 0;
        nint dimmer = 0;
        nint passive = 0;
        try
        {
            window = CreateMacWindow();
            MacOSOverlayWindow.Configure(window, true);
            MacOSOverlayWindow.ShowWithoutActivating(window);
            Expect(MacOSOverlayWindow.IsWindow(window) && MacOSOverlayWindow.IsVisible(window), "the overlay did not open");
            Expect(MacFlag(window, "ignoresMouseEvents"), "the overlay took clicks");
            MacOSOverlayWindow.SetClickThrough(window, false);
            Expect(!MacFlag(window, "ignoresMouseEvents"), "the overlay could not take clicks");
            foreach ((double left, double top) in new[] { (120d, 80d), (-400d, -120d), (40d, MacOSWindow.PrimaryScreenHeight() + 80) })
            {
                MacOSOverlayWindow.MoveTo(window, left, top, 320, 240);
                MacOSWindow.Rect frame = new(left, MacOSWindow.PrimaryScreenHeight() - top - 240, 320, 240);
                Expect(MacOSWindow.GetFrame(window).Matches(frame), "the overlay opened at the wrong place");
            }
            MacOSOverlayWindow.Hide(window);
            Expect(!MacOSOverlayWindow.IsVisible(window) && MacOSOverlayWindow.IsWindow(window), "the overlay did not hide");
            Expect(!MacOSOverlayWindow.IsWindow(42), "a number was accepted as a window");

            MacOSOverlayWindow.Configure(window, false, MacOSOverlayWindow.InteractiveWindowLevel);
            dimmer = CreateMacWindow();
            passive = CreateMacWindow();
            MacOSOverlayWindow.Configure(dimmer, true, MacOSOverlayWindow.DimmerWindowLevel);
            MacOSOverlayWindow.Configure(passive, true);
            foreach (nint shown in new[] { window, dimmer, passive })
                MacOSOverlayWindow.ShowWithoutActivating(shown);
            nint ordered = MacSend(MacSend(MacClass("NSApplication"), MacSelector("sharedApplication")), MacSelector("orderedWindows"));
            List<nint> order = [];
            for (nuint index = 0; index < (nuint)MacSend(ordered, MacSelector("count")); index++)
                order.Add(MacItem(ordered, MacSelector("objectAtIndex:"), index));
            Expect(
                order.IndexOf(window) >= 0 && order.IndexOf(window) < order.IndexOf(dimmer) && order.IndexOf(dimmer) < order.IndexOf(passive),
                "an overlay covered the dock"
            );
            return "visibility, clicks, position and order";
        }
        finally
        {
            foreach (nint created in new[] { window, dimmer, passive })
            {
                if (created != 0)
                    MacSend(created, MacSelector("close"));
            }
        }
    }

    private static nint CreateMacWindow()
    {
        nint created = MacCreate(
            MacSend(MacClass("NSWindow"), MacSelector("alloc")),
            MacSelector("initWithContentRect:styleMask:backing:defer:"),
            new MacFrame(100, 100, 320, 240),
            0,
            2,
            false
        );
        Expect(created != 0, "a window could not be created");
        return created;
    }

    private static bool MacFlag(nint window, string name) => MacBool(window, MacSelector(name));

    private static string WriteText(string path, string text)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    private static void Expect(bool condition, string problem)
    {
        if (!condition)
            throw new InvalidOperationException(problem);
    }

    [LibraryImport(ObjectiveC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint MacClass(string name);

    [LibraryImport(ObjectiveC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint MacSelector(string name);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint MacSend(nint receiver, nint selector);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint MacItem(nint receiver, nint selector, nuint index);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool MacBool(nint receiver, nint selector);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint MacCreate(
        nint receiver,
        nint selector,
        MacFrame frame,
        nuint style,
        nuint backing,
        [MarshalAs(UnmanagedType.I1)] bool defer
    );
}
