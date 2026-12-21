using System.Runtime.InteropServices;

namespace Voidstrap.Platform.MacOS;

public static partial class MacOSWindow
{
	private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";
	private const nuint MiniaturizableMask = 1 << 2;
	private const nuint LeftMouseDownEvent = 1;
	private const nuint WindowAnimationBehaviorNone = 2;

	[StructLayout(LayoutKind.Sequential)]
	public struct Rect
	{
		public double X;
		public double Y;
		public double Width;
		public double Height;

		public Rect(double x, double y, double width, double height)
		{
			X = x;
			Y = y;
			Width = width;
			Height = height;
		}

		public readonly bool Matches(Rect other) => Math.Abs(X - other.X) < 2 && Math.Abs(Y - other.Y) < 2 && Math.Abs(Width - other.Width) < 2 && Math.Abs(Height - other.Height) < 2;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Point
	{
		public double X;
		public double Y;
	}

	public static void EnableMinimize(nint window)
	{
		if (window == 0)
			return;
		nuint mask = SendMask(window, sel_registerName("styleMask"));
		if ((mask & MiniaturizableMask) == 0)
			SetMask(window, sel_registerName("setStyleMask:"), mask | MiniaturizableMask);
	}

	public static bool IsOccluded(nint window) =>
		window != 0 && (SendMask(window, sel_registerName("occlusionState")) & 2) == 0;

	public static void ClearBackground(nint window)
	{
		if (window == 0)
			return;
		nint pool = objc_autoreleasePoolPush();
		try
		{
			SetFlag(window, sel_registerName("setOpaque:"), false);
			SetFlag(window, sel_registerName("setHasShadow:"), false);
			nint clear = Send(objc_getClass("NSColor"), sel_registerName("clearColor"));
			if (clear != 0)
				SendObject(window, sel_registerName("setBackgroundColor:"), clear);
		}
		finally
		{
			objc_autoreleasePoolPop(pool);
		}
	}

	public static void ApplyShadow(nint window)
	{
		if (window == 0)
			return;
		SetFlag(window, sel_registerName("setHasShadow:"), true);
		Send(window, sel_registerName("invalidateShadow"));
	}

	public static void DisableAnimation(nint window)
	{
		if (window != 0)
			SetMask(window, sel_registerName("setAnimationBehavior:"), WindowAnimationBehaviorNone);
	}

	public static void Minimize(nint window)
	{
		if (window == 0)
			return;
		nint pool = objc_autoreleasePoolPush();
		try
		{
			EnableMinimize(window);
			SendObject(window, sel_registerName("miniaturize:"), 0);
		}
		finally
		{
			objc_autoreleasePoolPop(pool);
		}
	}

	public static bool IsMinimized(nint window) => window != 0 && SendReturnsBool(window, sel_registerName("isMiniaturized"));

	public static Rect GetFrame(nint window) => ReadRect(window, sel_registerName("frame"));

	internal static Rect GetFrameForView(nint view) => ReadRect(view, sel_registerName("frame"));

	public static Rect GetWorkArea(nint window)
	{
		nint pool = objc_autoreleasePoolPush();
		try
		{
			nint screen = Send(window, sel_registerName("screen"));
			if (screen == 0)
				screen = Send(objc_getClass("NSScreen"), sel_registerName("mainScreen"));
			return screen == 0 ? default : ReadRect(screen, sel_registerName("visibleFrame"));
		}
		finally
		{
			objc_autoreleasePoolPop(pool);
		}
	}

	public static double PrimaryScreenHeight()
	{
		nint pool = objc_autoreleasePoolPush();
		try
		{
			nint screens = Send(objc_getClass("NSScreen"), sel_registerName("screens"));
			nint primary = screens == 0 ? 0 : SendIndex(screens, sel_registerName("objectAtIndex:"), 0);
			return primary == 0 ? 0 : ReadRect(primary, sel_registerName("frame")).Height;
		}
		finally
		{
			objc_autoreleasePoolPop(pool);
		}
	}

	public static bool IsScreenSized(Rect bounds)
	{
		if (!OperatingSystem.IsMacOS())
			return false;
		nint pool = objc_autoreleasePoolPush();
		try
		{
			nint screens = Send(objc_getClass("NSScreen"), sel_registerName("screens"));
			nuint count = SendMask(screens, sel_registerName("count"));
			double primaryHeight = PrimaryScreenHeight();
			for (nuint index = 0; index < count; index++)
			{
				Rect screen = ReadRect(SendIndex(screens, sel_registerName("objectAtIndex:"), index), sel_registerName("frame"));
				screen.Y = primaryHeight - screen.Y - screen.Height;
				if (bounds.Matches(screen))
					return true;
			}
			return false;
		}
		finally
		{
			objc_autoreleasePoolPop(pool);
		}
	}

	public static void SetFrame(nint window, Rect frame, bool animate)
	{
		if (window == 0 || frame.Width <= 0 || frame.Height <= 0)
			return;
		SetFrameNative(window, sel_registerName("setFrame:display:animate:"), frame, true, animate);
	}

	public static bool PerformDrag(nint window)
	{
		if (!OperatingSystem.IsMacOS() || window == 0)
			return false;
		nint pool = objc_autoreleasePoolPush();
		try
		{
			nint application = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
			nint current = application == 0 ? 0 : Send(application, sel_registerName("currentEvent"));
			if (current == 0 || SendMask(current, sel_registerName("type")) != LeftMouseDownEvent)
				return false;
			SendObject(window, sel_registerName("performWindowDragWithEvent:"), current);
			return true;
		}
		finally
		{
			objc_autoreleasePoolPop(pool);
		}
	}

	public static bool IsLeftMouseDown() =>
		OperatingSystem.IsMacOS() && (SendMask(objc_getClass("NSEvent"), sel_registerName("pressedMouseButtons")) & 1) != 0;

	public static (double X, double Y) MouseLocation()
	{
		Point point = SendPoint(objc_getClass("NSEvent"), sel_registerName("mouseLocation"));
		return (point.X, point.Y);
	}

	private static Rect ReadRect(nint receiver, nint selector)
	{
		if (receiver == 0)
			return default;
		if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
			return SendRect(receiver, selector);
		SendRectStret(out Rect rect, receiver, selector);
		return rect;
	}

	[LibraryImport(ObjectiveC, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint objc_getClass(string name);

	[LibraryImport(ObjectiveC, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint sel_registerName(string name);

	[LibraryImport(ObjectiveC)]
	private static partial nint objc_autoreleasePoolPush();

	[LibraryImport(ObjectiveC)]
	private static partial void objc_autoreleasePoolPop(nint pool);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial nint Send(nint receiver, nint selector);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial nint SendObject(nint receiver, nint selector, nint argument);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial nint SendIndex(nint receiver, nint selector, nuint index);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial nuint SendMask(nint receiver, nint selector);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial void SetMask(nint receiver, nint selector, nuint mask);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial void SetFlag(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool value);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	[return: MarshalAs(UnmanagedType.I1)]
	private static partial bool SendReturnsBool(nint receiver, nint selector);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial Rect SendRect(nint receiver, nint selector);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend_stret")]
	private static partial void SendRectStret(out Rect rect, nint receiver, nint selector);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial Point SendPoint(nint receiver, nint selector);

	[LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
	private static partial void SetFrameNative(nint receiver, nint selector, Rect frame, [MarshalAs(UnmanagedType.I1)] bool display, [MarshalAs(UnmanagedType.I1)] bool animate);
}
