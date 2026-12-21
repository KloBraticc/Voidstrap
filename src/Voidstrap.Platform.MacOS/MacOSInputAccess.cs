using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voidstrap.Platform.MacOS;

public static partial class MacOSInputAccess
{
	private const string BundleIdentifier = "dev.voidstrap.desktop";

	public static bool IsGranted => OperatingSystem.IsMacOS() && AXIsProcessTrusted();

	public static bool CanListen => OperatingSystem.IsMacOS() && (CGPreflightListenEventAccess() || AXIsProcessTrusted());

	public static void Request()
	{
		if (!OperatingSystem.IsMacOS())
			return;
		_ = CGRequestPostEventAccess();
		OpenPrivacySettings("Privacy_Accessibility");
	}

	public static void PromptForListening()
	{
		if (OperatingSystem.IsMacOS())
			_ = CGRequestListenEventAccess();
	}

	public static void RequestListening()
	{
		if (!OperatingSystem.IsMacOS() || CanListen)
			return;
		using (Process? reset = Process.Start(new ProcessStartInfo("/usr/bin/tccutil")
		{
			UseShellExecute = false,
			ArgumentList = { "reset", "ListenEvent", BundleIdentifier }
		}))
			reset?.WaitForExit(3000);
		_ = CGRequestListenEventAccess();
		OpenPrivacySettings("Privacy_ListenEvent");
	}

	private static void OpenPrivacySettings(string pane)
	{
		using Process? process = Process.Start(new ProcessStartInfo("/usr/bin/open")
		{
			UseShellExecute = false,
			ArgumentList = { "x-apple.systempreferences:com.apple.preference.security?" + pane }
		});
	}

	[LibraryImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")]
	[return: MarshalAs(UnmanagedType.I1)]
	private static partial bool AXIsProcessTrusted();

	[LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
	[return: MarshalAs(UnmanagedType.I1)]
	private static partial bool CGRequestPostEventAccess();

	[LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
	[return: MarshalAs(UnmanagedType.I1)]
	private static partial bool CGPreflightListenEventAccess();

	[LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
	[return: MarshalAs(UnmanagedType.I1)]
	private static partial bool CGRequestListenEventAccess();
}
