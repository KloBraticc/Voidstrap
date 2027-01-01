using System.Runtime.InteropServices;

namespace Voidstrap.Integrations
{
    internal static partial class RawMouse
    {
        private const uint InBackground = 0x100;
        private const uint Remove = 0x1;
        private const uint WaitingInput = 0x400;
        private const uint WithoutLimit = 0xFFFFFFFF;
        private const uint InputArrived = 1;
        private const ushort AbsolutePosition = 1;
        private const uint BufferBytes = 4096;
        private const int BatchMilliseconds = 8;
        private static readonly nint MessageOnly = -3;

        private static readonly Lock Gate = new();
        private static Action<MouseReport>? _listeners;
        private static Action<MouseReport>? _batchListeners;
        private static ManualResetEvent? _stop;
        private static Thread? _thread;

        [StructLayout(LayoutKind.Sequential)]
        private struct Registration
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public nint Target;
        }

        [StructLayout(LayoutKind.Explicit, Size = 48)]
        private struct RawInput
        {
            [FieldOffset(0)]
            public uint Type;

            [FieldOffset(4)]
            public uint Size;

            [FieldOffset(24)]
            public ushort Flags;

            [FieldOffset(28)]
            public ushort Buttons;

            [FieldOffset(36)]
            public int DeltaX;

            [FieldOffset(40)]
            public int DeltaY;
        }

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool RegisterRawInputDevices(in Registration device, uint count, uint size);

        [LibraryImport("user32.dll")]
        private static unsafe partial uint GetRawInputBuffer(byte* data, ref uint size, uint headerSize);

        [LibraryImport("user32.dll")]
        private static partial uint GetQueueStatus(uint flags);

        [LibraryImport("user32.dll")]
        private static partial uint MsgWaitForMultipleObjectsEx(uint count, in nint handle, uint milliseconds, uint wakeMask, uint flags);

        [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateWindow(
            uint extendedStyle,
            string className,
            string? name,
            uint style,
            int x,
            int y,
            int width,
            int height,
            nint parent,
            nint menu,
            nint instance,
            nint parameter
        );

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool DestroyWindow(nint window);

        public static event Action<MouseReport> Reported
        {
            add
            {
                lock (Gate)
                {
                    _listeners += value;
                    Start();
                }
            }
            remove
            {
                lock (Gate)
                {
                    _listeners -= value;
                    StopIfUnused();
                }
            }
        }

        public static event Action<MouseReport> ReportedInBatches
        {
            add
            {
                lock (Gate)
                {
                    _batchListeners += value;
                    Start();
                }
            }
            remove
            {
                lock (Gate)
                {
                    _batchListeners -= value;
                    StopIfUnused();
                }
            }
        }

        private static void Start()
        {
            if (_stop != null)
                return;
            Thread? previous = _thread;
            ManualResetEvent stop = new(false);
            _stop = stop;
            _thread = new Thread(() => Listen(previous, stop))
            {
                Name = "RawMouse",
                IsBackground = true,
                Priority = ThreadPriority.Highest,
            };
            _thread.Start();
        }

        private static void StopIfUnused()
        {
            if (_listeners != null || _batchListeners != null)
                return;
            _stop?.Set();
            _stop = null;
        }

        private static void Listen(Thread? previous, ManualResetEvent stop)
        {
            const string LOG_IDENT = "RawMouse::Listen";
            previous?.Join();
            nint window = 0;
            try
            {
                window = CreateWindow(0, "Message", null, 0, 0, 0, 0, 0, MessageOnly, 0, 0, 0);
                if (window == 0 || !Register(InBackground, window))
                {
                    App.Logger.WriteWarning(LOG_IDENT, "Windows refused the mouse input registration, error " + Marshal.GetLastPInvokeError());
                    return;
                }
                nint handle = stop.SafeWaitHandle.DangerousGetHandle();
                while (MsgWaitForMultipleObjectsEx(1, in handle, WithoutLimit, WaitingInput, 0) == InputArrived)
                {
                    GetQueueStatus(WaitingInput);
                    ReadReports();
                    if (_listeners == null && stop.WaitOne(BatchMilliseconds))
                        break;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
            finally
            {
                Register(Remove, 0);
                if (window != 0)
                    DestroyWindow(window);
                stop.Dispose();
            }
        }

        private static bool Register(uint flags, nint target)
        {
            var device = new Registration { UsagePage = 1, Usage = 2, Flags = flags, Target = target };
            return RegisterRawInputDevices(in device, 1, (uint)Marshal.SizeOf<Registration>());
        }

        private static unsafe void ReadReports()
        {
            byte* buffer = stackalloc byte[(int)BufferBytes];
            while (true)
            {
                uint size = BufferBytes;
                uint count = GetRawInputBuffer(buffer, ref size, 24);
                if (count is 0 or uint.MaxValue)
                    return;
                double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
                byte* entry = buffer;
                for (uint i = 0; i < count; i++)
                {
                    ref RawInput input = ref *(RawInput*)entry;
                    if (input.Type == 0)
                    {
                        bool absolute = (input.Flags & AbsolutePosition) != 0;
                        var report = new MouseReport(now, absolute ? 0 : input.DeltaX, absolute ? 0 : input.DeltaY, input.Buttons);
                        _listeners?.Invoke(report);
                        _batchListeners?.Invoke(report);
                    }
                    entry += (input.Size + 7) & ~7u;
                }
            }
        }
    }
}
