using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class CameraOrbit
    {
        private const double MemorySeconds = 6;
        private const double Behind = 1e12;
        private const double PassSeconds = 0.15;
        private const double NoiseSeconds = 1;
        private const double Unrelated = 0.25;
        private const double LeastNoise = 1e-6;
        private const double FirstNoise = 1e-3;
        private const double Crossways = 1 / (0.25 * 0.25);
        private const double Lengthways = 1 / (0.5 * 0.5);
        private const float UsualDistance = 0.3f;

        private readonly double[] _known = new double[6];
        private Vector3 _match;
        private Vector3 _turns;
        private Vector3 _steps;
        private double _noise;
        private int _frames;

        public static Vector3 Usual => new(0, 0, UsualDistance);

        public Vector3 Centre { get; private set; }

        public Vector3 Drift { get; private set; }

        public bool Known => _frames > 2;

        public void Reset()
        {
            Array.Clear(_known);
            _match = _turns = _steps = Drift = Vector3.Zero;
            Centre = Usual;
            _noise = FirstNoise;
            _frames = 0;
        }

        public void Add(Vector3 turn, Vector3 step, double seconds)
        {
            Vector3 swing = turn - _turns, slide = step - _steps;
            float pass = (float)(seconds / (PassSeconds + seconds));
            _turns += swing * pass;
            _steps += slide * pass;
            _frames++;
            double miss = (slide - Vector3.Cross(Centre, swing)).LengthSquared(), weight = Unrelated / (_noise + miss + LeastNoise);
            _noise += (Math.Min(miss, _noise * 9 + LeastNoise) - _noise) * seconds / (NoiseSeconds + seconds);
            double keep = Math.Exp(-seconds / MemorySeconds);
            for (int i = 0; i < _known.Length; i++)
                _known[i] *= keep;
            _match = _match * (float)keep + Vector3.Cross(swing, slide) * (float)weight;
            double size = swing.LengthSquared();
            _known[0] += weight * (size - swing.X * swing.X);
            _known[1] -= weight * swing.X * swing.Y;
            _known[2] -= weight * swing.X * swing.Z;
            _known[3] += weight * (size - swing.Y * swing.Y);
            _known[4] -= weight * swing.Y * swing.Z;
            _known[5] += weight * (size - swing.Z * swing.Z);
            Vector3 match = _match + Usual * (float)Lengthways, centre = Solve(_known[0] + Crossways, _known[1], _known[2], _known[3] + Crossways, _known[4], _known[5] + Lengthways, match);
            Centre = centre.Z >= 0 ? centre : Solve(_known[0] + Crossways, _known[1], _known[2], _known[3] + Crossways, _known[4], Behind, match);
            Vector3 carried = Drift - Vector3.Cross(turn, Drift);
            Drift = carried + ((step - Vector3.Cross(Centre, turn)) / (float)seconds - carried) * 0.6f;
        }

        private static Vector3 Solve(double xx, double xy, double xz, double yy, double yz, double zz, Vector3 b)
        {
            double a = yy * zz - yz * yz, c = xz * yz - xy * zz, d = xy * yz - xz * yy;
            double inverse = 1 / (xx * a + xy * c + xz * d);
            double e = xx * zz - xz * xz, f = xy * xz - xx * yz, g = xx * yy - xy * xy;
            return new Vector3(
                (float)((a * b.X + c * b.Y + d * b.Z) * inverse),
                (float)((c * b.X + e * b.Y + f * b.Z) * inverse),
                (float)((d * b.X + f * b.Y + g * b.Z) * inverse)
            );
        }
    }
}
