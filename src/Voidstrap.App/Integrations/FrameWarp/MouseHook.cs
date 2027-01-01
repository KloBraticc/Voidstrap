using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed unsafe partial class MouseHook : IDisposable
    {
        private const string Library = "voidmouse";
        private const int Length = 8192;

        [StructLayout(LayoutKind.Sequential)]
        private struct Moves
        {
            public long Count;
            public Move First;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Move
        {
            public long Time;
            public int X;
            public int Y;
            public int CursorX;
            public int CursorY;
            public int Pressed;
        }

        private readonly Moves* _moves;
        private long _taken;
        private int _x;
        private int _y;

        private MouseHook(Moves* moves)
        {
            _moves = moves;
            _taken = Volatile.Read(ref _moves->Count);
            if (_taken == 0)
                return;
            ref Move last = ref At(_taken - 1);
            (_x, _y) = (last.X, last.Y);
        }

        public static MouseHook? Start()
        {
            const string LOG_IDENT = "MouseHook::Start";
            try
            {
                Moves* moves = StartListening();
                if (moves != null)
                    return new MouseHook(moves);
                App.Logger.WriteWarning(LOG_IDENT, "Windows refused to pass on every mouse movement");
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The native mouse listener is missing: " + ex.Message);
            }
            return null;
        }

        public bool TryTake(out HookedMove move)
        {
            long count = Volatile.Read(ref _moves->Count);
            if (_taken == count)
            {
                move = default;
                return false;
            }
            _taken = Math.Max(_taken, count - Length / 2);
            ref Move next = ref At(_taken++);
            move = new HookedMove(next.Time * 1000.0 / Stopwatch.Frequency, next.X - _x, next.Y - _y, next.CursorX, next.CursorY, next.Pressed != 0);
            (_x, _y) = (next.X, next.Y);
            return true;
        }

        public void Dispose() => StopListening();

        private ref Move At(long index) => ref (&_moves->First)[index % Length];

        [LibraryImport(Library, EntryPoint = "voidmouse_start")]
        private static partial Moves* StartListening();

        [LibraryImport(Library, EntryPoint = "voidmouse_stop")]
        private static partial void StopListening();
    }
}
