using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Overlays
{
    internal static partial class CompositorPriority
    {
        public const int BelowNormal = -1;
        public const int Normal = 0;
        public const int Highest = 2;
        public const int TimeCritical = 15;

        private const int PowerThrottling = 3;
        private const uint ExecutionSpeed = 1;
        private const int NormalGpuClass = 2;
        private const int HighGpuClass = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [LibraryImport("kernel32.dll")]
        private static partial IntPtr GetCurrentThread();

        [LibraryImport("kernel32.dll")]
        private static partial IntPtr GetCurrentProcess();

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetThreadPriority(IntPtr thread, int priority);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetThreadInformation(IntPtr thread, int informationClass, in PowerThrottlingState information, int size);

        [LibraryImport("gdi32.dll")]
        private static partial int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priorityClass);

        public static void SetThread(int priority) => SetThreadPriority(GetCurrentThread(), priority);

        public static bool SetGpu(bool high) =>
            D3DKMTSetProcessSchedulingPriorityClass(GetCurrentProcess(), high ? HighGpuClass : NormalGpuClass) == 0;

        public static void LeaveEfficiencyMode()
        {
            var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed };
            SetThreadInformation(GetCurrentThread(), PowerThrottling, in state, Marshal.SizeOf<PowerThrottlingState>());
        }
    }
}
