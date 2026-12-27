using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Voidstrap.Platform.Linux;

public readonly record struct LinuxKeyEvent(ushort Code, int Value);

public interface ILinuxKeyRouter
{
	bool IsTargetFocused();

	void Route(LinuxKeyEvent input, bool focused, List<LinuxKeyEvent> output);

	void Reset();
}

public enum LinuxInputAccessState
{
	Ready,
	MissingKeyboardAccess,
	MissingUinputAccess,
	NoKeyboards,
	Unsupported
}

public sealed unsafe partial class LinuxKeyboardInterceptor : IDisposable
{
	public const string VirtualDeviceName = "Voidstrap Snap Tap";
	public const int KeyCodeCount = 0x300;
	private const string PointerDeviceName = VirtualDeviceName + " Pointer";

	private const int EventSize = 24;
	private const int MaxBatch = 64;
	private const int KeyBitmapBytes = KeyCodeCount / 8;
	private const ushort EvSyn = 0;
	private const ushort EvKey = 1;
	private const ushort EvRelative = 2;
	private const ushort EvAbsolute = 3;
	private const ushort EvLed = 0x11;
	private const ushort SynReport = 0;
	private const ushort SynDropped = 3;
	private const int LedCount = 3;
	private const int OpenReadWrite = 2;
	private const int OpenReadOnly = 0;
	private const int ReadAccess = 4;
	private const int OpenWriteOnly = 1;
	private static readonly int OpenNonBlocking = Voidstrap.Core.UnixSystem.OpenNonBlocking;
	private static readonly int OpenCloseOnExec = Voidstrap.Core.UnixSystem.OpenCloseOnExec;
	private static readonly int OpenCreate = Voidstrap.Core.UnixSystem.OpenCreate;
	private const short PollIn = 1;
	private const int LockExclusive = 2;
	private const int LockNonBlocking = 4;
	private const int NoDevice = 19;
	private const int Interrupted = 4;
	private const long ScanIntervalMs = 2000;
	private const int FocusPollMs = 50;
	private const int EngagePollMs = 50;
	private const int IdlePollMs = 250;
	private const long OwnershipRetryMs = 2000;
	private const long HandoverRetryMs = 50;
	private const int HandoverRetries = 40;

	private static readonly nuint EviocGrab = HostSystem.IsFreeBSD ? 0x20044590U : 0x40044590U;
	private static readonly nuint EviocGetKeyState = HostSystem.IsFreeBSD ? 0x40604518U : 0x80604518U;
	private static readonly nuint EviocGetKeyBits = HostSystem.IsFreeBSD ? 0x40604521U : 0x80604521U;
	private static readonly nuint EviocGetEventBits = HostSystem.IsFreeBSD ? 0x40044520U : 0x80044520U;
	private static readonly nuint EviocGetAbsoluteBits = HostSystem.IsFreeBSD ? 0x40084523U : 0x80084523U;
	private const ulong AbsolutePointerBits = 0b11;
	private const int ButtonLeft = 0x110;
	private const int RelativeCount = 16;
	private static readonly nuint EviocGetName = HostSystem.IsFreeBSD ? 0x41004506U : 0x81004506U;
	private static readonly nuint UiSetEventBit = HostSystem.IsFreeBSD ? 0x20045564U : 0x40045564U;
	private static readonly nuint UiSetKeyBit = HostSystem.IsFreeBSD ? 0x20045565U : 0x40045565U;
	private static readonly nuint UiSetRelativeBit = HostSystem.IsFreeBSD ? 0x20045566U : 0x40045566U;
	private static readonly nuint UiSetLedBit = HostSystem.IsFreeBSD ? 0x20045569U : 0x40045569U;
	private static readonly nuint UiDeviceSetup = HostSystem.IsFreeBSD ? 0x805c5503U : 0x405c5503U;
	private static readonly nuint UiDeviceCreate = HostSystem.IsFreeBSD ? 0x20005501U : 0x5501U;
	private static readonly nuint UiDeviceDestroy = HostSystem.IsFreeBSD ? 0x20005502U : 0x5502U;

