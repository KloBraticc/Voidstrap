using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class DepthProfile
    {
        public const int Strips = 4;
        private const int Unknowns = Strips + 2;
        private const int Lean = Strips + 1;
        private const double UsualNearness = 0.5;
        private const double UsualWeight = 0.5;
        private const double Straightness = 10;
        private const double Levelness = 50;

        private readonly double[,] _sums = new double[Unknowns, Unknowns + 1];
        private readonly float[] _values = new float[Unknowns];

        public void Reset() => Array.Clear(_values);

        public void Read(ReadOnlySpan<float> rows, int stride, int count, double reach)
        {
            Array.Clear(_sums);
            for (int knot = 0; knot <= Strips; knot++)
            {
                _sums[knot, knot] = UsualWeight;
                _sums[knot, Unknowns] = UsualWeight * UsualNearness;
            }
            _sums[Lean, Lean] = Levelness;
            for (int knot = 1; knot < Strips; knot++)
                Add([knot - 1, knot, knot + 1], [1, -2, 1], Straightness, 0);
            for (int row = 0; row < count; row++)
            {
                ReadOnlySpan<float> sums = rows.Slice(row * stride, 5);
                double weight = sums[0], place = (row + 0.5) / count * Strips;
                if (!(weight > 1e-4))
                    continue;
                int strip = (int)place;
                double low = place - strip, across = sums[1] * reach / weight, near = sums[3] / weight;
                Add([strip, strip + 1, Lean], [1 - low, low, across], weight, near);
                _sums[Lean, Lean] += sums[2] * reach * reach - weight * across * across;
                _sums[Lean, Unknowns] += sums[4] * reach - weight * across * near;
            }
            Solve();
        }

        public Vector3 Plane(int strip, float top, float bottom)
        {
            float slope = (_values[strip + 1] - _values[strip]) / (bottom - top);
            return new Vector3(_values[Lean], slope, _values[strip] - slope * top);
        }

        private void Add(ReadOnlySpan<int> places, ReadOnlySpan<double> shares, double weight, double value)
        {
            for (int i = 0; i < places.Length; i++)
            {
                for (int j = 0; j < places.Length; j++)
                    _sums[places[i], places[j]] += weight * shares[i] * shares[j];
                _sums[places[i], Unknowns] += weight * shares[i] * value;
            }
        }

        private void Solve()
        {
            for (int i = 0; i < Unknowns; i++)
            {
                for (int row = 0; row < Unknowns; row++)
                {
                    if (row == i)
                        continue;
                    double share = _sums[row, i] / _sums[i, i];
                    for (int column = i; column <= Unknowns; column++)
                        _sums[row, column] -= share * _sums[i, column];
                }
            }
            for (int i = 0; i < Unknowns; i++)
                _values[i] = (float)(_sums[i, Unknowns] / _sums[i, i]);
        }
    }
}
