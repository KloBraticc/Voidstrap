namespace Voidstrap.Integrations.Overlays;

internal readonly record struct HomepageBackgroundSettings(string Mode, uint First, uint Second, double Angle, string MediaPath)
{
    public const uint DefaultFirst = 0x121215;
    public const uint DefaultSecond = 0x5B2EFF;

    public static HomepageBackgroundSettings Read()
    {
        var settings = App.Settings.Prop;
        string mode = OverlaySettings.HomepageBackgroundMode;
        return new(
            mode,
            mode == "Media" ? DefaultFirst : ParseColor(settings.HomepageBackgroundOverlayColor, DefaultFirst),
            ParseColor(settings.HomepageBackgroundOverlayGradientColor, DefaultSecond),
            settings.HomepageBackgroundOverlayGradientAngle,
            mode == "Media" ? settings.HomepageBackgroundOverlayMediaPath ?? "" : ""
        );
    }

    public static uint ParseColor(string? value, uint fallback) =>
        value is ['#', .. { Length: 6 } digits] && uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint color)
            ? color
            : fallback;
}