	private static readonly ushort[] KeyboardProbeKeys = [30, 31, 32, 17, 44, 57, 28];
	private static readonly (int First, int Last)[] KeyRanges = [(1, 0xFF), (0x160, 0x21F), (0x230, 0x2BF)];
	private static readonly (int First, int Last)[] ButtonRanges = [(0x110, 0x117)];

	private readonly ILinuxKeyRouter _router;
	private readonly Action<string>? _log;
	private readonly Func<string, bool> _deviceFilter;
	private readonly Dictionary<string, Device> _devices = new(StringComparer.Ordinal);
	private readonly List<LinuxKeyEvent> _routed = new(16);
	private readonly List<LinuxKeyEvent> _pending = new(32);
	private readonly List<(ushort Type, ushort Code, int Value)> _pointerPending = new(8);
	private readonly bool[] _emitted = new bool[KeyCodeCount];
	private readonly byte[] _eventBuffer = new byte[EventSize * 64];
	private readonly byte[] _ledBuffer = new byte[EventSize * 16];
	private readonly Dictionary<string, DateTime> _ignoredNodes = new(StringComparer.Ordinal);
	private readonly object _gate = new();
	private Thread? _thread;
	private Thread? _focusThread;
	private volatile bool _stopping;
	private volatile bool _targetFocused;
	private System.Runtime.GCLatencyMode? _latencyBefore;
	private int _wakeRead = -1;
	private int _wakeWrite = -1;
	private int _uinput = -1;
	private int _pointer = -1;
	private int _lockFile = -1;
	private bool _grabbed;
	private bool _focused;
	private bool _ownershipReported;
	private bool _grabFailureReported;
	private long _grabRetryAt;

	private sealed class Device
	{
		public Device(string path, string name, int descriptor)
		{
			Path = path;
			Name = name;
			Descriptor = descriptor;
		}

		public string Path { get; }
		public string Name { get; }
		public int Descriptor { get; }
		public bool Writable { get; init; }
		public bool Grabbed { get; set; }
		public bool[] Down { get; } = new bool[KeyCodeCount];
	}

	public LinuxKeyboardInterceptor(ILinuxKeyRouter router, Action<string>? log = null, Func<string, bool>? deviceFilter = null)
	{
		_router = router;
		_log = log;
		_deviceFilter = deviceFilter ?? (static _ => true);
	}

	public bool IsGrabbed => _grabbed;

	public static LinuxInputAccessState CheckAccess()
	{
		if (!HostSystem.UsesLinuxHost)
			return LinuxInputAccessState.Unsupported;
		if (!File.Exists("/dev/uinput") && !File.Exists("/dev/input/uinput"))
			return HostSystem.IsFreeBSD ? LinuxInputAccessState.MissingUinputAccess : LinuxInputAccessState.Unsupported;

		try
		{
			int probe = open(UinputPath(), OpenWriteOnly | OpenNonBlocking | OpenCloseOnExec, 0);
			if (probe < 0)
				return LinuxInputAccessState.MissingUinputAccess;
			_ = close(probe);

			bool anyKeyboard = false;
			bool anyUnreadable = false;
			foreach (string path in EnumerateEventNodes().OrderByDescending(IsLikelyKeyboardNode))
			{
				// Closing an input device takes the kernel around 15 ms, so only one keyboard is opened and the rest is just asked for
				if (anyKeyboard && access(path, ReadAccess) == 0)
					continue;
				int descriptor = open(path, OpenReadOnly | OpenNonBlocking | OpenCloseOnExec, 0);
				if (descriptor < 0)
				{
					if (HostSystem.IsFreeBSD)
						anyUnreadable = true;
					else if (IsLikelyKeyboardNode(path))
						return LinuxInputAccessState.MissingKeyboardAccess;
					continue;
				}
				try
				{
					if (IsKeyboard(descriptor, out _) && !IsOwnDevice(ReadName(descriptor)))
						anyKeyboard = true;
				}
				finally
				{
					_ = close(descriptor);
				}
			}
			return anyKeyboard
				? LinuxInputAccessState.Ready
				: anyUnreadable ? LinuxInputAccessState.MissingKeyboardAccess : LinuxInputAccessState.NoKeyboards;
		}
		catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
		{
			return LinuxInputAccessState.Unsupported;
		}
	}

