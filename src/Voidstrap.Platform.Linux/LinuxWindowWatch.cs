using System.Runtime.InteropServices;

namespace Voidstrap.Platform.Linux;

public static partial class LinuxWindowInterop
{
	private const int FocusInEvent = 9;
	private const int FocusOutEvent = 10;
	private const int DestroyNotifyEvent = 17;
	private const int UnmapNotifyEvent = 18;
	private const int ConfigureNotifyEvent = 22;
	private const nint FocusChangeEventMask = 1 << 21;
	private const int PropertyEventAtomOffset = 40;
	private const short PollInput = 1;
	private const int InterruptedCall = 4;

	public static RuntimeWindowWatch? WatchRuntimeWindow(Action changed)
	{
		if (Display == 0)
			return null;

		try
		{
			nint display = XOpenDisplay(null);
			return display == 0 ? null : new RuntimeWindowWatch(display, changed);
		}
		catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
		{
			return null;
		}
	}

	public sealed class RuntimeWindowWatch
	{
		private readonly nint _display;
		private readonly nint _activeWindowAtom;
		private readonly Action _changed;
		private nint _window;

		internal RuntimeWindowWatch(nint display, Action changed)
		{
			_display = display;
			_changed = changed;
			_activeWindowAtom = XInternAtom(display, "_NET_ACTIVE_WINDOW", false);
			_ = XSelectInput(display, XDefaultRootWindow(display), PropertyChangeEventMask);
			_ = XFlush(display);
			new Thread(Run) { IsBackground = true, Name = "Voidstrap window watch" }.Start();
		}

		public void Follow(nint window)
		{
			if (window == _window)
				return;
			if (_window != 0)
				_ = XSelectInput(_display, _window, 0);
			_window = window;
			if (window != 0)
				_ = XSelectInput(_display, window, StructureNotifyEventMask | FocusChangeEventMask);
			_ = XFlush(_display);
		}

		private void Run()
		{
			nint buffer = Marshal.AllocHGlobal(XEventBufferSize);
			try
			{
				PollDescriptor descriptor = new() { Descriptor = XConnectionNumber(_display), Events = PollInput };
				while (true)
				{
					bool changed = false;
					while (XPending(_display) > 0)
					{
						_ = XNextEvent(_display, buffer);
						changed |= IsChange(buffer);
					}
					if (changed)
						_changed();
					if (Poll(ref descriptor, 1, -1) < 0 && Marshal.GetLastPInvokeError() != InterruptedCall)
						break;
				}
			}
			catch (Exception)
			{
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
		}

		private bool IsChange(nint xEvent)
		{
			return Marshal.ReadInt32(xEvent) switch
			{
				PropertyNotifyEvent => Marshal.ReadIntPtr(xEvent, PropertyEventAtomOffset) == _activeWindowAtom,
				FocusInEvent or FocusOutEvent or DestroyNotifyEvent or UnmapNotifyEvent or MapNotifyEvent or ReparentNotifyEvent or ConfigureNotifyEvent => true,
				_ => false
			};
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct PollDescriptor
	{
		public int Descriptor;
		public short Events;
		public short Returned;
	}

	[LibraryImport("libX11.so.6")]
	private static partial int XConnectionNumber(nint display);

	[LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
	private static partial int Poll(ref PollDescriptor descriptor, nuint count, int timeout);
}
