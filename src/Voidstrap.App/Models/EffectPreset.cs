namespace Voidstrap.Models;

public enum EffectKind
{
    Snow,
    Rain,
    Stars,
    Fireflies,
    Petals,
    Bubbles,
    Embers,
    Confetti,
}

public sealed class EffectPreset
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public EffectKind Kind { get; set; }

    public double Density { get; set; } = 1.0;

    public double Speed { get; set; } = 1.0;

    public double Size { get; set; } = 1.0;

    public double Opacity { get; set; } = 1.0;

    public string Color { get; set; } = "";

    public EffectPreset Clone() => (EffectPreset)MemberwiseClone();
}
