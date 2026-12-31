namespace Voidstrap.Integrations;

internal static class RawData
{
    private const int RowBytes = 8;

    private const int MaxBytes = 32 * 1024;

    public static string Describe(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> shown = data[..Math.Min(data.Length, MaxBytes)];
        StringBuilder text = new();
        text.AppendLine(string.Format(Strings.Ui_Preview_RawData, Utilities.FormatBytes(shown.Length), Utilities.FormatBytes(data.Length))).AppendLine();
        for (int start = 0; start < shown.Length; start += RowBytes)
        {
            ReadOnlySpan<byte> row = shown[start..Math.Min(start + RowBytes, shown.Length)];
            text.Append(start.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");
            foreach (byte value in row)
                text.Append(value.ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
            text.Append(' ', (RowBytes - row.Length) * 3 + 1);
            foreach (byte value in row)
                text.Append(value is >= 0x20 and < 0x7F ? (char)value : '.');
            text.AppendLine();
        }
        return text.ToString();
    }
}
