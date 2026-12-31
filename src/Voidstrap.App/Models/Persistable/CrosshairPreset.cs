using System.Windows.Media;

namespace Voidstrap.Models.Persistable;

public sealed class CrosshairPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";

    public CrosshairPresetData Settings { get; set; } = new();
}

public sealed class CrosshairPresetData
{
    public const int ImageShapeIndex = 3;
    public const int MinSize = 2;
    public const int MaxSize = 60;
    public const int MinLineThickness = 1;
    public const int MaxLineThickness = 16;
    public const int MaxOutlineThickness = 6;
    public const int MaxGap = 40;
    public const double MinOpacity = 0.1;
    public const double MaxOpacity = 1.0;
    public const int MaxOffset = 200;

    public const string DefaultFillColorHex = "#00FF00";
    public const string DefaultOutlineColorHex = "#000000";

    public int ShapeIndex { get; set; }

    public string FillColorHex { get; set; } = DefaultFillColorHex;

    public string OutlineColorHex { get; set; } = DefaultOutlineColorHex;

    public int Size { get; set; } = 20;

    public int LineThickness { get; set; } = 2;

    public int OutlineThickness { get; set; } = 1;

    public int Gap { get; set; } = 4;

    public double Opacity { get; set; } = 1.0;

    public string ImagePath { get; set; } = "";

    public int OffsetX { get; set; }

    public int OffsetY { get; set; }

    public static CrosshairPresetData Capture(AppSettings settings)
    {
        OverlayLayoutSettings layout = settings.OverlayLayout ?? new OverlayLayoutSettings();
        return new CrosshairPresetData
        {
            ShapeIndex = Math.Clamp(settings.CrosshairShapeIndex, 0, ImageShapeIndex),
            FillColorHex = NormalizeColorHex(settings.CrosshairColorHex, DefaultFillColorHex),
            OutlineColorHex = NormalizeColorHex(settings.CrosshairOutlineColorHex, DefaultOutlineColorHex),
            Size = Math.Clamp(settings.CrosshairSize, MinSize, MaxSize),
            LineThickness = Math.Clamp(settings.CrosshairLineThickness, MinLineThickness, MaxLineThickness),
            OutlineThickness = Math.Clamp(settings.CrosshairOutlineThickness, 0, MaxOutlineThickness),
            Gap = Math.Clamp(settings.CrosshairGap, 0, MaxGap),
            Opacity = NormalizeOpacity(settings.CrosshairOpacity),
            ImagePath = settings.CrosshairImagePath ?? "",
            OffsetX = layout.SafeCrosshairOffsetX,
            OffsetY = layout.SafeCrosshairOffsetY,
        };
    }

    public CrosshairPresetData Copy() => new()
    {
        ShapeIndex = ShapeIndex,
        FillColorHex = FillColorHex,
        OutlineColorHex = OutlineColorHex,
        Size = Size,
        LineThickness = LineThickness,
        OutlineThickness = OutlineThickness,
        Gap = Gap,
        Opacity = Opacity,
        ImagePath = ImagePath,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
    };

    public bool Matches(CrosshairPresetData? other) =>
        other != null
        && ShapeIndex == other.ShapeIndex
        && string.Equals(FillColorHex, other.FillColorHex, StringComparison.Ordinal)
        && string.Equals(OutlineColorHex, other.OutlineColorHex, StringComparison.Ordinal)
        && Size == other.Size
        && LineThickness == other.LineThickness
        && OutlineThickness == other.OutlineThickness
        && Gap == other.Gap
        && Opacity.Equals(other.Opacity)
        && (ShapeIndex != ImageShapeIndex || string.Equals(ImagePath, other.ImagePath, StringComparison.Ordinal))
        && OffsetX == other.OffsetX
        && OffsetY == other.OffsetY;

    public CrosshairPresetData Normalize()
    {
        return new CrosshairPresetData
        {
            ShapeIndex = Math.Clamp(ShapeIndex, 0, ImageShapeIndex),
            FillColorHex = NormalizeColorHex(FillColorHex, DefaultFillColorHex),
            OutlineColorHex = NormalizeColorHex(OutlineColorHex, DefaultOutlineColorHex),
            Size = Math.Clamp(Size, MinSize, MaxSize),
            LineThickness = Math.Clamp(LineThickness, MinLineThickness, MaxLineThickness),
            OutlineThickness = Math.Clamp(OutlineThickness, 0, MaxOutlineThickness),
            Gap = Math.Clamp(Gap, 0, MaxGap),
            Opacity = NormalizeOpacity(Opacity),
            ImagePath = (ImagePath ?? "").Trim(),
            OffsetX = Math.Clamp(OffsetX, -MaxOffset, MaxOffset),
            OffsetY = Math.Clamp(OffsetY, -MaxOffset, MaxOffset),
        };
    }

    public void ApplyTo(AppSettings settings)
    {
        CrosshairPresetData safe = Normalize();
        settings.CrosshairShapeIndex = safe.ShapeIndex;
        settings.CrosshairColorHex = safe.FillColorHex;
        settings.CrosshairOutlineColorHex = safe.OutlineColorHex;
        settings.CrosshairSize = safe.Size;
        settings.CrosshairLineThickness = safe.LineThickness;
        settings.CrosshairOutlineThickness = safe.OutlineThickness;
        settings.CrosshairGap = safe.Gap;
        settings.CrosshairOpacity = safe.Opacity;
        settings.CrosshairImagePath = safe.ImagePath;
        OverlayLayoutSettings layout = settings.OverlayLayout ??= new OverlayLayoutSettings();
        layout.CrosshairOffsetX = safe.OffsetX;
        layout.CrosshairOffsetY = safe.OffsetY;
    }

    public static string NormalizeColorHex(string? value, string fallback)
    {
        string text = (value ?? "").Trim();
        string digits = text.TrimStart('#');
        if (digits.Length is 3 or 4 or 6 or 8 && digits.All(char.IsAsciiHexDigit))
            text = "#" + digits;
        else if (text.Length == 0 || !text.All(char.IsAsciiLetter))
            return fallback;
        try
        {
            Color color = (Color)ColorConverter.ConvertFromString(text);
            return color.A == byte.MaxValue ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }
        catch (FormatException)
        {
            return fallback;
        }
    }

    private static double NormalizeOpacity(double value)
    {
        double opacity = double.IsFinite(value) ? value : MaxOpacity;
        return Math.Round(Math.Clamp(opacity, MinOpacity, MaxOpacity), 2);
    }
}
