using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Xml.Linq;
using Voidstrap.Models;

namespace Voidstrap.Integrations.FastFlagPreview;

public static class PreviewPlace
{
    private const string ResourceName = "Voidstrap.Resources.FastFlagPreview.rbxlx";

    private static IReadOnlyList<PreviewPart>? _parts;

    public static IReadOnlyList<PreviewPart> Parts => _parts ??= Load();

    private static IReadOnlyList<PreviewPart> Load()
    {
        const string LOG_IDENT = "PreviewPlace::Load";
        try
        {
            using Stream? stream = typeof(PreviewPlace).Assembly.GetManifestResourceStream(ResourceName);
            if (stream == null)
                return Array.Empty<PreviewPart>();
            XDocument document = XDocument.Load(stream);
            List<PreviewPart> parts = new();
            foreach (XElement item in document.Descendants("Item"))
            {
                string? className = (string?)item.Attribute("class");
                if (className is not ("Part" or "WedgePart"))
                    continue;
                if (ParsePart(className, item.Element("Properties")) is PreviewPart part)
                    parts.Add(part);
            }
            return parts;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The preview place could not be read: " + ex.Message);
            return Array.Empty<PreviewPart>();
        }
    }

    private static XElement? Property(XElement properties, string type, string name) =>
        properties.Elements(type).FirstOrDefault(element => (string?)element.Attribute("name") == name);

    private static double Number(XElement? element, string child) =>
        double.TryParse(element?.Element(child)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;

    private static PreviewPart? ParsePart(string className, XElement? properties)
    {
        if (properties == null)
            return null;
        XElement? frame = Property(properties, "CoordinateFrame", "CFrame");
        XElement? size = Property(properties, "Vector3", "size");
        if (frame == null || size == null)
            return null;
        Matrix3D transform = new(
            Number(frame, "R00"), Number(frame, "R10"), Number(frame, "R20"), 0,
            Number(frame, "R01"), Number(frame, "R11"), Number(frame, "R21"), 0,
            Number(frame, "R02"), Number(frame, "R12"), Number(frame, "R22"), 0,
            Number(frame, "X"), Number(frame, "Y"), Number(frame, "Z"), 1);
        uint packed = uint.TryParse(Property(properties, "Color3uint8", "Color3uint8")?.Value, out uint raw) ? raw : 0xFFA3A2A5;
        Color color = Color.FromRgb((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
        int material = int.TryParse(Property(properties, "token", "Material")?.Value, out int token) ? token : 256;
        PreviewPartKind kind = className == "WedgePart"
            ? PreviewPartKind.Wedge
            : Property(properties, "token", "shape")?.Value switch
            {
                "0" => PreviewPartKind.Ball,
                "2" => PreviewPartKind.Cylinder,
                _ => PreviewPartKind.Block
            };
        string name = Property(properties, "string", "Name")?.Value ?? string.Empty;
        return new PreviewPart(name, kind, transform, new Vector3D(Number(size, "X"), Number(size, "Y"), Number(size, "Z")), color, material);
    }
}
