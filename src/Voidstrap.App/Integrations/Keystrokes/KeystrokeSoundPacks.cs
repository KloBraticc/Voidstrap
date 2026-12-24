namespace Voidstrap.Integrations.Keystrokes;

internal static class KeystrokeSoundPacks
{
    public const string Custom = "Custom";
    public const string DefaultKeyboard = "Mechanical";
    public const string DefaultMouse = "Crisp";
    public const int SampleRate = 44100;

    private const float Peak = 0.85f;

    public static readonly IReadOnlyList<string> Keyboard = [DefaultKeyboard, "Thock", "Bubble", "Soft", Custom];
    public static readonly IReadOnlyList<string> Mouse = [DefaultMouse, "Muted", "Thocky", Custom];

    public static float[]? Create(string name) =>
        name.ToUpperInvariant() switch
        {
            "MECHANICAL" => Render(1250, static (t, i) => Tone(t, 2700, 0.002, 0.45) + Tone(t, 175, 0.011, 0.45) + Noise(t, i, 7, 0.0025, 0.1)),
            "THOCK" => Render(
                1600,
                static (t, _) => Tone(t, 120, 0.016, 1) + Tone(t, 240, 0.010, 0.4) + Tone(t, 360, 0.006, 0.2) + Tone(t, 70, 0.022, 0.5)
            ),
            "BUBBLE" => Render(1450, Bubble),
            "SOFT" => Render(950, static (t, i) => Tone(t, 210, 0.008, 0.75) + Noise(t, i, 11, 0.004, 0.25)),
            "CRISP" => Render(800, static (t, _) => Tone(t, 3300, 0.0016, 1) + Tone(t, 5100, 0.001, 0.28) + Tone(t, 620, 0.005, 0.35)),
            "MUTED" => Render(750, static (t, _) => Tone(t, 360, 0.006, 1) + Tone(t, 720, 0.003, 0.15)),
            "THOCKY" => Render(1000, static (t, _) => Tone(t, 1850, 0.002, 0.5) + Tone(t, 270, 0.009, 0.6)),
            _ => null,
        };

    public static void Normalize(float[] samples)
    {
        float loudest = 0;
        foreach (float sample in samples)
            loudest = Math.Max(loudest, Math.Abs(sample));
        if (loudest <= 0.0001f)
            return;
        float scale = Peak / loudest;
        for (int i = 0; i < samples.Length; i++)
            samples[i] *= scale;
    }

    private static float[] Render(int frames, Func<double, int, double> wave)
    {
        float[] samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
            samples[i * 2] = samples[i * 2 + 1] = (float)wave((double)i / SampleRate, i);
        Normalize(samples);
        return samples;
    }

    private static double Tone(double time, double frequency, double decay, double level) =>
        Math.Sin(2.0 * Math.PI * frequency * time) * Math.Exp(-time / decay) * level;

    private static double Noise(double time, int index, int period, double decay, double level) =>
        (index % period - period / 2.0) / (period / 2.0) * Math.Exp(-time / decay) * level;

    private static double Bubble(double time, int index)
    {
        double phase = 2.0 * Math.PI * (520.0 * 0.015 * (1.0 - Math.Exp(-time / 0.015)) + 180.0 * time);
        return Math.Sin(phase) * Math.Min(1.0, time / 0.002) * Math.Exp(-time / 0.012);
    }
}
