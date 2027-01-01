using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Overlays
{
    internal static unsafe partial class RobloxWindowFinder
    {
        private const string WindowClass = "WINDOWSCLIENT";
        private const uint QueryLimitedInformation = 0x1000;
        private const int LongestPath = 1024;

        private static uint _playerProcessId;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        public static IntPtr Find(out uint processId)
        {
            processId = 0;
            IntPtr largest = IntPtr.Zero;
            long largestArea = 0;
            for (
                IntPtr window = FindWindowEx(IntPtr.Zero, IntPtr.Zero, WindowClass, null);
                window != IntPtr.Zero;
                window = FindWindowEx(IntPtr.Zero, window, WindowClass, null)
            )
            {
                if (!IsWindowVisible(window) || IsIconic(window) || !GetClientRect(window, out RECT client))
                    continue;
                long area = (long)client.Right * client.Bottom;
                if (area <= largestArea || GetWindowThreadProcessId(window, out uint owner) == 0 || !IsPlayer(owner))
                    continue;
                largest = window;
                largestArea = area;
                processId = owner;
            }
            return largest;
        }

        internal static bool IsPlayerExecutable(ReadOnlySpan<char> path)
        {
            ReadOnlySpan<char> name = path[(path.LastIndexOf('\\') + 1)..];
            return name.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase)
                || name.Equals(App.RobloxRenamedExecutable, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPlayer(uint processId)
        {
            if (processId == Volatile.Read(ref _playerProcessId))
                return true;
            nint process = OpenProcess(QueryLimitedInformation, 0, processId);
            if (process == 0)
                return true;
            try
            {
                char* path = stackalloc char[LongestPath];
                uint length = LongestPath;
                if (QueryFullProcessImageName(process, 0, path, ref length) != 0 && !IsPlayerExecutable(new ReadOnlySpan<char>(path, (int)length)))
                    return false;
                Volatile.Write(ref _playerProcessId, processId);
                return true;
            }
            finally
            {
                _ = CloseHandle(process);
            }
        }

        [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsWindowVisible(IntPtr hwnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsIconic(IntPtr hwnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetClientRect(IntPtr hwnd, out RECT rect);

        [LibraryImport("user32.dll")]
        private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [LibraryImport("kernel32.dll")]
        private static partial nint OpenProcess(uint access, int inherit, uint processId);

        [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
        private static partial int QueryFullProcessImageName(nint process, uint flags, char* path, ref uint size);

        [LibraryImport("kernel32.dll")]
        private static partial int CloseHandle(nint handle);
    }
}
