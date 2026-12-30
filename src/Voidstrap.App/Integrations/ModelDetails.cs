using System.Windows.Media.Media3D;
using Voidstrap.Integrations.Animation;

namespace Voidstrap.Integrations;

internal static class ModelDetails
{
    private const int MaxValueLength = 2000;

    private static readonly HashSet<string> Hidden = new(StringComparer.Ordinal)
    {
        "Capabilities",
        "DefinesCapabilities",
        "HistoryId",
        "LinkedSource",
        "ScriptGuid",
        "SerializedOverrides",
        "SourceAssetId",
        "Tags",
        "UniqueId",
        "PhysicsData",
        "ChildData",
    };

    public static bool IsScript(RbxmInstance node) => node.Strings.TryGetValue("Source", out string? source) && source.Length > 0;

    public static string Describe(RbxmInstance node)
    {
        if (IsScript(node))
            return node.Strings["Source"].Replace("\r\n", "\n");
        List<(string Name, string Value)> lines = [.. node.Bytes.TryGetValue("AttributesSerialize", out byte[]? attributes) ? ReadAttributes(attributes) : []];
        List<(string Name, string Value)> properties =
        [
            .. node.Strings.Where(static pair => pair.Value.Length is > 0 and <= MaxValueLength && !pair.Value.Any(static letter => char.IsControl(letter) && letter is not ('\n' or '\r' or '\t'))).Select(static pair => (pair.Key, pair.Value)),
            .. node.Numbers.Select(static pair => (pair.Key, Show(pair.Value))),
            .. node.Vectors.Select(static pair => (pair.Key, Show(pair.Value))),
            .. node.CFrames.Select(static pair => (pair.Key, Show(pair.Value))),
        ];
        lines.AddRange(properties.Where(static pair => !Hidden.Contains(pair.Name)).OrderBy(static pair => pair.Name != "Value").ThenBy(static pair => pair.Name, StringComparer.Ordinal));
        return string.Join('\n', lines.Select(static line => line.Name + " = " + line.Value));
    }

    private static string Show(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Show(Vector3D value) => Show(value.X) + ", " + Show(value.Y) + ", " + Show(value.Z);

    private static string Show(RobloxCFrame value) => Show(new Vector3D(value.X, value.Y, value.Z));

    internal static List<(string Name, string Value)> ReadAttributes(byte[] data)
    {
        const byte text = 2;
        const byte flag = 3;
        const byte whole = 14;
        const byte large = 6;
        List<(string, string)> found = [];
        using BinaryReader reader = new(new MemoryStream(data, writable: false));
        try
        {
            uint count = reader.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                string name = ReadText(reader);
                byte type = reader.ReadByte();
                int numbers = type switch
                {
                    5 => 1,
                    16 or 27 => 2,
                    15 or 17 => 3,
                    28 => 4,
                    _ => 0,
                };
                string? value = type switch
                {
                    text => ReadText(reader),
                    flag => reader.ReadByte() != 0 ? "true" : "false",
                    large => Show(reader.ReadDouble()),
                    whole => reader.ReadUInt32().ToString(CultureInfo.InvariantCulture),
                    _ when numbers > 0 => string.Join(", ", Enumerable.Range(0, numbers).Select(_ => Show(reader.ReadSingle()))),
                    _ => null,
                };
                if (value == null)
                    break;
                found.Add((name, value));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        return found;
    }

    private static string ReadText(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("The text is longer than its data");
        return Encoding.UTF8.GetString(reader.ReadBytes(length));
    }
}
