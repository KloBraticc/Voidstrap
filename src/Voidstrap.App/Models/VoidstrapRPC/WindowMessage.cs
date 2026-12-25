namespace Voidstrap.Models.VoidstrapRPC;

internal sealed class WindowMessage
{
    [JsonPropertyName("x")]
    public double? X { get; set; }

    [JsonPropertyName("y")]
    public double? Y { get; set; }

    [JsonPropertyName("width")]
    public double? Width { get; set; }

    [JsonPropertyName("height")]
    public double? Height { get; set; }

    [JsonPropertyName("scaleWidth")]
    public double? ScaleWidth { get; set; }

    [JsonPropertyName("scaleHeight")]
    public double? ScaleHeight { get; set; }

    [JsonPropertyName("reset")]
    public bool? Reset { get; set; }
}
