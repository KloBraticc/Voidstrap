using System.Windows.Controls;

namespace Voidstrap.Integrations.Keystrokes;

internal enum KeystrokeMetric
{
    Kps,
    MaxKps,
    Total,
    Bpm,
}

internal sealed class KeystrokeStatVisual
{
    public required TextBlock Text { get; init; }

    public required KeystrokeMetric Metric { get; init; }

    public required string Format { get; init; }

    public IReadOnlyCollection<string>? Inputs { get; init; }
}
