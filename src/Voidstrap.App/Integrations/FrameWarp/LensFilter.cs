namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LensFilter
    {
        private const int Size = 5;
        private const int Rows = 4;
        private const int Old = 0;
        private const int Now = 1;
        private const int Gain = 2;
        private const int Late = 3;
        private const int Later = 4;
        private const double Wander = 0.03;
        private const double MostAlike = 0.95;
        private const double Overconfident = 1.5;
        private const double ScaleWander = 0.02;
        private const double LeastScale = -1.8;
        private const double MostScale = 1.2;
        private const double PixelSquare = 0.1 * LookTracker.PixelSquare;
        private const double PushError = 0.02;
        private const double ZoomShare = 0.5;
        private const double FastLook = 0.08;
        private const double FastStrain = 5;
        private const double PoorStrain = 5;
        public const double ZoomError = 0.0007;
        private const double WideError = 0.05;
        private const double Unturned = 0.001;
        private const double Tail = 4;
        private const double Home = 0.5;
        private const double HomeMs = 2000;

        private readonly double[] _state = new double[Size];
        private readonly double[] _spread = new double[Size * Size];
        private readonly double[] _row = new double[Size];

        public double Focal => _state[Now];

        public double Change => _state[Now] - _state[Old];

        public double Scale => _state[Gain];

        public double Doubt => _spread[Now * Size + Now];

        public bool Alive { get; set; } = true;

        public bool Loose { get; set; }

        public double Score { get; set; }

        public void Begin(double focal, double doubt)
        {
            Array.Clear(_state);
            Array.Clear(_spread);
            _state[Old] = _state[Now] = focal;
            Blur(doubt);
            (Alive, Loose, Score) = (true, false, 0);
        }

        public void Copy(LensFilter from)
        {
            from._state.CopyTo(_state, 0);
            from._spread.CopyTo(_spread, 0);
            (Alive, Loose, Score) = (true, from.Loose, 0);
        }

        public void Blur(double doubt) => _spread[Now * Size + Now] += doubt;

        public void Free(double doubt) => _spread[Gain * Size + Gain] += doubt;

        public void Fix(double scale, bool refocus)
        {
            if (refocus)
                _state[Now] += _state[Gain] - scale;
            _state[Gain] = scale;
            for (int i = 0; i < Size; i++)
                _spread[Gain * Size + i] = _spread[i * Size + Gain] = 0;
        }

        public void Bound(double least, double most)
        {
            _state[Now] = Math.Clamp(_state[Now], least, most);
            _state[Gain] = Math.Clamp(_state[Gain], LeastScale, MostScale);
        }

        public double Follow(in LensLook look)
        {
            CameraGauge gauge = look.Gauge;
            MouseTurn mouse = look.Mouse;
            double strain = gauge.Strain * Overconfident * (1 + FastStrain * Square(mouse.Push.Length() / FastLook) + PoorStrain * Square(Math.Max(0, gauge.Cost - 1)));
            Pass(look.Slide, look.Opened, Wander * Wander * look.PassedMs / 1000, mouse, ScaleWander * ScaleWander * look.PassedMs / 1000);

            Span<double> spread = stackalloc double[Rows * Rows], missed = stackalloc double[Rows], rows = stackalloc double[Rows * Size];
            bool known = mouse.Known;
            double scale = Loose ? 0 : Math.Exp(_state[Gain]);
            Fill(spread, gauge, strain);
            spread[0] += PixelSquare + mouse.OwnX + Square(PushError * mouse.Push.X);
            spread[Rows + 1] += PixelSquare + mouse.OwnY + Square(PushError * mouse.Push.Y);
            spread[2 * Rows + 2] += look.Bias + ZoomError * ZoomError + Square(ZoomShare * gauge.Mean.Z);
            double turned = Math.Sqrt(gauge.Mean.X * gauge.Mean.X + gauge.Mean.Y * gauge.Mean.Y);
            spread[3 * Rows + 3] += WideError * WideError + look.Green + Square(Unturned / Math.Max(turned, 1e-4));
            if (known)
            {
                missed[0] = gauge.Mean.X - Pushed(rows, mouse.Push.X, mouse.Before.X, mouse.After.X, scale);
                missed[1] = gauge.Mean.Y - Pushed(rows[Size..], mouse.Push.Y, mouse.Before.Y, mouse.After.Y, scale);
            }
            missed[2] = gauge.Mean.Z - (_state[Old] - _state[Now]);
            missed[3] = gauge.Mean.W - (_state[Now] - look.Guess);
            rows[2 * Size + Old] = 1;
            rows[2 * Size + Now] = -1;
            rows[3 * Size + Now] = 1;
            double likely = Learn(spread, missed, rows, known ? 0 : 2);
            Settle(look.Home, Home * Home * HomeMs / look.PassedMs);
            return likely;
        }

        private double Pushed(Span<double> row, double push, double before, double after, double scale)
        {
            row[Gain] = push * scale;
            row[Late] = -before * scale;
            row[Later] = after * scale;
            return push * scale + row[Late] * _state[Late] + row[Later] * _state[Later];
        }

        private static void Fill(Span<double> spread, in CameraGauge gauge, double strain)
        {
            Put(spread, 0, 0, gauge.SpreadX.X * strain);
            Put(spread, 0, 1, gauge.SpreadX.Y * strain);
            Put(spread, 0, 2, gauge.SpreadX.Z * strain);
            Put(spread, 0, 3, gauge.SpreadX.W * strain);
            Put(spread, 1, 1, gauge.SpreadY.X * strain);
            Put(spread, 1, 2, gauge.SpreadY.Y * strain);
            Put(spread, 1, 3, gauge.SpreadY.Z * strain);
            Put(spread, 2, 2, gauge.SpreadY.W * strain);
            Put(spread, 2, 3, gauge.Rest.X * strain);
            Put(spread, 3, 3, gauge.Rest.Y * strain);
        }

        private static void Put(Span<double> spread, int a, int b, double value) => spread[a * Rows + b] = spread[b * Rows + a] = value;

        private void Pass(double slide, double opened, double wander, in MouseTurn mouse, double scaleWander)
        {
            double doubt = mouse.DoubtMs * mouse.DoubtMs, alike = Math.Sqrt(Math.Clamp(1 - mouse.JitterMs * mouse.JitterMs / Math.Max(doubt, 1e-6), 0, 1)) * MostAlike;
            _spread[Now * Size + Now] += wander;
            Shift(Old, Now);
            Shift(Late, Later);
            for (int i = 0; i < Size; i++)
            {
                _spread[Later * Size + i] *= alike;
                _spread[i * Size + Later] *= alike;
            }
            _state[Now] += slide;
            _state[Later] *= alike;
            _spread[Now * Size + Now] += opened;
            _spread[Later * Size + Later] += doubt * (1 - alike * alike);
            if (_spread[Gain * Size + Gain] > 0)
                _spread[Gain * Size + Gain] += scaleWander;
        }

        private void Shift(int to, int from)
        {
            _state[to] = _state[from];
            for (int i = 0; i < Size; i++)
                _spread[to * Size + i] = _spread[from * Size + i];
            for (int i = 0; i < Size; i++)
                _spread[i * Size + to] = _spread[i * Size + from];
        }

        private double Learn(Span<double> spread, Span<double> missed, Span<double> rows, int first)
        {
            double likely = 0;
            for (int k = first; k < Rows; k++)
            {
                double root = 1 / Math.Sqrt(Math.Max(spread[k * Rows + k], 1e-16));
                missed[k] *= root;
                for (int i = 0; i < Size; i++)
                    rows[k * Size + i] *= root;
                for (int j = k + 1; j < Rows; j++)
                {
                    double share = spread[j * Rows + k] * root;
                    missed[j] -= share * missed[k];
                    for (int i = 0; i < Size; i++)
                        rows[j * Size + i] -= share * rows[k * Size + i];
                    for (int i = k + 1; i < Rows; i++)
                        spread[j * Rows + i] -= share * spread[k * Rows + i] * root;
                    spread[j * Rows + j] = Math.Max(spread[j * Rows + j], 1e-16);
                }
                likely += Learn(missed[k], rows.Slice(k * Size, Size), missed, rows, k);
            }
            return likely;
        }

        private void Settle(double focal, double noise)
        {
            double share = 1 / (_spread[Now * Size + Now] + noise), miss = focal - _state[Now];
            for (int i = 0; i < Size; i++)
                _row[i] = _spread[i * Size + Now];
            for (int i = 0; i < Size; i++)
            {
                _state[i] += _row[i] * share * miss;
                for (int j = 0; j < Size; j++)
                    _spread[i * Size + j] -= _row[i] * _row[j] * share;
            }
        }

        private double Learn(double miss, ReadOnlySpan<double> row, Span<double> missed, Span<double> rows, int at)
        {
            double sum = 0;
            for (int i = 0; i < Size; i++)
            {
                _row[i] = 0;
                for (int j = 0; j < Size; j++)
                    _row[i] += _spread[i * Size + j] * row[j];
                sum += row[i] * _row[i];
            }
            double whole = sum + 1, odd = miss * miss / whole, noise = (Tail + odd) / (Tail + 1);
            double inverse = 1 / (sum + Math.Max(noise, 1));
            Span<double> change = stackalloc double[Size];
            for (int i = 0; i < Size; i++)
                change[i] = _row[i] * inverse * miss;
            for (int i = 0; i < Size; i++)
            {
                _state[i] += change[i];
                for (int j = 0; j < Size; j++)
                    _spread[i * Size + j] -= _row[i] * _row[j] * inverse;
            }
            for (int k = at + 1; k < Rows; k++)
            {
                for (int i = 0; i < Size; i++)
                    missed[k] -= rows[k * Size + i] * change[i];
            }
            return -(Tail + 1) / 2 * Math.Log(1 + odd / Tail) - 0.5 * Math.Log(whole);
        }

        private static double Square(double value) => value * value;
    }
}
