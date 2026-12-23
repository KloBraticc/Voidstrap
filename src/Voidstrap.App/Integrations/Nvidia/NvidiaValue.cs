namespace Voidstrap.Integrations.Nvidia;

public enum NvSettingType
{
    Dword = 0,
    Binary = 1,
    AnsiString = 2,
    String = 3,
    Qword = 4,
}

[JsonConverter(typeof(NvidiaValueConverter))]
public sealed record NvidiaValue(NvSettingType Type, string Text)
{
    public static NvidiaValue Dword(uint value) => new(NvSettingType.Dword, value.ToString(CultureInfo.InvariantCulture));

    public static bool TryParse(string? raw, string? type, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out NvidiaValue? value)
    {
        value = null;
        string text = (raw ?? "").Trim();
        string kind = (type ?? "").Trim();

        if (kind.Equals("hex", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = "0x" + text;

        NvSettingType parsed = Enum.GetValues<NvSettingType>()
            .FirstOrDefault(item => kind.Equals(item.ToString(), StringComparison.OrdinalIgnoreCase));

        switch (parsed)
        {
            case NvSettingType.String:
            case NvSettingType.AnsiString:
                value = new NvidiaValue(parsed, raw ?? "");
                return value.Text.Length < NvApi.StringLength;
            case NvSettingType.Binary:
                byte[] buffer = new byte[NvApi.BinaryLength];
                if (!Convert.TryFromBase64String(text, buffer, out int length))
                    return false;
                value = new NvidiaValue(parsed, Convert.ToBase64String(buffer, 0, (length + 3) / 4 * 4));
                return true;
            default:
                if (!TryParseNumber(text, out ulong number) || (parsed == NvSettingType.Dword && number > uint.MaxValue))
                    return false;
                value = new NvidiaValue(parsed, number.ToString(CultureInfo.InvariantCulture));
                return true;
        }
    }

    private static bool TryParseNumber(string text, out ulong number)
    {
        if (bool.TryParse(text, out bool flag))
        {
            number = flag ? 1u : 0u;
            return true;
        }
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number);
        if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            return true;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int signed))
            return false;
        number = unchecked((uint)signed);
        return true;
    }
}

public sealed class NvidiaValueConverter : JsonConverter<NvidiaValue>
{
    public override NvidiaValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return NvidiaValue.Dword(reader.GetUInt32());

        string[] parts = (reader.GetString() ?? "").Split(':', 2);
        return parts.Length == 2 && NvidiaValue.TryParse(parts[1], parts[0], out NvidiaValue? value)
            ? value
            : throw new JsonException("The NVIDIA value is invalid");
    }

    public override void Write(Utf8JsonWriter writer, NvidiaValue value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Type + ":" + value.Text);
}
