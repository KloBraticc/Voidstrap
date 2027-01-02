namespace Voidstrap.Integrations;

internal static class RobloxJson
{
    private static readonly string[] Wrappers = ["data", "result", "response"];

    public static bool TryGetProperty(JsonElement element, out JsonElement value, params string[] names)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        foreach (string name in names)
        {
            if (element.TryGetProperty(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                return true;
        }
        return false;
    }

    public static bool TryGetArray(JsonElement element, out JsonElement value, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            value = element;
            return true;
        }
        if (TryGetProperty(element, out value, names) && value.ValueKind == JsonValueKind.Array)
            return true;
        foreach (string wrapper in Wrappers)
        {
            if (
                TryGetProperty(element, out JsonElement inner, wrapper)
                && inner.ValueKind == JsonValueKind.Object
                && TryGetProperty(inner, out value, names)
                && value.ValueKind == JsonValueKind.Array
            )
                return true;
        }
        value = default;
        return false;
    }

    public static string? ReadCursor(JsonElement root)
    {
        string cursor = ReadString(root, "next_cursor", "nextCursor", "nextPageCursor", "previous_cursor", "cursor");
        return cursor.Length > 0 ? cursor : null;
    }

    public static string ReadString(JsonElement element, params string[] names)
    {
        if (!TryGetProperty(element, out JsonElement value, names))
            return string.Empty;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty,
        };
    }

    public static long ReadLong(JsonElement element, params string[] names)
    {
        if (!TryGetProperty(element, out JsonElement value, names))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
            return number;
        return
            value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            ? parsed
            : 0;
    }

    public static DateTimeOffset? ReadTime(JsonElement element, params string[] names)
    {
        if (!TryGetProperty(element, out JsonElement value, names))
            return null;
        if (
            value.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(
                value.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed
            )
        )
            return parsed;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long epoch))
            return epoch > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(epoch) : DateTimeOffset.FromUnixTimeSeconds(epoch);
        return null;
    }
}
