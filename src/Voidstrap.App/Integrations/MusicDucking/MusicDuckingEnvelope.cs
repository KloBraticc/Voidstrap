namespace Voidstrap.Integrations.MusicDucking;

internal sealed class MusicDuckingEnvelope(float level)
{
    private const float AttackMs = 150f;
    private const float ReleaseMs = 1200f;
    private const double HoldMs = 900;
    private const float ReleaseMarginDb = 3f;
    private const float LeastSensitiveDb = -4f;
    private const float MostSensitiveDb = -28f;

    private bool _loud;
    private double _holdLeft;

    public float Level { get; private set; } = level;

    public bool Settled => Level is <= 0f or >= 1f;

    public static float LimitDb(int sensitivity) =>
        LeastSensitiveDb + (MostSensitiveDb - LeastSensitiveDb) * Math.Clamp(sensitivity, 0, 100) / 100f;

    public static float Gain(MusicDuckingMode mode, int amount, float level)
    {
        float depth = Math.Clamp(amount, 0, 100) / 100f;
        return 1f - depth * (mode == MusicDuckingMode.Lower ? level : 1f - level);
    }

    public void Advance(float peak, double elapsedMs, int sensitivity)
    {
        float peakDb = 20f * MathF.Log10(Math.Max(peak, 1e-6f));
        float limitDb = LimitDb(sensitivity);
        if (peakDb >= (_loud ? limitDb - ReleaseMarginDb : limitDb))
        {
            _loud = true;
            _holdLeft = HoldMs;
        }
        else if (_loud)
        {
            _holdLeft -= elapsedMs;
            _loud = _holdLeft > 0;
        }
        float step = (float)elapsedMs / (_loud ? AttackMs : ReleaseMs);
        Level = Math.Clamp(Level + (_loud ? step : -step), 0f, 1f);
    }
}
