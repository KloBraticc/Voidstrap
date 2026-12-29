namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LookModel(MousePath path, FrameDelay delay)
    {
        private const int Frames = 64;
        private const double LagSpanMs = 45;
        private const double QuickMs = 1500;
        private const double PatientMs = 8000;
        private const double PitchShare = 0.77;
        private const double WidestDoubtMs = 24;
        private const double BusyPace = 0.00025;
        private const double StirStepMs = 22;
        private const int StirSteps = 6;
        private const double Enough = 9;
        private const double Certainty = 0.25;
        private const double Unusual = 0.5;
        private const double MostUnusual = 3;
        private const double Clearly = 3;
        private const double Wrong = 12;
        private const double MostPerFrame = 4;
        private const double CompareMs = 300;
        private const double GoneSamples = 40;
        private const double BriefMs = 500;
        private const double QueueSlip = 1.2;
        private const double LeastSlipMs = 16;

        private readonly LagSearch[] _quick = [new(QuickMs), new(QuickMs)];
        private readonly LagSearch[] _patient = [new(PatientMs), new(PatientMs)];
        private readonly LookAngles[] _pushes = new LookAngles[LagSearch.Lags];
        private readonly double[] _times = new double[Frames];
        private readonly double[] _starts = new double[Frames];
        private readonly LookAngles[] _poses = new LookAngles[Frames];
        private readonly LookAngles[] _doubts = new LookAngles[Frames];
        private readonly double[] _slides = new double[Frames];
        private readonly ZoomWatch _zoom = new();
        private readonly List<ZoomLevel> _levels = [new(1, true)];
        private long _count;
        private long _since;
        private double _wrong;

        public double Expected { get; set; }

        public bool Pointer { get; private set; }

        public double OffsetMs { get; private set; }

        public LookAngles Sway { get; private set; }

        public LookAngles Gain { get; private set; }

        public bool Ready { get; private set; }

        public double MousePace { get; private set; }

        private ZoomLevel Level => _levels[0];

        public void Restart(double capturedMs)
        {
            _count = 1;
            _times[0] = capturedMs;
            _starts[0] = delay.StartMs(capturedMs);
            _poses[0] = _doubts[0] = default;
            _slides[0] = 0;
            _since = 0;
            _zoom.Clear();
        }

        public LookChange Add(double capturedMs, LookAngles turn, LookAngles doubt, double slide, double jitterMs, LookAngles sway)
        {
            double passed = capturedMs - _times[(_count - 1) % Frames];
            long at = _count % Frames, before = (_count - 1) % Frames;
            _times[at] = capturedMs;
            _starts[at] = delay.StartMs(capturedMs);
            _poses[at] = _poses[before] + turn;
            _doubts[at] = _doubts[before] + doubt;
            _slides[at] = _slides[before] + slide;
            _count++;
            MousePace = Expected > 0 ? Stir(_starts[at]) * Expected : turn.Length / passed;
            double activity = Math.Min(1, MousePace / BusyPace);
            Search(Before(capturedMs - LagSpanMs) % Frames, at, activity, passed);
            LookAngles slip = turn * (jitterMs / passed);
            LookChange change = Judge(at, slip * slip, passed * activity) ? LookChange.Delay : LookChange.None;
            if (!Ready)
                return change;
            LagSearch search = Surer(Pointer ? 1 : 0);
            double offsetMs = _wrong < 0 ? delay.OffsetMs : search.OffsetMs, slipMs = Math.Max(LeastSlipMs, passed * QueueSlip) + search.DoubtMs / 2;
            if (change == LookChange.None && Gain != default)
            {
                for (int i = 1; i <= ZoomWatch.Levels; i++)
                    _zoom.Know(i - 1, i < _levels.Count ? _levels[i].Yaw.Value / Level.Yaw.Value : 0);
                if (_zoom.Add(Moved(before, at, offsetMs) * Gain, turn, doubt + new LookAngles(slide * slide, slide * slide), sway, passed, activity, jitterMs, slipMs, delay.OffsetMs))
                {
                    Zoom();
                    change = LookChange.Zoom;
                }
            }
            Level.KnownMs += passed;
            long from = Before(capturedMs - GainAxis.SpanMs) % Frames;
            LookAngles seen = _poses[at] - _poses[from], moved = Moved(from, at, offsetMs);
            doubt = _doubts[at] - _doubts[from] + slip * slip;
            slide = _slides[at] - _slides[from];
            Level.Yaw.Add(moved.Yaw, seen.Yaw, doubt.Yaw, slide, passed, activity);
            Level.Pitch.Add(moved.Pitch, seen.Pitch, doubt.Pitch, slide, passed, activity);
            double expected = Level.Usual ? Expected : 0;
            LookAngles wanted = new(
                Level.Yaw.Settled(expected, Level.Pitch, 1 / PitchShare),
                Level.Pitch.Settled(expected * PitchShare, Level.Yaw, PitchShare)
            );
            Gain = Gain == default ? wanted : Gain + (wanted - Gain) * 0.3;
            return change;
        }

        public void Forget()
        {
            for (int source = 0; source < _quick.Length; source++)
            {
                _quick[source].Clear();
                _patient[source].Clear();
            }
        }

        private LookAngles Moved(long from, long to, double offsetMs) => path.At(_starts[to] - offsetMs, Pointer) - path.At(_starts[from] - offsetMs, Pointer);

        private void Zoom()
        {
            ZoomLevel before = Level, next;
            if (_zoom.Level >= 0)
            {
                next = _levels[_zoom.Level + 1];
                _levels.Remove(next);
            }
            else
            {
                next = new ZoomLevel(before.Scale * _zoom.Ratio, false);
                next.Yaw.Begin(before.Yaw, _zoom.Ratio, _zoom.Doubt);
                next.Pitch.Begin(before.Pitch, _zoom.Ratio, _zoom.Doubt);
            }
            if (!before.Usual && before.KnownMs < BriefMs)
                _levels.Remove(before);
            if (_levels.Count > ZoomWatch.Levels)
                _levels.RemoveAt(_levels.FindLastIndex(IsZoomed));
            _levels.Insert(0, next);
            _since = _count - 1 - _zoom.Since;
            OffsetMs = _zoom.OffsetMs;
            _zoom.Clear();
            Gain = default;
        }

        private void Search(long from, long at, double activity, double passed)
        {
            LookAngles doubt = _doubts[at] - _doubts[from], seen = _poses[at] - _poses[from];
            var weight = new LookAngles(1 / (1 + doubt.Yaw / LookTracker.PixelSquare), 1 / (1 + doubt.Pitch / LookTracker.PixelSquare));
            for (int source = 0; source < _quick.Length; source++)
            {
                for (int i = 0; i < _pushes.Length; i++)
                {
                    double lag = LagSearch.LeastMs + i * LagSearch.StepMs;
                    _pushes[i] = path.At(_starts[at] - lag, source == 1) - path.At(_starts[from] - lag, source == 1);
                    _pushes[i] *= Level.Scale;
                }
                _quick[source].Add(_pushes, seen, weight, passed * activity, activity, passed);
                _patient[source].Add(_pushes, seen, weight, passed * activity, activity, passed);
            }
        }

        private double Stir(double startMs)
        {
            double sum = 0, laterMs = startMs - LagSearch.LeastMs;
            LookAngles later = path.At(laterMs, Pointer);
            for (int i = 1; i <= StirSteps; i++)
            {
                LookAngles before = path.At(laterMs - i * StirStepMs, Pointer);
                sum += (later - before).Length;
                later = before;
            }
            return sum / (StirSteps * StirStepMs);
        }

        private long Before(double timeMs)
        {
            long oldest = Math.Max(_since, _count - Frames), at = _count - 2;
            while (at > oldest && _times[at % Frames] > timeMs)
                at--;
            return at;
        }

        private bool Judge(long at, LookAngles slip, double busyMs)
        {
            int source = Pointer ? 1 : 0;
            LagSearch search = Surer(source);
            if (!Ready)
            {
                LagSearch other = Surer(source ^ 1);
                double more = Worth(other) - Worth(search);
                if (more > Clearly || more > -Clearly && Oddness(other) < Oddness(search) - 0.5)
                {
                    Pointer = !Pointer;
                    search = other;
                }
                if (Worth(search) < Enough || search.DoubtMs > WidestDoubtMs)
                    return false;
                Ready = true;
                Begin(search);
                return true;
            }
            LagSearch patient = _patient[source];
            if (patient.Evidence < Clearly && patient.Samples > GoneSamples)
            {
                Ready = false;
                return false;
            }
            long from = Before(_times[at] - LagSpanMs) % Frames;
            LookAngles seen = _poses[at] - _poses[from], doubt = _doubts[at] - _doubts[from] + slip * 2 + new LookAngles(LookTracker.PixelSquare, LookTracker.PixelSquare);
            LookAngles used = seen - Moved(from, at, delay.OffsetMs) * Gain, found = seen - Moved(from, at, search.OffsetMs) * Gain, better = used * used - found * found;
            _wrong = _wrong * Math.Exp(-busyMs / CompareMs) + Math.Clamp((better.Yaw / doubt.Yaw + better.Pitch / doubt.Pitch) / 2, -MostPerFrame, MostPerFrame);
            if (_wrong < Wrong)
                return false;
            Settle(search);
            return true;
        }

        private void Settle(LagSearch search)
        {
            _wrong = 0;
            OffsetMs = search.OffsetMs;
            Sway = search.Unexplained * (1 / (LagSpanMs * LagSpanMs));
        }

        private void Begin(LagSearch search)
        {
            Settle(search);
            double scale = Level.Scale;
            LookAngles gain = search.Gain * scale, info = search.Info * (Certainty / (scale * scale));
            _levels.Clear();
            _levels.Add(new ZoomLevel(scale, true));
            LookAngles noise = Sway * (GainAxis.SpanMs * GainAxis.SpanMs);
            Level.Yaw.Begin(gain.Yaw, info.Yaw, noise.Yaw);
            Level.Pitch.Begin(gain.Pitch, info.Pitch, noise.Pitch);
            _zoom.Clear();
            Gain = default;
        }

        private static bool IsZoomed(ZoomLevel level) => !level.Usual;

        private LagSearch Surer(int source) => _patient[source].Evidence > _quick[source].Evidence ? _patient[source] : _quick[source];

        private double Worth(LagSearch search) => search.Evidence - Oddness(search);

        private double Oddness(LagSearch search)
        {
            LookAngles gain = search.Gain * Level.Scale, info = search.Info;
            double along = Math.Sqrt((gain.Yaw * gain.Yaw * info.Yaw + gain.Pitch * gain.Pitch / (PitchShare * PitchShare) * info.Pitch) / Math.Max(info.Yaw + info.Pitch, 1e-12));
            double odd = Expected > 0 && along > 0 ? Math.Log(along / Expected) / Unusual : 0;
            return Math.Min(odd * odd / 2, MostUnusual);
        }
    }
}
