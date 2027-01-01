using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Voidstrap.Utility
{
    public static partial class MemoryManager
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCounters
        {
            public uint Size;
            public uint PageFaultCount;
            public nuint PeakWorkingSetSize;
            public nuint WorkingSetSize;
            public nuint QuotaPeakPagedPoolUsage;
            public nuint QuotaPagedPoolUsage;
            public nuint QuotaPeakNonPagedPoolUsage;
            public nuint QuotaNonPagedPoolUsage;
            public nuint PagefileUsage;
            public nuint PeakPagefileUsage;
            public nuint PrivateUsage;
            public nuint PrivateWorkingSetSize;
            public ulong SharedCommitUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint Size;
            public uint Time;
        }

        [LibraryImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

        [LibraryImport("kernel32.dll", EntryPoint = "SetProcessWorkingSetSizeEx", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetProcessWorkingSetSizeEx(IntPtr process, nint minimum, nint maximum, uint flags);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetLastInputInfo(ref LastInputInfo info);

        private static readonly IntPtr CurrentProcess = new IntPtr(-1);

        private const int TrimLoopMs = 1000;
        private const int TrimIdleMs = 60000;
        private const int TrimBackgroundMs = 5000;
        private const int TrimMinIntervalMs = 2000;
        private const long TrimThresholdBytes = 16L * 1024 * 1024;
        private const long KeptWorkingSetBytes = 64L * 1024 * 1024;
        private const nint MinimumWorkingSetBytes = 1024 * 1024;
        private const uint HardMinimumOn = 0x1;
        private const uint HardMinimumOff = 0x2;
        private const uint HardMaximumOff = 0x8;

        private static CancellationTokenSource? _trimCts;
        private static Task? _trimTask;
        private static long _lastTrimTicks;
        private static long _lastForegroundTicks;
        private static bool _trimmedForGameplay;

        public static event Action? TrimmedForGameplay;

        private static void StartTrimLoop()
        {
            if (!Platform.IsWindows || _trimCts != null)
                return;
            CancellationTokenSource cts = new CancellationTokenSource();
            _trimCts = cts;
            _trimTask = Task.Run(() => TrimLoopAsync(cts.Token));
        }

        private static void StopTrimLoop()
        {
            CancellationTokenSource? cts = _trimCts;
            Task? task = _trimTask;
            _trimCts = null;
            _trimTask = null;
            Cancel(cts);
            Wait(task);
            cts?.Dispose();
        }

        private static async Task TrimLoopAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(StartupDelayMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            while (!token.IsCancellationRequested)
            {
                try
                {
                    TrimIfIdle();
                }
                catch
                {
                }
                try
                {
                    await Task.Delay(TrimLoopMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private const int TrimAfterNavigationMs = 700;

        private static int _navigationTrimPending;

        public static void TrimAfterNavigation()
        {
            if (!Platform.IsLinux || Interlocked.Exchange(ref _navigationTrimPending, 1) != 0)
                return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TrimAfterNavigationMs).ConfigureAwait(false);
                    if (Volatile.Read(ref _windowActive) != 0)
                        Voidstrap.UI.LinuxWindowMemory.TrimAfterNavigation();
                }
                finally
                {
                    Volatile.Write(ref _navigationTrimPending, 0);
                }
            });
        }

        private static bool TrimWorkingSet()
        {
            ProcessMemoryCounters counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
            if (!GetProcessMemoryInfo(CurrentProcess, ref counters, counters.Size) || (long)counters.PrivateWorkingSetSize < TrimThresholdBytes)
                return false;
            _lastTrimTicks = Environment.TickCount64;
            SetProcessWorkingSetSizeEx(CurrentProcess, MinimumWorkingSetBytes, MinimumWorkingSetBytes * 2, HardMinimumOff | HardMaximumOff);
            return SetProcessWorkingSetSizeEx(CurrentProcess, -1, -1, 0);
        }

        public static void KeepWorkingSet()
        {
            if (!_trimmedForGameplay)
                return;
            ProcessMemoryCounters counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
            if (!GetProcessMemoryInfo(CurrentProcess, ref counters, counters.Size))
                return;
            long kept = Math.Min((long)counters.WorkingSetSize, KeptWorkingSetBytes);
            SetProcessWorkingSetSizeEx(CurrentProcess, (nint)kept, (nint)(kept * 2), HardMinimumOn | HardMaximumOff);
        }

        private static bool HasNoInputFor(int milliseconds)
        {
            LastInputInfo input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) >= milliseconds;
        }

        private static void TrimIfIdle()
        {
            long now = Environment.TickCount64;
            bool foreground = IsAppForeground();
            if (foreground)
            {
                _lastForegroundTicks = now;
                EnsureActive();
            }
            bool gameplay = Volatile.Read(ref _gameplayActive) != 0;
            if (!gameplay)
                _trimmedForGameplay = false;
            if (_trimmedForGameplay || now - _lastTrimTicks < TrimMinIntervalMs)
                return;
            bool unused = foreground ? HasNoInputFor(TrimIdleMs) : now - _lastForegroundTicks >= TrimBackgroundMs;
            if (!unused || !TrimWorkingSet())
                return;
            _trimmedForGameplay = gameplay;
            if (gameplay)
                TrimmedForGameplay?.Invoke();
        }
    }
}
