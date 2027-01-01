using System.Xml;
using System.Xml.Linq;

namespace Voidstrap.Integrations.Nvidia;

public static class NvidiaNip
{
    private const long MaxBytes = 16L * 1024L * 1024L;

    private static readonly string[] Executables =
    [
        App.RobloxPlayerExeName.ToLowerInvariant(),
        App.RobloxStudioAppName.ToLowerInvariant() + ".exe",
    ];

    public static string DefaultPath => Path.Combine(Paths.NipProfiles, "Voidstrap.nip");

    public static List<NvidiaEditorEntry> LoadDefault()
    {
        const string LOG_IDENT = "NvidiaNip::LoadDefault";
        if (!File.Exists(DefaultPath))
            return [];
        if (!TryLoad(DefaultPath, out List<NvidiaEditorEntry> entries))
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved NVIDIA profile is damaged, keeping a copy next to it");
            File.Copy(DefaultPath, DefaultPath + ".bak", true);
        }
        else if (NvidiaLegacyProfile.TryUpgrade(entries))
        {
            App.Logger.WriteLine(LOG_IDENT, "Upgraded the NVIDIA profile saved by an older version");
            Save(DefaultPath, entries);
        }
        return entries;
    }

    public static bool TryLoad(string path, out List<NvidiaEditorEntry> entries)
    {
        entries = [];
        return new FileInfo(path).Length <= MaxBytes && TryParse(File.ReadAllText(path), out entries);
    }

    public static bool TryParse(string text, out List<NvidiaEditorEntry> entries)
    {
        entries = [];
        string content = text.Trim().TrimStart('\uFEFF');
        try
        {
            if (!content.StartsWith('<'))
                content = Encoding.Unicode.GetString(Convert.FromBase64String(content)).TrimStart('\uFEFF');

            XDocument document = XDocument.Parse(content);
            List<XElement> profiles = [.. Named(document.Descendants(), "Profile")];
            List<XElement> roblox = profiles.FindAll(TargetsRoblox);
            IEnumerable<XElement> sources = roblox.Count > 0 ? roblox : profiles.Count > 0 ? profiles : [document.Root!];

            Dictionary<uint, NvidiaEditorEntry> settings = [];
            foreach (XElement node in Named(sources.Descendants(), "ProfileSetting"))
            {
                if (TryParseId(Child(node, "SettingID"), out uint id))
                    settings[id] = CreateEntry(Child(node, "SettingNameInfo"), id, Child(node, "SettingValue"), Child(node, "ValueType"));
            }
            entries = [.. settings.Values];
            return document.Root!.Name.LocalName == "ArrayOfProfile" || entries.Count > 0;
        }
        catch (Exception ex) when (ex is XmlException or FormatException)
        {
            return false;
        }
    }

    public static NvidiaEditorEntry CreateEntry(string name, uint id, string rawValue, string rawType)
    {
        bool valid = NvidiaValue.TryParse(rawValue.Length == 0 ? "0" : rawValue, rawType, out NvidiaValue? value);
        string settingId = id.ToString(CultureInfo.InvariantCulture);
        return new NvidiaEditorEntry
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Setting " + settingId : name.Trim(),
            SettingId = settingId,
            Value = valid ? value!.Text : rawValue,
            ValueType = valid ? value!.Type.ToString() : rawType,
        };
    }

    public static bool TryParseId(string? raw, out uint id)
    {
        ReadOnlySpan<char> text = raw.AsSpan().Trim();
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id)
            : uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    public static string Serialize(IEnumerable<NvidiaEditorEntry> entries)
    {
        XDocument document = new(
            new XDeclaration("1.0", "utf-16", null),
            new XElement(
                "ArrayOfProfile",
                new XElement(
                    "Profile",
                    new XElement("ProfileName", "Voidstrap"),
                    new XElement("Executeables", Executables.Select(executable => new XElement("string", executable))),
                    new XElement(
                        "Settings",
                        entries.Select(entry => new XElement(
                            "ProfileSetting",
                            new XElement("SettingNameInfo", entry.Name),
                            new XElement("SettingID", entry.SettingId),
                            new XElement("SettingValue", entry.Value),
                            new XElement("ValueType", entry.ValueType)
                        ))
                    )
                )
            )
        );
        return document.Declaration + Environment.NewLine + document;
    }

    public static void Save(string path, IEnumerable<NvidiaEditorEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, Serialize(entries), Encoding.Unicode);
        File.Move(temporary, path, true);
    }

    private static bool TargetsRoblox(XElement profile) =>
        Named(profile.Elements(), "Executeables").Elements()
            .Any(item => Executables.Any(executable => item.Value.EndsWith(executable, StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<XElement> Named(IEnumerable<XElement> elements, string name) =>
        elements.Where(element => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string Child(XElement node, string name) => Named(node.Elements(), name).FirstOrDefault()?.Value ?? "";
}
