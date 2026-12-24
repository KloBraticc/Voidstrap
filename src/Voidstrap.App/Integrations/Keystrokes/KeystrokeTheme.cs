namespace Voidstrap.Integrations.Keystrokes;

public sealed class KeystrokeTheme
{
    private static readonly List<List<string>> DefaultRows = [["W"], ["A", "S", "D"], ["LMB", "RMB"], ["Shift", "Space"]];

    public string Name { get; set; } = string.Empty;

    public string KeyBackground { get; set; } = "#202020";

    public string KeyPressedBackground { get; set; } = "Accent";

    public string KeyBorderColor { get; set; } = "#363638";

    public double KeyBorderThickness { get; set; } = 1.0;

    public double KeyCornerRadius { get; set; } = 8.0;

    public string KeyTextColor { get; set; } = "#FFFFFF";

    public string KeyPressedTextColor { get; set; } = "#FFFFFF";

    public string CpsTextColor { get; set; } = "#A0A0A5";

    public string KeyPressedCpsTextColor { get; set; } = "#FFFFFF";

    public double KeyScaleOnPress { get; set; } = 0.96;

    public string FontFamily { get; set; } = "Segoe UI";

    public string FontWeight { get; set; } = "SemiBold";

    public string? KeyBackgroundImage { get; set; }

    public string? KeyPressedBackgroundImage { get; set; }

    public Dictionary<string, string>? KeyImages { get; set; }

    public Dictionary<string, string>? KeyPressedImages { get; set; }

    public string KeyImageStretch { get; set; } = "Uniform";

    public double KeyImageOpacity { get; set; } = 1.0;

    public Dictionary<string, KeycapConfig>? Keycaps { get; set; }

    public List<List<string>>? LayoutRows { get; set; }

    public bool ShowMouseCircle { get; set; }

    public double MouseCircleSize { get; set; } = 96.0;

    [JsonIgnore]
    public string? XmlSource { get; set; }

    [JsonIgnore]
    public List<List<string>> EffectiveRows => LayoutRows is { Count: > 0 } rows ? rows : DefaultRows;

    public string GetXml() => XmlSource ??= KeystrokeXmlTemplates.FromTheme(this);

    public KeystrokeTheme Clone(string name) => new() { Name = name, XmlSource = GetXml() };
}
