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
        private const double StirMs = 132;
        private const int StirSteps = 6;
        private const double Enough = 9;
        private const double Likely = 3;
        private const double Doubtful = 0.5;
        private const double LeastSamples = 0.3;
        private const double Better = 1.5;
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
        private const double LeastOffMs = 8;
        private const double UsedPace = 0.1;
        private const double Rescaled = 0.02;
        private const double Jumped = 0.1;
        private const double GuessDoubtMs = 20;
        private const double LeastGain = 0.5;
        private const double MostGain = 2;
        private const double Trusted = 0.3;
        private const double TrustedMs = 250;
        private const double DoubtedMs = 1500;

        private readonly LagSearch[] _quick = [new(QuickMs), new(QuickMs)];
        private readonly LagSearch[] _patient = [new(PatientMs), new(PatientMs)];
        private readonly LookAngles[] _pushes = new LookAngles[LagSearch.Lags];
        private readonly double[] _times = new double[Frames];
        private readonly LookAngles[] _poses = new LookAngles[Frames];
        private readonly LookAngles[] _doubts = new LookAngles[Frames];
        private readonly double[] _slides = new double[Frames];
        private readonly ZoomWatch _zoom = new();
        private readonly List<ZoomLevel> _levels = [new(1, true)];
        private long _count;
        private long _since;
        private double _wrong;
        private double _usedMs;
        private double _foundMs;
        private double _agreedMs;
        private double _oddMs;

        public double Expected { get; set; }

        public double Scale { get; set; } = 1;

        public LookAngles Each => Expected > 0 ? new LookAngles(Expected * Sign(Gain.Yaw), Expected * PitchShare * Sign(Gain.Pitch)) : default;

        public bool Pointer { get; private set; }

        public double LagMs { get; private set; }

        public LookAngles Sway { get; private set; }

        public LookAngles Gain { get; private set; }

        public bool Ready { get; private set; }

        public bool Proven { get; private set; }

        public double MousePace { get; private set; }

        public double LagDoubtMs => Proven ? 0 : Math.Max(GuessDoubtMs, Quick.KnownDoubtMs / 2);

        private ZoomLevel Level => _levels[0];

        private LagSearch Quick => _quick[Pointer ? 1 : 0];

        public void Restart(double capturedMs)
        {
            _count = 1;
            _times[0] = capturedMs;
            _poses[0] = _doubts[0] = default;
            _slides[0] = 0;
            _since = 0;
            _zoom.Clear();
        }

        public LookChange Add(double capturedMs, LookAngles turn, LookAngles doubt, double slide, double jitterMs, LookAngles sway, bool followed)
        {
            double passed = capturedMs - _times[(_count - 1) % Frames];
            long at = _count % Frames, before = (_count - 1) % Frames;
            _times[at] = capturedMs;
            _poses[at] = _poses[before] + turn;
            _doubts[at] = _doubts[before] + doubt;
            _slides[at] = _slides[before] + slide;
            _count++;
            MousePace = Expected > 0 ? Stir(capturedMs, capturedMs - delay.UsualReadMs(capturedMs) + passed) * Expected : turn.Length / passed;
            double activity = Math.Min(1, MousePace / BusyPace);
            Search(Before(capturedMs - LagSpanMs) % Frames, at, activity, passed);
            LookAngles slip = turn * (jitterMs / passed);
            LookChange change = Judge(at, slip * slip, passed * activity) ? LookChange.Delay : LookChange.None;
            if (!Proven)
                return change;
            double rescaled = Expected > 0 ? Math.Abs(Math.Log(Scale / Level.Scale)) : 0;
            if (rescaled > Rescaled)
            {
                Rescale(rescaled > Jumped);
                if (rescaled > Jumped && change == LookChange.None)
                {
                    LagMs = capturedMs - delay.UsualReadMs(capturedMs);
                    change = LookChange.Zoom;
                }
            }
            LagSearch search = Surer(Pointer ? 1 : 0);
            double lagMs = _wrong < 0 ? double.NaN : search.LagMs, slipMs = Math.Max(LeastSlipMs, passed * QueueSlip) + search.DoubtMs / 2;
            if (change == LookChange.None && Gain != default && Expected == 0)
            {
                for (int i = 1; i <= ZoomWatch.Levels; i++)
                    _zoom.Know(i - 1, i < _levels.Count ? _levels[i].Yaw.Value / Level.Yaw.Value : 0);
                if (_zoom.Add(Moved(before, at, lagMs) * Gain, turn, doubt + new LookAngles(slide * slide, slide * slide), sway, passed, activity, jitterMs, slipMs, capturedMs - delay.UsualReadMs(capturedMs)))
                {
                    Zoom();
                    change = LookChange.Zoom;
                }
            }
            Level.KnownMs += passed;
            if (!followed && Gain != default)
                return change;
            long from = Before(capturedMs - GainAxis.SpanMs) % Frames;
            LookAngles seen = _poses[at] - _poses[from], moved = Moved(from, at, lagMs);
            doubt = _doubts[at] - _doubts[from] + slip * slip;
            slide = _slides[at] - _slides[from];
            Level.Yaw.Add(moved.Yaw, seen.Yaw, doubt.Yaw, slide, passed, activity);
            Level.Pitch.Add(moved.Pitch, seen.Pitch, doubt.Pitch, slide, passed, activity);
            double expected = Level.Usual ? Expected * Level.Scale : 0;
            LookAngles wanted = new(
                Level.Yaw.Settled(expected, Level.Pitch, 1 / PitchShare),
                Level.Pitch.Settled(expected * PitchShare, Level.Yaw, PitchShare)
            );
            wanted = new LookAngles(Bounded(wanted.Yaw, expected), Bounded(wanted.Pitch, expected * PitchShare));
            Gain = Gain == default ? wanted : Gain + (wanted - Gain) * 0.3;
            Hold(wanted, expected, passed * activity);
            return change;
        }

        public bool Usual() => Expected > 0 && Level.Usual && (Gain - Each * Level.Scale).Length < 0.03 * Expected;

        public LookAngles Usual(double fromMs, double toMs)
        {
            double lagMs = LagSearch.Usual(toMs - fromMs);
            return (path.At(toMs - lagMs, Pointer) - path.At(fromMs - lagMs, Pointer)) * new LookAngles(Expected, Expected * PitchShare) * Scale;
        }

        private LookAngles Moved(long from, long to, double lagMs) => path.At(ReadMs(to, lagMs), Pointer) - path.At(ReadMs(from, lagMs), Pointer);

        private double ReadMs(long at, double lagMs) => double.IsNaN(lagMs) ? delay.UsualReadMs(_times[at]) : _times[at] - lagMs;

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
            LagMs = _zoom.LagMs;
            _zoom.Clear();
            Gain = default;
        }

        private void Hold(LookAngles wanted, double expected, double busyMs)
        {
            if (expected <= 0)
                return;
            LookAngles usual = new(expected * Sign(wanted.Yaw), expected * PitchShare * Sign(wanted.Pitch));
            bool alike = (wanted - usual).Length < Trusted * expected;
            _agreedMs = alike ? _agreedMs + busyMs : _agreedMs;
            _oddMs = alike ? Math.Max(0, _oddMs - busyMs * 2) : _oddMs + busyMs;
            if (_oddMs > DoubtedMs)
                _agreedMs = _oddMs = 0;
            if (_agreedMs > TrustedMs)
                Gain = usual;
        }

        private void Rescale(bool jumped)
        {
            var next = new ZoomLevel(Scale, true);
            Gain = jumped ? default : Gain * (Scale / Level.Scale);
            next.Yaw.Begin(Level.Yaw, Expected * Scale * Sign(Level.Yaw.Value));
            next.Pitch.Begin(Level.Pitch, Expected * PitchShare * Scale * Sign(Level.Pitch.Value));
            _levels.Clear();
            _levels.Add(next);
            if (jumped)
                _since = _count - 1;
        }

        private static double Bounded(double gain, double expected) => expected > 0 ? Math.Clamp(Math.Abs(gain), LeastGain * expected, MostGain * expected) * Sign(gain) : gain;

        private void Forget()
        {
            for (int source = 0; source < _quick.Length; source++)
            {
                _quick[source].Clear();
                _patient[source].Clear();
            }
        }

        private void Search(long from, long at, double activity, double passed)
        {
            LookAngles doubt = _doubts[at] - _doubts[from], seen = _poses[at] - _poses[from], usual = new(Expected, Expected * PitchShare);
            var weight = new LookAngles(1 / (1 + doubt.Yaw / LookTracker.PixelSquare), 1 / (1 + doubt.Pitch / LookTracker.PixelSquare));
            for (int source = 0; source < _quick.Length; source++)
            {
                for (int i = 0; i < _pushes.Length; i++)
                {
                    double lag = LagSearch.At(i);
                    _pushes[i] = (path.At(_times[at] - lag, source == 1) - path.At(_times[from] - lag, source == 1)) * Level.Scale;
                }
                _quick[source].Add(_pushes, seen, weight, usual, passed * activity, activity, passed);
                _patient[source].Add(_pushes, seen, weight, usual, passed * activity, activity, passed);
            }
        }

        private double Stir(double laterMs, double spanMs)
        {
            double sum = 0, step = Math.Max(StirMs, spanMs) / StirSteps;
            LookAngles later = path.At(laterMs, Pointer);
            for (int i = 1; i <= StirSteps; i++)
            {
                LookAngles before = path.At(laterMs - i * step, Pointer);
                sum += (later - before).Length;
                later = before;
            }
            return sum / (StirSteps * step);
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
            double usedMs = _times[at] - delay.UsualReadMs(_times[at]);
            _usedMs = Ready ? _usedMs + (usedMs - _usedMs) * UsedPace : usedMs;
            if (!Proven)
            {
                LagSearch other = Surer(source ^ 1);
                double more = Worth(other) - Worth(search);
                if (more > Clearly || more > -Clearly && Oddness(other) < Oddness(search) - 0.5)
                {
                    Pointer = !Pointer;
                    search = other;
                }
                return Worth(search) >= Enough && search.DoubtMs <= WidestDoubtMs ? Prove(search, usedMs) : Expected > 0 && Guess(usedMs);
            }
            LagSearch patient = _patient[source];
            if (patient.Evidence < Clearly && patient.Samples > GoneSamples)
            {
                Proven = Ready = false;
                Forget();
                return false;
            }
            long from = Before(_times[at] - LagSpanMs) % Frames;
            LookAngles seen = _poses[at] - _poses[from], doubt = _doubts[at] - _doubts[from] + slip * 2 + new LookAngles(LookTracker.PixelSquare, LookTracker.PixelSquare);
            LookAngles used = seen - Moved(from, at, double.NaN) * Gain, found = seen - Moved(from, at, search.LagMs) * Gain, better = used * used - found * found;
            _wrong = _wrong * Math.Exp(-busyMs / CompareMs) + Math.Clamp((better.Yaw / doubt.Yaw + better.Pitch / doubt.Pitch) / 2, -MostPerFrame, MostPerFrame);
            if (_wrong < Wrong || Math.Abs(search.LagMs - _usedMs) < LeastOffMs / 2)
                return false;
            Settle(search);
            return true;
        }

        private bool Guess(double usedMs)
        {
            LagSearch quick = Quick;
            double movedMs = Math.Abs(quick.KnownLagMs - _foundMs);
            _foundMs = quick.KnownLagMs;
            if (Ready ? quick.KnownEvidence < Doubtful : quick.KnownEvidence < Likely || quick.KnownDoubtMs > WidestDoubtMs || movedMs > LeastOffMs)
            {
                if (quick.KnownEvidence < 0 && quick.Samples > LeastSamples)
                    Forget();
                Ready = false;
                return false;
            }
            Gain = new LookAngles(Expected, Expected * PitchShare) * Scale;
            if (Ready && (Math.Abs(quick.KnownLagMs - _usedMs) < LeastOffMs || quick.KnownEvidence - quick.KnownAt(_usedMs) < Better))
                return false;
            Ready = true;
            LagMs = _usedMs = quick.KnownLagMs;
            return true;
        }

        private bool Prove(LagSearch search, double usedMs)
        {
            bool alike = Ready && Math.Abs(search.LagMs - usedMs) < Math.Max(search.DoubtMs, LeastSlipMs) / 2;
            Proven = Ready = true;
            LookAngles used = Gain;
            Begin(search);
            if (alike)
                Gain = used;
            else
                Settle(search);
            return !alike;
        }

        private void Settle(LagSearch search)
        {
            _wrong = 0;
            LagMs = _usedMs = search.LagMs;
            Sway = search.Unexplained * (1 / (LagSpanMs * LagSpanMs));
        }

        private void Begin(LagSearch search)
        {
            double scale = Level.Scale;
            LookAngles gain = search.Gain * scale, info = search.Info * (Certainty / (scale * scale)), slid = gain * SlideShare();
            info = new LookAngles(Math.Min(info.Yaw, 1 / Math.Max(slid.Yaw * slid.Yaw, 1e-18)), Math.Min(info.Pitch, 1 / Math.Max(slid.Pitch * slid.Pitch, 1e-18)));
            _levels.Clear();
            _levels.Add(new ZoomLevel(scale, true));
            LookAngles noise = Sway * (GainAxis.SpanMs * GainAxis.SpanMs);
            Level.Yaw.Begin(gain.Yaw, info.Yaw, noise.Yaw);
            Level.Pitch.Begin(gain.Pitch, info.Pitch, noise.Pitch);
            _zoom.Clear();
            Gain = default;
        }

        private double SlideShare()
        {
            long at = _count - 1, from = Math.Max(_since, _count - Frames);
            double turned = 1e-9;
            for (long i = from; i < at; i++)
                turned += (_poses[(i + 1) % Frames] - _poses[i % Frames]).Length;
            return (_slides[at % Frames] - _slides[from % Frames]) / turned;
        }

        private static double Sign(double gain) => gain < 0 ? -1 : 1;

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
