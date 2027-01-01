using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voidstrap.Platform.MacOS;

public static partial class MacOSInputAccess
{
	private const string BundleIdentifier = "dev.voidstrap.desktop";
	private const string ListingArgument = "-listInputMonitoring";
	private const string PromptProcess = "universalAccessAuthWarn";
	private const uint ListenEvent = 1;
	private const int Denied = 1;
	private const int Unlisted = 2;
	private const int RunMilliseconds = 10000;
	private static readonly string[] InputServices = ["ListenEvent", "PostEvent", "Accessibility"];

	private static bool _requested;

	public static bool IsGranted => OperatingSystem.IsMacOS() && AXIsProcessTrusted();

	public static bool IsGrantedWithoutPrompt => OperatingSystem.IsMacOS() && (CGPreflightPostEventAccess() || (_requested && AXIsProcessTrusted()));

	public static bool CanListen => OperatingSystem.IsMacOS() && CGPreflightListenEventAccess();

	public static void Request()
	{
		if (!OperatingSystem.IsMacOS())
			return;
		_requested = true;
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
		ShowInList();
		OpenPrivacySettings("Privacy_ListenEvent");
	}

	public static void ShowInList()
	{
		if (!OperatingSystem.IsMacOS() || ListInNewProcess() != Denied || Run("/usr/bin/pgrep", "-qf", PromptProcess) == 0)
			return;
		foreach (string service in InputServices)
			Run("/usr/bin/tccutil", "reset", service, BundleIdentifier);
		ListInNewProcess();
	}

	public static bool TryList(string[] arguments, out int access)
	{
		access = 0;
		if (!OperatingSystem.IsMacOS() || !arguments.Contains(ListingArgument))
			return false;
		access = IOHIDCheckAccess(ListenEvent);
		if (access == Unlisted)
			_ = CGRequestListenEventAccess();
		return true;
	}

	private static int ListInNewProcess() => Environment.ProcessPath is string path ? Run(path, ListingArgument) : -1;

	private static int Run(string program, params string[] arguments)
	{
		using Process? process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false });
		return process != null && process.WaitForExit(RunMilliseconds) ? process.ExitCode : -1;
	}

	private static void OpenPrivacySettings(string pane) =>
		Run("/usr/bin/open", "x-apple.systempreferences:com.apple.preference.security?" + pane);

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
	private static partial bool CGPreflightPostEventAccess();

	[LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
	[return: MarshalAs(UnmanagedType.I1)]
	private static partial bool CGRequestListenEventAccess();

	[LibraryImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
	private static partial int IOHIDCheckAccess(uint request);
}
