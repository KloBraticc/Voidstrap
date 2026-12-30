using System.Xml;
using System.Xml.Linq;

namespace Voidstrap.Integrations.Keystrokes;

internal static class KeystrokeThemeLook
{
    public const double MaxCornerRadius = 24;

    private const string StyleName = "KeyStyle";
    private const string KeyName = "Key";
    private const string MouseCircleName = "MouseCircle";
    private const string CpsTextName = "CpsText";
    private const string StatTextName = "StatText";

    public static readonly KeystrokesLook Defaults = new()
    {
        KeyColor = "#202020",
        PressedColor = "Accent",
        TextColor = "#FFFFFF",
        PressedTextColor = "#FFFFFF",
        BorderColor = "#363638",
        CornerRadius = 8,
    };

    public static bool HasStatistics(string source) => source.Contains(StatTextName, StringComparison.Ordinal);

    public static KeystrokesLook For(string themeName) => App.Settings.Prop.KeystrokesLooks.GetValueOrDefault(themeName) ?? new();

    public static void Store(string themeName, KeystrokesLook look)
    {
        Dictionary<string, KeystrokesLook> looks = new(App.Settings.Prop.KeystrokesLooks);
        if (look == new KeystrokesLook())
        {
            if (!looks.Remove(themeName))
                return;
        }
        else
        {
            looks[themeName] = look;
        }
        App.Settings.Prop.KeystrokesLooks = looks;
        App.Settings.SaveDeferred();
    }

    public static KeystrokesLook Read(string source)
    {
        XElement? root = Parse(source);
        XElement? style = root?.Element(StyleName);
        XElement? key = root?.Descendants(KeyName).FirstOrDefault();
        string? Value(string name) => ((string?)key?.Attribute(name) ?? (string?)style?.Attribute(name))?.Trim();
        return new KeystrokesLook
        {
            KeyColor = Value("Background") ?? Defaults.KeyColor,
            PressedColor = Value("PressedBackground") ?? Defaults.PressedColor,
            TextColor = Value("Foreground") ?? Defaults.TextColor,
            PressedTextColor = Value("PressedForeground") ?? Defaults.PressedTextColor,
            BorderColor = Value("BorderBrush") ?? Defaults.BorderColor,
            CornerRadius = ParseNumber(Value("CornerRadius")) ?? Defaults.CornerRadius,
        };
    }

    public static string Apply(string source, KeystrokesLook look)
    {
        if (look == new KeystrokesLook() || Parse(source) is not { } root)
            return source;

        XElement style = GetKeyStyle(root);
        SetForKeys(root, "Background", look.KeyColor);
        SetForKeys(root, "PressedBackground", look.PressedColor);
        SetForKeys(root, "Foreground", look.TextColor);
        SetForKeys(root, "CpsForeground", look.TextColor);
        SetForKeys(root, "PressedForeground", look.PressedTextColor);
        SetForKeys(root, "PressedCpsForeground", look.PressedTextColor);
        SetForKeys(root, "BorderBrush", look.BorderColor);
        SetForKeys(root, "CornerRadius", look.CornerRadius?.ToString("0.##", CultureInfo.InvariantCulture));
        if (look.BorderColor != null && ParseNumber((string?)style.Attribute("BorderThickness")) == 0)
            style.SetAttributeValue("BorderThickness", "1");
        foreach (XElement circle in root.Descendants(MouseCircleName))
        {
            Set(circle, "Background", look.KeyColor);
            Set(circle, "DotFill", look.PressedColor);
            Set(circle, "BorderBrush", look.BorderColor);
        }
        foreach (XElement text in root.Descendants(CpsTextName))
            Set(text, "Foreground", look.TextColor);
        foreach (XElement text in root.Descendants(StatTextName))
            Set(text, "Foreground", look.TextColor);
        return root.ToString(SaveOptions.DisableFormatting);
    }

    public static XElement GetKeyStyle(XElement root)
    {
        if (root.Elements().FirstOrDefault(static element => element.Name.LocalName == StyleName) is { } existing)
            return existing;
        XElement style = new(StyleName);
        root.AddFirst(style);
        return style;
    }

    public static void SetForKeys(XElement root, string name, string? value)
    {
        if (value == null)
            return;
        Set(GetKeyStyle(root), name, value);
        foreach (XElement key in root.Descendants(KeyName))
            Clear(key, name);
    }

    public static void Clear(XElement element, string name)
    {
        element.Attribute(name)?.Remove();
        element.Element($"{element.Name.LocalName}.{name}")?.Remove();
    }

    public static void Set(XElement element, string name, string? value)
    {
        if (value == null)
            return;
        Clear(element, name);
        element.SetAttributeValue(name, value);
    }

    private static double? ParseNumber(string? text) =>
        double.TryParse(text?.Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;

    private static XElement? Parse(string source)
    {
        try
        {
            XElement root = XElement.Parse(source, LoadOptions.PreserveWhitespace);
            foreach (XElement element in root.DescendantsAndSelf())
            {
                element.Name = element.Name.LocalName;
                element.Attributes().Where(static attribute => attribute.IsNamespaceDeclaration).Remove();
            }
            return root;
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