	public bool Start()
	{
		lock (_gate)
		{
			if (_thread != null)
				return true;
			int* descriptors = stackalloc int[2];
			if (pipe2(descriptors, OpenNonBlocking | OpenCloseOnExec) != 0)
			{
				Log("Snap Tap could not create its wake pipe");
				return false;
			}
			_wakeRead = descriptors[0];
			_wakeWrite = descriptors[1];
			_stopping = false;
			_thread = new Thread(Run)
			{
				IsBackground = true,
				Name = "Voidstrap Snap Tap",
				Priority = ThreadPriority.Highest
			};
			_focusThread = new Thread(WatchFocus)
			{
				IsBackground = true,
				Name = "Voidstrap Snap Tap focus"
			};
			_thread.Start();
			_focusThread.Start();
			return true;
		}
	}

	public void Dispose()
	{
		Thread? thread;
		Thread? focusThread;
		lock (_gate)
		{
			thread = _thread;
			focusThread = _focusThread;
			_thread = null;
			_focusThread = null;
			_stopping = true;
		}
		if (thread == null)
			return;
		Wake();
		if (!thread.Join(2000))
		{
			Log("Snap Tap input thread did not stop in time");
			return;
		}
		if (focusThread != null && !focusThread.Join(2000))
			Log("Snap Tap focus watcher did not stop in time");
		CloseDescriptor(ref _wakeRead);
		CloseDescriptor(ref _wakeWrite);
	}

	private void Run()
	{
		try
		{
			if (!AcquireOwnership())
				return;
			if (!CreateVirtualKeyboard())
				return;
			Log("Snap Tap virtual keyboard ready, waiting for Sober focus");
			Loop();
		}
		catch (Exception ex)
		{
			Log("Snap Tap input thread stopped: " + ex.Message);
		}
		finally
		{
			Release();
		}
	}

	private bool AcquireOwnership()
	{
		string directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime ? runtime : Path.GetTempPath();
		string path = Path.Combine(directory, "voidstrap-snaptap.lock");
		_lockFile = open(path, OpenReadWrite | OpenCreate | OpenCloseOnExec, 384);
		if (_lockFile < 0)
		{
			Log("Snap Tap could not open its lock file, continuing without it");
			return true;
		}
		for (int attempt = 0; !_stopping; attempt++)
		{
			if (flock(_lockFile, LockExclusive | LockNonBlocking) == 0)
				return true;
			// The one that was just switched off in this process still closes its devices
			if (attempt < HandoverRetries)
			{
				WaitForWake(HandoverRetryMs);
				continue;
			}
			if (!_ownershipReported)
			{
				_ownershipReported = true;
				Log("Another Voidstrap process owns Snap Tap, taking over when it exits");
			}
			WaitForWake(OwnershipRetryMs);
		}
		return false;
	}

	private bool CreateVirtualKeyboard()
	{
		_uinput = CreateVirtualDevice(VirtualDeviceName, 0x5354, KeyRanges, pointer: false);
		return _uinput >= 0;
	}

	private int CreateVirtualDevice(string name, ushort product, (int First, int Last)[] keys, bool pointer)
	{
		int descriptor = open(UinputPath(), OpenReadWrite | OpenNonBlocking | OpenCloseOnExec, 0);
		if (descriptor < 0)
		{
			Log("Snap Tap cannot open /dev/uinput, error " + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture));
			return -1;
		}
		_ = ioctl(descriptor, UiSetEventBit, EvKey);
		_ = ioctl(descriptor, UiSetEventBit, EvSyn);
		foreach ((int first, int last) in keys)
		{
			for (int code = first; code <= last; code++)
				_ = ioctl(descriptor, UiSetKeyBit, code);
		}
		if (pointer)
		{
			_ = ioctl(descriptor, UiSetEventBit, EvRelative);
			for (int axis = 0; axis < RelativeCount; axis++)
				_ = ioctl(descriptor, UiSetRelativeBit, axis);
		}
		else
		{
			_ = ioctl(descriptor, UiSetEventBit, EvLed);
			for (int led = 0; led < LedCount; led++)
				_ = ioctl(descriptor, UiSetLedBit, led);
		}

