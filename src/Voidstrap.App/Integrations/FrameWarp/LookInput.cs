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
        private const double ConfirmGapMs = 8;
        private const double ScaleKeep = 0.95;
        private const double LooseReports = 1.5;
        private const double UnheardCounts = 60;
        private const int UnheardReports = 4;
        private const int MostRestarts = 3;
        private const double ForgiveMs = 10000;
        private const double LongestReportGapMs = 40;
        private const double NoticedLateMs = 4;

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

        private readonly Lock _gate = new();
        private readonly PointerCurve _curve = new();
        private readonly Queue<Movement> _waiting = new();
        private Sample _mark;
        private LookAngles _travel;
        private double _sampledMs;
        private double _activeMs;
        private int _still;
        private double _releasedMs = double.NegativeInfinity;
        private MouseHook? _hook;
        private int _restarts;
        private double _restartedMs;
        private bool _refused;
        private int _unheardReports;
        private bool _rightPressed;
        private bool _dragging;
        private LookAngles _reported;
        private LookAngles _guessed;
        private LookAngles _owed;
        private LookAngles _last;
        private double _confirmedMs;
        private double _unheard;
        private LookAngles _scaled = new(1, 1);
        private double _scale = 1;
        private double _reportedMs;
        private double _reportGapMs;
        private volatile bool _held;
        private volatile bool _listening;
        private volatile bool _inverted;

        public LookInput()
        {
            StartHook();
            RawMouse.Reported += OnReported;
        }

        public MousePath Path { get; } = new();

        public string Source => (_hook != null ? "every mouse movement, " : "mouse reports, ") + _curve.Description;

        public string Reason { get; private set; } = "";

        public double IntervalMs { get; set; } = 1000.0 / 60;

        public double Sensitivity { get; private set; }

        public bool Listening
        {
            set
            {
                lock (_gate)
                {
                    _listening = value;
                    if (value && _hook == null)
                        StartHook();
                    else if (!value)
                        StopHook();
                }
            }
        }

        private LookAngles Side => new(1, _inverted ? -1 : 1);

        public double SinceHeld(double nowMs) =>
            !_listening ? double.PositiveInfinity
            : _held ? 0
            : nowMs - Volatile.Read(ref _releasedMs);

        public void ReadSettings()
        {
            Sensitivity = App.GlobalSettings.GetFloat("MouseSensitivity", 0);
            _inverted = App.GlobalSettings.GetBool("CameraYInverted");
        }

        public void Dispose()
        {
            RawMouse.Reported -= OnReported;
            lock (_gate)
            {
                _listening = false;
                _refused = true;
                StopHook();
            }
        }

        public void Catch()
        {
            lock (_gate)
                TakeMoves();
        }

        private void TakeMoves()
        {
            CursorArea? area = null;
            while (_hook != null && _hook.TryTake(out HookedMove move))
            {
                if (move.RightPressed != _rightPressed)
                {
                    _rightPressed = move.RightPressed;
                    Drag(_rightPressed, move.TimeMs);
                }
                if (!Heard() || move.X == 0 && move.Y == 0)
                    continue;
                if (area == null && GetClipCursor(out CursorArea current))
                    area = current;
                if (area is CursorArea known)
                    Look(move.TimeMs, move.CursorX, move.CursorY, known);
                _last = _curve.Counts(move.X, move.Y) * _scale;
                _guessed += _last;
                Move(move.TimeMs, _last, new LookAngles(move.X, move.Y));
            }
        }

        private void OnReported(MouseReport report)
        {
            lock (_gate)
            {
                TakeMoves();
                if (report.TimeMs - _restartedMs > ForgiveMs)
                {
                    _restarts = 0;
                    if (_listening && _hook == null)
                        StartHook();
                }
                if (_hook != null)
                {
                    Confirm(report);
                    return;
                }
                if ((report.Buttons & MouseReport.RightDown) != 0)
                    Drag(true, report.TimeMs);
                if ((report.Buttons & MouseReport.RightUp) != 0)
                    Drag(false, report.TimeMs);
                if (!Heard() || report.DeltaX == 0 && report.DeltaY == 0)
                    return;
                double gap = report.TimeMs - _reportedMs;
                _reportedMs = report.TimeMs;
                if (gap < LongestReportGapMs)
                    _reportGapMs += (gap - _reportGapMs) * 0.1;
                Path.LateMs = _reportGapMs > NoticedLateMs ? _reportGapMs : 0;
                Move(report.TimeMs, new LookAngles(report.DeltaX, report.DeltaY), _curve.Move(report.DeltaX, report.DeltaY));
                if (GetCursorPos(out CursorPoint cursor) && GetClipCursor(out CursorArea area))
                    Look(report.TimeMs, cursor.X, cursor.Y, area);
            }
        }

        private bool Heard()
        {
            if (!_listening && _held)
                Release(double.NegativeInfinity);
            return _listening;
        }

        private void Drag(bool pressed, double nowMs)
        {
            if (!pressed && _dragging && _held)
                Release(nowMs);
            _dragging = pressed && !_held;
        }

        private void Move(double nowMs, LookAngles counts, LookAngles pointer)
        {
            _travel += pointer;
            if (_held)
                Path.Add(nowMs, counts * Side, pointer * Side);
            else
                _waiting.Enqueue(new Movement(nowMs, counts * Side, pointer * Side));
        }

        private void Confirm(MouseReport report)
        {
            if (!_listening)
            {
                _reported = _guessed = _owed = default;
                return;
            }
            var counts = new LookAngles(report.DeltaX, report.DeltaY);
            _reported += counts;
            bool heard = _guessed != default;
            (_unheard, _unheardReports) = heard ? (0, 0) : (_unheard + counts.Length, _unheardReports + 1);
            if (_unheard > UnheardCounts && _unheardReports >= UnheardReports)
                Listen(report.TimeMs);
            if (_hook == null || report.TimeMs - _confirmedMs < ConfirmGapMs)
                return;
            LookAngles plain = _guessed * (1 / _scale);
            _scaled = _scaled * ScaleKeep + new LookAngles(_reported.Yaw * plain.Yaw + _reported.Pitch * plain.Pitch, plain.Yaw * plain.Yaw + plain.Pitch * plain.Pitch);
            _scale = Math.Clamp(_scaled.Yaw / _scaled.Pitch, 0.1, 10);
            _owed += _reported - _guessed;
            if (_owed.Length > LooseReports * _last.Length + 1)
            {
                if (_held)
                    Path.Settle(_confirmedMs, _owed * Side);
                _owed = default;
            }
            _reported = _guessed = default;
            _confirmedMs = report.TimeMs;
        }

        private void Listen(double nowMs)
        {
            const string LOG_IDENT = "LookInput::Listen";
            StopHook();
            _restarts++;
            _restartedMs = nowMs;
            StartHook();
            App.Logger.WriteWarning(LOG_IDENT, "Windows stopped passing on the mouse movements, " + (_hook != null ? "listening again" : "using the usual mouse reports"));
        }

        private void StartHook()
        {
            if (_refused || _restarts >= MostRestarts)
                return;
            _hook = MouseHook.Start();
            _refused = _hook == null;
            if (_hook != null)
                Path.LateMs = 0;
        }

        private void StopHook()
        {
            Heard();
            _hook?.Dispose();
            _hook = null;
            _unheard = 0;
            _unheardReports = 0;
            _reported = _guessed = _owed = default;
        }

        private void Look(double nowMs, int x, int y, in CursorArea area)
        {
            double passed = nowMs - _sampledMs;
            if (passed < SampleGapMs)
                return;
            _sampledMs = nowMs;
            Judge(new Sample(nowMs, x, y, _travel), area, Math.Min(passed, LongestStepMs));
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
