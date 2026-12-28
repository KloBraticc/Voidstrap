using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed partial class LookInput : IDisposable
    {
        private const double SampleGapMs = 1;
        private const double LongestStepMs = 10;
        private const double NoticedTravel = 2;
        private const double DecisiveTravel = 3;
        private const double LockedShare = 0.35;
        private const double FreeFrames = 1.2;
        private const double ReleasedFrames = 2.5;
        private const int StillSamples = 3;
        private const int ConfinedArea = 4;

        private readonly record struct Sample(double TimeMs, int X, int Y, LookAngles Travel);

        private readonly record struct Movement(double TimeMs, LookAngles Counts, LookAngles Pointer);

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorArea
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private readonly PointerCurve _curve = new();
        private readonly Queue<Movement> _waiting = new();
        private Sample _mark;
        private LookAngles _travel;
        private double _sampledMs;
        private double _activeMs;
        private int _still;
        private double _releasedMs = double.NegativeInfinity;
        private bool _dragging;
        private volatile bool _held;
        private volatile bool _listening;
        private volatile bool _inverted;

        public LookInput() => RawMouse.Reported += OnReported;

        public MousePath Path { get; } = new();

        public string Pointer => _curve.Description;

        public string Reason { get; private set; } = "";

        public double IntervalMs { get; set; } = 1000.0 / 60;

        public double Sensitivity { get; private set; }

        public bool Listening
        {
            set => _listening = value;
        }

        public double SinceHeld(double nowMs) =>
            !_listening ? double.PositiveInfinity
            : _held ? 0
            : nowMs - Volatile.Read(ref _releasedMs);

        public void ReadSettings()
        {
            Sensitivity = App.GlobalSettings.GetFloat("MouseSensitivity", 0);
            _inverted = App.GlobalSettings.GetBool("CameraYInverted");
        }

        public void Dispose() => RawMouse.Reported -= OnReported;

        private void OnReported(MouseReport report)
        {
            if (!_listening)
            {
                if (_held)
                    Release(double.NegativeInfinity);
                return;
            }
            if ((report.Buttons & MouseReport.RightDown) != 0 && !_held)
                _dragging = true;
            if ((report.Buttons & MouseReport.RightUp) != 0)
            {
                if (_dragging && _held)
                    Release(report.TimeMs);
                _dragging = false;
            }
            if (report.DeltaX == 0 && report.DeltaY == 0)
                return;
            LookAngles pointer = _curve.Move(report.DeltaX, report.DeltaY), side = new(1, _inverted ? -1 : 1);
            var movement = new Movement(report.TimeMs, new LookAngles(report.DeltaX, report.DeltaY) * side, pointer * side);
            _travel += pointer;
            if (_held)
                Path.Add(movement.TimeMs, movement.Counts, movement.Pointer);
            else
                _waiting.Enqueue(movement);
            double passed = report.TimeMs - _sampledMs;
            if (passed < SampleGapMs || !GetCursorPos(out CursorPoint cursor) || !GetClipCursor(out CursorArea area))
                return;
            _sampledMs = report.TimeMs;
            Judge(new Sample(report.TimeMs, cursor.X, cursor.Y, _travel), area, Math.Min(passed, LongestStepMs));
        }

        private void Judge(in Sample now, in CursorArea area, double passedMs)
        {
            if (area.Right - area.Left <= ConfinedArea && area.Bottom - area.Top <= ConfinedArea)
            {
                Hold(now, "confines the cursor to one spot");
                return;
            }
            LookAngles wanted = now.Travel - _mark.Travel;
            if (Blocked(now.X + Math.Sign(wanted.Yaw), now.Y, area) || Blocked(now.X, now.Y + Math.Sign(wanted.Pitch), area))
            {
                Mark(now);
                return;
            }
            double size = wanted.Length;
            if (size < NoticedTravel)
                return;
            _activeMs += passedMs;
            if (size < DecisiveTravel)
                return;
            int x = now.X - _mark.X, y = now.Y - _mark.Y;
            if (x == 0 && y == 0)
            {
                if (++_still >= StillSamples)
                    Hold(now, "keeps the cursor still");
                return;
            }
            if (x * wanted.Yaw + y * wanted.Pitch < LockedShare * size * size)
            {
                Hold(now, "moves the cursor back");
                return;
            }
            if (_activeMs < (_held ? ReleasedFrames : FreeFrames) * IntervalMs)
                return;
            if (_held)
                Release(now.TimeMs);
            Mark(now);
        }

        private void Hold(in Sample now, string reason)
        {
            while (_waiting.TryDequeue(out Movement movement))
                Path.Add(movement.TimeMs, movement.Counts, movement.Pointer);
            Reason = reason;
            _held = true;
            Mark(now);
        }

        private void Release(double nowMs)
        {
            Volatile.Write(ref _releasedMs, nowMs);
            _held = false;
        }

        private void Mark(in Sample now)
        {
            _mark = now;
            _activeMs = 0;
            _still = 0;
            _waiting.Clear();
        }

        private static bool Blocked(int x, int y, in CursorArea area) =>
            x < area.Left
            || x >= area.Right
            || y < area.Top
            || y >= area.Bottom
            || MonitorFromPoint(new CursorPoint { X = x, Y = y }, 0) == 0;

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetCursorPos(out CursorPoint point);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetClipCursor(out CursorArea area);

        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromPoint(CursorPoint point, uint flags);
    }
}