		byte* setup = stackalloc byte[92];
		new Span<byte>(setup, 92).Clear();
		*(ushort*)setup = 0x06;
		*(ushort*)(setup + 2) = 0x5654;
		*(ushort*)(setup + 4) = product;
		*(ushort*)(setup + 6) = 1;
		Encoding.ASCII.GetBytes(name, new Span<byte>(setup + 8, 79));
		if (ioctl(descriptor, UiDeviceSetup, setup) < 0 || ioctl(descriptor, UiDeviceCreate, 0) < 0)
		{
			Log("Snap Tap could not create " + name + ", error " + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture));
			_ = close(descriptor);
			return -1;
		}
		return descriptor;
	}

	private void WatchFocus()
	{
		while (!_stopping)
		{
			bool focused;
			try
			{
				focused = _router.IsTargetFocused();
			}
			catch (Exception)
			{
				focused = false;
			}
			if (focused != _targetFocused)
			{
				_targetFocused = focused;
				Wake();
			}
			Thread.Sleep(FocusPollMs);
		}
	}

	private void Loop()
	{
		long nextScan = 0;
		PollDescriptor* descriptors = stackalloc PollDescriptor[64];
		string[] paths = new string[64];
		while (!_stopping)
		{
			long now = Environment.TickCount64;
			if (now >= nextScan)
			{
				nextScan = now + ScanIntervalMs;
				ScanDevices();
			}
			UpdateFocus();

			int count = 0;
			descriptors[count++] = new PollDescriptor { Descriptor = _wakeRead, Events = PollIn };
			descriptors[count++] = new PollDescriptor { Descriptor = _uinput, Events = PollIn };
			foreach (Device device in _devices.Values)
			{
				if (count >= 64)
					break;
				paths[count] = device.Path;
				descriptors[count++] = new PollDescriptor { Descriptor = device.Descriptor, Events = PollIn };
			}

			int timeout = _focused && !_grabbed ? EngagePollMs : IdlePollMs;
			int ready = poll(descriptors, (nuint)count, timeout);
			if (ready < 0)
			{
				if (Marshal.GetLastPInvokeError() == Interrupted)
					continue;
				throw new IOException("waiting for keyboard input failed");
			}
			if (ready == 0)
				continue;

			if ((descriptors[0].ReturnedEvents & PollIn) != 0)
				DrainWake();
			if ((descriptors[1].ReturnedEvents & PollIn) != 0)
				ForwardLeds();
			for (int index = 2; index < count; index++)
			{
				if (descriptors[index].ReturnedEvents == 0)
					continue;
				if (_devices.TryGetValue(paths[index], out Device? device))
					ReadDevice(device);
			}
		}
	}

	private void UpdateFocus()
	{
		bool focused = _targetFocused;
		if (focused != _focused)
		{
			_focused = focused;
			Log(focused ? "Sober focused, Snap Tap engaged" : "Sober unfocused, Snap Tap idle");
		}

		if (focused && !_grabbed && _devices.Count > 0 && Environment.TickCount64 >= _grabRetryAt && PhysicalKeysIdle())
			Grab(true);
		else if (!focused && _grabbed && PhysicalKeysIdle() && !AnyEmitted())
			Grab(false);
	}

	private void Grab(bool grab)
	{
		if (!grab)
			ReleaseEmitted();
		int grabbed = 0;
		foreach (Device device in _devices.Values)
		{
			device.Grabbed = ioctl(device.Descriptor, EviocGrab, grab ? 1 : 0) == 0 && grab;
			if (device.Grabbed)
				grabbed++;
			if (grab)
				DiscardPending(device);
		}
		_grabbed = grab && grabbed > 0;
		_router.Reset();
		Array.Clear(_emitted);
		SetLowLatency(_grabbed);
		if (grab && grabbed == 0)
		{
			_grabRetryAt = Environment.TickCount64 + ScanIntervalMs;
			if (!_grabFailureReported)
			{
				_grabFailureReported = true;
				Log("Snap Tap could not take over the keyboard, another program may be holding it");
			}
			return;
		}
		_grabFailureReported = false;
		Log(grab ? "Keyboard taken over for Snap Tap on " + grabbed.ToString(CultureInfo.InvariantCulture) + " device(s)" : "Keyboard handed back to the desktop");
	}

	private void SetLowLatency(bool enabled)
	{
		try
		{
			if (enabled)
			{
				_latencyBefore ??= System.Runtime.GCSettings.LatencyMode;
				System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
			}
			else if (_latencyBefore is { } previous)
			{
				System.Runtime.GCSettings.LatencyMode = previous;
				_latencyBefore = null;
			}
		}
		catch (Exception)
		{
		}
	}

	private static DateTime NodeStamp(string path)
	{
		try
		{
			return File.GetLastWriteTimeUtc(path);
		}
		catch (Exception)
		{
			return DateTime.MinValue;
		}
	}

	private void ScanDevices()
	{
		HashSet<string> present = new(StringComparer.Ordinal);
		foreach (string path in EnumerateEventNodes())
		{
			present.Add(path);
			if (_devices.ContainsKey(path))
				continue;
			DateTime stamp = NodeStamp(path);
			if (_ignoredNodes.TryGetValue(path, out DateTime ignoredStamp) && ignoredStamp == stamp)
				continue;
			bool writable = true;
			int descriptor = open(path, OpenReadWrite | OpenNonBlocking | OpenCloseOnExec, 0);
			if (descriptor < 0)
			{
				writable = false;
				descriptor = open(path, OpenReadOnly | OpenNonBlocking | OpenCloseOnExec, 0);
			}
			if (descriptor < 0)
				continue;
			string name = ReadName(descriptor);
			if (IsOwnDevice(name) || !IsKeyboard(descriptor, out bool pointer) || !_deviceFilter(name))
			{
				_ = close(descriptor);
				_ignoredNodes[path] = stamp;
				continue;
			}
			if (pointer && _pointer < 0)
				_pointer = CreateVirtualDevice(PointerDeviceName, 0x5355, ButtonRanges, pointer: true);
			if (pointer && _pointer < 0)
			{
				_ = close(descriptor);
				_ignoredNodes[path] = stamp;
				continue;
			}
			_ignoredNodes.Remove(path);
			Device device = new(path, name, descriptor) { Writable = writable };
			_devices[path] = device;
			Log("Snap Tap watching keyboard " + name);
		}

		foreach (string path in _devices.Keys.Where(path => !present.Contains(path)).ToList())
			RemoveDevice(path);
		if (_grabbed)
			GrabNewDevices();
		foreach (string path in _ignoredNodes.Keys.Where(path => !present.Contains(path)).ToList())
			_ignoredNodes.Remove(path);
	}

	private void GrabNewDevices()
	{
		foreach (Device device in _devices.Values)
		{
			if (device.Grabbed || !PhysicalKeysIdle(device) || ioctl(device.Descriptor, EviocGrab, 1) != 0)
				continue;
			device.Grabbed = true;
			DiscardPending(device);
		}
	}

	private void RemoveDevice(string path)
	{
		if (!_devices.Remove(path, out Device? device))
			return;
		_ = close(device.Descriptor);
		if (device.Grabbed)
			Resynchronize();
		Log("Snap Tap stopped watching keyboard " + device.Name);
	}

	private void ReadDevice(Device device)
	{
		while (true)
		{
			nint read;
			fixed (byte* buffer = _eventBuffer)
				read = LibcRead(device.Descriptor, buffer, (nuint)_eventBuffer.Length);
			if (read < 0)
			{
				int error = Marshal.GetLastPInvokeError();
				if (error == NoDevice)
					RemoveDevice(device.Path);
				return;
			}
			if (read == 0)
				return;
			if (!device.Grabbed)
			{
				if (read < _eventBuffer.Length)
					return;
				continue;
			}

			for (int offset = 0; offset + EventSize <= read; offset += EventSize)
			{
				ushort type = BitConverter.ToUInt16(_eventBuffer, offset + 16);
				ushort code = BitConverter.ToUInt16(_eventBuffer, offset + 18);
				int value = BitConverter.ToInt32(_eventBuffer, offset + 20);
				if (type == EvKey && code < KeyCodeCount)
				{
					if (value == 1)
						device.Down[code] = true;
					else if (value == 0)
						device.Down[code] = false;
					if (IsButton(code))
						_pointerPending.Add((type, code, value));
					else
						RouteKey(code, value);
				}
				else if (type == EvRelative)
				{
					_pointerPending.Add((type, code, value));
				}
				else if (type == EvSyn && code == SynReport)
				{
					Flush();
				}
				else if (type == EvSyn && code == SynDropped)
				{
					Resynchronize();
					break;
				}
			}
			if (read < _eventBuffer.Length)
				return;
		}
	}

	private void RouteKey(ushort code, int value)
	{
		_routed.Clear();
		_router.Route(new LinuxKeyEvent(code, value), _focused, _routed);
		_pending.AddRange(_routed);
	}

	private void Resynchronize()
	{
		_pending.Clear();
		_pointerPending.Clear();
		ReleaseEmitted();
		_router.Reset();
		foreach (Device device in _devices.Values)
		{
			if (!device.Grabbed)
				continue;
			SyncKeyState(device);
			for (ushort code = 1; code < KeyCodeCount; code++)
			{
				if (device.Down[code] && !IsButton(code))
					RouteKey(code, 1);
			}
		}
		for (int code = ButtonRanges[0].First; code <= ButtonRanges[0].Last; code++)
			_pointerPending.Add((EvKey, (ushort)code, _devices.Values.Any(device => device.Grabbed && device.Down[code]) ? 1 : 0));
		Flush();
	}

	private void Flush()
	{
		FlushPointer();
		if (_pending.Count == 0)
			return;
		byte* buffer = stackalloc byte[EventSize * MaxBatch];
		int written = 0;
		foreach (LinuxKeyEvent key in _pending)
		{
			if (written == MaxBatch - 1)
				break;
			if (key.Code is 0 or >= KeyCodeCount)
				continue;
			int value = key.Value == 2 && !_emitted[key.Code] ? 1 : key.Value;
			_emitted[key.Code] = value != 0;
			WriteEvent(buffer + written * EventSize, EvKey, key.Code, value);
			written++;
		}
		_pending.Clear();
		Send(_uinput, buffer, written);
	}

	private void FlushPointer()
	{
		if (_pointerPending.Count == 0)
			return;
		byte* buffer = stackalloc byte[EventSize * MaxBatch];
		int written = 0;
		foreach ((ushort type, ushort code, int value) in _pointerPending)
		{
			if (written == MaxBatch - 1)
				break;
			WriteEvent(buffer + written * EventSize, type, code, value);
			written++;
		}
		_pointerPending.Clear();
		Send(_pointer, buffer, written);
	}

	private static void Send(int descriptor, byte* buffer, int count)
	{
		if (descriptor < 0 || count == 0)
			return;
		WriteEvent(buffer + count * EventSize, EvSyn, SynReport, 0);
		_ = LibcWrite(descriptor, buffer, (nuint)((count + 1) * EventSize));
	}

	private static bool IsButton(ushort code) => code >= ButtonRanges[0].First && code <= ButtonRanges[0].Last;

	private static bool IsOwnDevice(string name) => name.StartsWith(VirtualDeviceName, StringComparison.Ordinal);

	private void ReleaseEmitted()
	{
		if (_uinput < 0)
			return;
		byte* buffer = stackalloc byte[EventSize * 2];
		for (ushort code = 1; code < KeyCodeCount; code++)
		{
			if (!_emitted[code])
				continue;
			_emitted[code] = false;
			WriteEvent(buffer, EvKey, code, 0);
			WriteEvent(buffer + EventSize, EvSyn, SynReport, 0);
			_ = LibcWrite(_uinput, buffer, EventSize * 2);
		}
	}

	private bool AnyEmitted()
	{
		foreach (bool down in _emitted)
		{
			if (down)
				return true;
		}
		return false;
	}

	private void ForwardLeds()
	{
		byte[] buffer = _ledBuffer;
		byte* message = stackalloc byte[EventSize * 2];
		while (true)
		{
			nint read;
			fixed (byte* data = buffer)
				read = LibcRead(_uinput, data, (nuint)buffer.Length);
			if (read <= 0)
				return;
			for (int offset = 0; offset + EventSize <= read; offset += EventSize)
			{
				ushort type = BitConverter.ToUInt16(buffer, offset + 16);
				if (type != EvLed)
					continue;
				ushort code = BitConverter.ToUInt16(buffer, offset + 18);
				int value = BitConverter.ToInt32(buffer, offset + 20);
				WriteEvent(message, EvLed, code, value);
				WriteEvent(message + EventSize, EvSyn, SynReport, 0);
				foreach (Device device in _devices.Values)
				{
					if (device.Writable)
						_ = LibcWrite(device.Descriptor, message, EventSize * 2);
				}
			}
			if (read < buffer.Length)
				return;
		}
	}

	private bool PhysicalKeysIdle()
	{
		foreach (Device device in _devices.Values)
		{
			if (device.Grabbed ? !TrackedKeysIdle(device) : !_grabbed && !PhysicalKeysIdle(device))
				return false;
		}
		return true;
	}

	private static bool TrackedKeysIdle(Device device)
	{
		foreach (bool down in device.Down)
		{
			if (down)
				return false;
		}
		return true;
	}

	private static bool PhysicalKeysIdle(Device device)
	{
		SyncKeyState(device);
		return TrackedKeysIdle(device);
	}

	private static void SyncKeyState(Device device)
	{
		byte* state = stackalloc byte[KeyBitmapBytes];
		new Span<byte>(state, KeyBitmapBytes).Clear();
		if (ioctl(device.Descriptor, EviocGetKeyState, state) < 0)
		{
			Array.Clear(device.Down);
			return;
		}
		for (int code = 0; code < KeyCodeCount; code++)
			device.Down[code] = (state[code / 8] & (1 << (code % 8))) != 0;
	}

	private void DiscardPending(Device device)
	{
		fixed (byte* buffer = _eventBuffer)
		{
			while (LibcRead(device.Descriptor, buffer, (nuint)_eventBuffer.Length) > 0)
			{
			}
		}
	}

	private void Release()
	{
		try
		{
			if (_grabbed)
				Grab(false);
		}
		catch (Exception)
		{
		}
		foreach (Device device in _devices.Values.ToList())
		{
			_ = ioctl(device.Descriptor, EviocGrab, 0);
			_ = close(device.Descriptor);
		}
		_devices.Clear();
		SetLowLatency(false);
		if (_uinput >= 0)
		{
			_ = ioctl(_uinput, UiDeviceDestroy, 0);
			CloseDescriptor(ref _uinput);
		}
		if (_pointer >= 0)
		{
			_ = ioctl(_pointer, UiDeviceDestroy, 0);
			CloseDescriptor(ref _pointer);
		}
		CloseDescriptor(ref _lockFile);
		Log("Snap Tap released the keyboard");
	}

	private void Wake()
	{
		int descriptor = _wakeWrite;
		if (descriptor < 0)
			return;
		byte signal = 1;
		_ = LibcWrite(descriptor, &signal, 1);
	}

	private void DrainWake()
	{
		byte* buffer = stackalloc byte[32];
		while (LibcRead(_wakeRead, buffer, 32) > 0)
		{
		}
	}

	private void WaitForWake(long milliseconds)
	{
		PollDescriptor descriptor = new() { Descriptor = _wakeRead, Events = PollIn };
		if (poll(&descriptor, 1, (int)milliseconds) > 0)
			DrainWake();
	}

	private void Log(string message)
	{
		_log?.Invoke(message);
	}

	private static void WriteEvent(byte* target, ushort type, ushort code, int value)
	{
		new Span<byte>(target, EventSize).Clear();
		*(ushort*)(target + 16) = type;
		*(ushort*)(target + 18) = code;
		*(int*)(target + 20) = value;
	}

	private static void CloseDescriptor(ref int descriptor)
	{
		if (descriptor >= 0)
			_ = close(descriptor);
		descriptor = -1;
	}

	private static string UinputPath()
	{
		return File.Exists("/dev/uinput") ? "/dev/uinput" : "/dev/input/uinput";
	}

	private static IEnumerable<string> EnumerateEventNodes()
	{
		if (!Directory.Exists("/dev/input"))
			return [];
		return Directory.EnumerateFiles("/dev/input", "event*")
			.OrderBy(path => int.TryParse(Path.GetFileName(path).AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : int.MaxValue);
	}

	private static bool IsLikelyKeyboardNode(string path)
	{
		try
		{
			string folder = "/sys/class/input/" + Path.GetFileName(path) + "/device/capabilities/";
			string[] words = File.ReadAllText(folder + "key").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (words.Length == 0)
				return false;
			ulong lowest = ulong.Parse(words[^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
			return (lowest & (1UL << 30)) != 0
				&& (lowest & (1UL << 57)) != 0
				&& (File.ReadAllText(folder + "rel").Trim() == "0" || File.ReadAllText(folder + "led").Trim() != "0");
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool IsKeyboard(int descriptor, out bool pointer)
	{
		pointer = false;
		uint types = 0;
		if (ioctl(descriptor, EviocGetEventBits, &types) < 0)
			return false;
		ulong absolute = 0;
		if ((types & (1u << EvAbsolute)) != 0 && (ioctl(descriptor, EviocGetAbsoluteBits, &absolute) < 0 || (absolute & AbsolutePointerBits) != 0))
			return false;

		byte* bits = stackalloc byte[KeyBitmapBytes];
		new Span<byte>(bits, KeyBitmapBytes).Clear();
		if (ioctl(descriptor, EviocGetKeyBits, bits) < 0)
			return false;
		pointer = (types & (1u << EvRelative)) != 0 || (bits[ButtonLeft / 8] & (1 << (ButtonLeft % 8))) != 0;
		if (pointer && (types & (1u << EvLed)) == 0)
			return false;
		foreach (ushort key in KeyboardProbeKeys)
		{
			if ((bits[key / 8] & (1 << (key % 8))) == 0)
				return false;
		}
		return true;
	}

	private static string ReadName(int descriptor)
	{
		byte* name = stackalloc byte[256];
		new Span<byte>(name, 256).Clear();
		int length = ioctl(descriptor, EviocGetName, name);
		if (length <= 0)
			return string.Empty;
		return Encoding.UTF8.GetString(name, Math.Min(length, 256)).TrimEnd('\0');
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct PollDescriptor
	{
		public int Descriptor;
		public short Events;
		public short ReturnedEvents;
	}

	[LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int open(string path, int flags, int mode);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int close(int descriptor);

	[LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int access(string path, int mode);

	[LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
	private static partial nint LibcRead(int descriptor, void* buffer, nuint count);

	[LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
	private static partial nint LibcWrite(int descriptor, void* buffer, nuint count);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int ioctl(int descriptor, nuint request, nint argument);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int ioctl(int descriptor, nuint request, void* argument);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int poll(PollDescriptor* descriptors, nuint count, int timeout);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int pipe2(int* descriptors, int flags);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int flock(int descriptor, int operation);
}
