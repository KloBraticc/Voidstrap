using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed partial class SlotTimer : WaitHandle
    {
        private const uint HighResolution = 2;
        private const uint AllAccess = 0x1F0003;

        public SlotTimer()
        {
            IntPtr handle = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, HighResolution, AllAccess);
            if (handle == IntPtr.Zero)
                throw new Win32Exception();
            SafeWaitHandle = new SafeWaitHandle(handle, true);
        }

        public void Start(double milliseconds)
        {
            long due = -(long)Math.Max(1, milliseconds * 10000);
            if (!SetWaitableTimer(SafeWaitHandle, in due, 0, IntPtr.Zero, IntPtr.Zero, false))
                throw new Win32Exception();
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWaitableTimer(
            SafeWaitHandle timer,
            in long dueTime,
            int period,
            IntPtr completionRoutine,
            IntPtr argument,
            [MarshalAs(UnmanagedType.Bool)] bool resume
        );
    }
}
