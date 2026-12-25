namespace Voidstrap.Models.VoidstrapRPC;

internal sealed class WindowTransparencyMessage
{
    [JsonPropertyName("transparency")]
    public double? Transparency { get; set; }

    [JsonPropertyName("color")]
    public string? Color { get; set; }

    [JsonPropertyName("useAlpha")]
    public bool? UseAlpha { get; set; }
}
