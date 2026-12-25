using System.Runtime.InteropServices;

namespace Voidstrap.Platform.Linux;

public static partial class LinuxWindowInterop
{
	public sealed class PanelDrag : IDisposable
	{
		private const int ButtonPress = 4;
		private const int ButtonRelease = 5;
		private const int MotionNotify = 6;
		private const int LocalX = 64;
		private const int LocalY = 68;
		private const int RootX = 72;
		private const int RootY = 76;
		private const int Button = 84;
		private const uint InputOnly = 2;
		private const nint DragEvents = (1 << 2) | (1 << 3) | (1 << 8);
		private readonly object _sync = new();
		private readonly nint _display;
		private readonly nint _window;
		private readonly nint _frame;
		private readonly nint _title;
		private readonly Action<PanelDrag, int, int> _released;
		private volatile bool _disposed;
		private volatile bool _dragging;
		private volatile Limits _limits;

		public sealed record Limits(int Inset, int Width, int Height, int Left, int Top, int Right, int Bottom);

		public static PanelDrag? Attach(nint window, Limits limits, Action<PanelDrag, int, int> released)
		{
			if (window == 0 || Display == 0 || IntPtr.Size != 8)
				return null;
			nint display = XOpenDisplay(null);
			return display == 0 ? null : new PanelDrag(display, window, limits, released);
		}

		private PanelDrag(nint display, nint window, Limits limits, Action<PanelDrag, int, int> released)
		{
			_display = display;
			_window = window;
			_frame = ResolveFrameWindow(display, window);
			_limits = limits;
			_released = released;
			_title = XCreateWindow(display, window, limits.Inset, 0, (uint)limits.Width, (uint)limits.Height, 0, 0, InputOnly, 0, 0, 0);
			_ = XSelectInput(display, _title, DragEvents | StructureNotifyEventMask);
			_ = XMapWindow(display, _title);
			_ = XFlush(display);
			new Thread(Watch) { IsBackground = true, Name = "Panel title drag" }.Start();
		}

		public bool IsAttachedTo(nint window) => !_disposed && _window == window;

		public bool IsDragging => _dragging;

		public void Update(Limits limits)
		{
			lock (_sync)
			{
				if (_disposed || _limits == limits)
					return;
				_limits = limits;
				_ = XMoveResizeWindow(_display, _title, limits.Inset, 0, (uint)limits.Width, (uint)limits.Height);
				_ = XFlush(_display);
			}
		}

		private void Watch()
		{
			nint buffer = Marshal.AllocHGlobal(XEventBufferSize);
			try
			{
				PollDescriptor descriptor = new() { Descriptor = XConnectionNumber(_display), Events = PollInput };
				int offsetX = 0, offsetY = 0;
				while (!_disposed)
				{
					if (XPending(_display) == 0)
					{
						if (Poll(ref descriptor, 1, 250) < 0 && Marshal.GetLastPInvokeError() != InterruptedCall)
							return;
						continue;
					}
					_ = XNextEvent(_display, buffer);
					int type = Marshal.ReadInt32(buffer);
					if (type == DestroyNotifyEvent)
						return;
					if (type != MotionNotify && Marshal.ReadInt32(buffer, Button) != 1)
						continue;
					Limits limits = _limits;
					if (type == ButtonPress)
					{
						_dragging = true;
						offsetX = Marshal.ReadInt32(buffer, LocalX) + limits.Inset;
						offsetY = Marshal.ReadInt32(buffer, LocalY);
						_ = XRaiseWindow(_display, _frame);
						_ = XFlush(_display);
					}
					else if (_dragging && type is MotionNotify or ButtonRelease)
					{
						int left = Math.Clamp(Marshal.ReadInt32(buffer, RootX) - offsetX, limits.Left, limits.Right);
						int top = Math.Clamp(Marshal.ReadInt32(buffer, RootY) - offsetY, limits.Top, limits.Bottom);
						_ = XMoveWindow(_display, _frame, left, top);
						_ = XFlush(_display);
						if (type == ButtonRelease)
						{
							_dragging = false;
							_released(this, left, top);
						}
					}
				}
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
				lock (_sync)
				{
					_disposed = true;
					_ = XCloseDisplay(_display);
				}
			}
		}

		public void Dispose() => _disposed = true;
	}

	[LibraryImport("libX11.so.6")]
	private static partial nint XCreateWindow(nint display, nint parent, int x, int y, uint width, uint height, uint borderWidth, int depth, uint windowClass, nint visual, nuint mask, nint attributes);

	[LibraryImport("libX11.so.6")]
	private static partial int XMoveWindow(nint display, nint window, int x, int y);
}
