namespace Voidstrap.Utility;

internal static partial class RobloxPlaceLink
{
    private const int MinDigits = 3;

    public static bool IsPlaceId(string? text) => ParseTyped(text.AsSpan().Trim()) > 0;

    public static long Read(string? text)
    {
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        long placeId = ParseTyped(value);
        if (placeId > 0)
            return placeId;
        Match match = PlacePattern.Match(value.ToString());
        return match.Success ? Parse(match.Groups[1].ValueSpan) : 0;
    }

    private static long ParseTyped(ReadOnlySpan<char> text) => text.Length >= MinDigits ? Parse(text) : 0;

    private static long Parse(ReadOnlySpan<char> digits) =>
        long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : 0;

    [GeneratedRegex("(?:/games/|placeId=)([0-9]{1,18})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlacePattern { get; }
}
