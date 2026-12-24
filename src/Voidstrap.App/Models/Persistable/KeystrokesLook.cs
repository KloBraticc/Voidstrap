namespace Voidstrap.Models.Persistable;

public sealed record KeystrokesLook
{
    public string? KeyColor { get; init; }

    public string? PressedColor { get; init; }

    public string? TextColor { get; init; }

    public string? PressedTextColor { get; init; }

    public string? BorderColor { get; init; }

    public double? CornerRadius { get; init; }
}
