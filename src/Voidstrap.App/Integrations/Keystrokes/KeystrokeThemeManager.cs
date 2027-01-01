using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Voidstrap.UI.Elements.Bootstrapper;

namespace Voidstrap.Integrations.Keystrokes;

internal static class KeystrokeThemeManager
{
    public const string DefaultThemeName = "Voidstrap (Default)";

    private const string ThemeFileName = "Theme.xml";
    private const string LegacyFileName = "Theme.json";
    private const int MaxImportedFiles = 500;
    private const long MaxImportedBytes = 100L * 1024 * 1024;

    private static readonly Lock Gate = new();
    private static readonly KeystrokeTheme[] BuiltIns =
    [
        new() { Name = DefaultThemeName },
        new()
        {
            Name = "Voidstrap (Glass)",
            KeyBackground = "#2418181E",
            KeyBorderColor = "#38FFFFFF",
            CpsTextColor = "#94A3B8",
            KeyPressedCpsTextColor = "#E2E8F0",
        },
        new()
        {
            Name = "Fluent Dark",
            KeyBackground = "#2B2B2B",
            KeyBorderColor = "#3D3D3D",
            KeyCornerRadius = 6.0,
            KeyTextColor = "#F3F3F3",
            CpsTextColor = "#A6A6A6",
            KeyPressedCpsTextColor = "#E0E0E0",
            KeyScaleOnPress = 0.98,
            FontWeight = "Normal",
        },
        new()
        {
            Name = "Fluent Light",
            KeyBackground = "#EBEBEB",
            KeyBorderColor = "#D0D0D0",
            KeyCornerRadius = 6.0,
            KeyTextColor = "#1C1C1C",
            CpsTextColor = "#606060",
            KeyPressedCpsTextColor = "#E0E0E0",
            KeyScaleOnPress = 0.98,
            FontWeight = "Normal",
        },
        new()
        {
            Name = "Clean Minimal",
            KeyBackground = "#18181A",
            KeyBorderColor = "#00000000",
            KeyBorderThickness = 0.0,
            KeyCornerRadius = 5.0,
            KeyTextColor = "#EDEDED",
            CpsTextColor = "#707078",
            KeyScaleOnPress = 1.0,
            FontWeight = "Medium",
        },
        new()
        {
            Name = "Chroma Accent",
            KeyBackground = "#1A1028",
            KeyBorderColor = "Accent",
            KeyBorderThickness = 1.5,
            KeyCornerRadius = 9.0,
            KeyTextColor = "#F5F3FF",
            CpsTextColor = "#D8B4FE",
            KeyScaleOnPress = 0.95,
            FontWeight = "Bold",
        },
        new()
        {
            Name = "Neumorphic (Jax-Core)",
            KeyBackground = "#202227",
            KeyPressedBackground = "#131417",
            KeyBorderColor = "#2F333B",
            KeyBorderThickness = 2.0,
            KeyCornerRadius = 10.0,
            KeyTextColor = "#E2E8F0",
            KeyPressedTextColor = "#38BDF8",
            CpsTextColor = "#8292A6",
            KeyPressedCpsTextColor = "#38BDF8",
            KeyScaleOnPress = 0.94,
        },
        new()
        {
            Name = "Retro Classic",
            KeyBackground = "#111111",
            KeyPressedBackground = "#33FF33",
            KeyBorderColor = "#33FF33",
            KeyBorderThickness = 2.0,
            KeyCornerRadius = 0.0,
            KeyTextColor = "#33FF33",
            KeyPressedTextColor = "#000000",
            CpsTextColor = "#22AA22",
            KeyPressedCpsTextColor = "#000000",
            KeyScaleOnPress = 1.0,
            FontFamily = "Consolas",
            FontWeight = "Bold",
        },
        new()
        {
            Name = "JKPS (Rhythm)",
            XmlSource = KeystrokeXmlTemplates.Jkps,
        },
    ];

    private static KeystrokeTheme? _activeTheme;

    public static event Action? ActiveThemeChanged;

    public static event Action? ThemesChanged;

    public static IReadOnlyList<KeystrokeTheme> GetBuiltInThemes() => BuiltIns;

    public static IReadOnlyList<string> GetCustomThemeNames()
    {
        const string LOG_IDENT = "KeystrokeThemeManager::GetCustomThemeNames";

        try
        {
            if (!Directory.Exists(Paths.CustomKeystrokeThemes))
                return [];
            return Directory
                .EnumerateDirectories(Paths.CustomKeystrokeThemes)
                .Where(static folder => File.Exists(Path.Combine(folder, ThemeFileName)) || File.Exists(Path.Combine(folder, LegacyFileName)))
                .Select(static folder => Path.GetFileName(folder))
                .Where(IsValidName)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The theme folder could not be read: " + ex.Message);
            return [];
        }
    }

    public static IReadOnlyList<string> GetAllThemeNames() =>
        BuiltIns.Select(static theme => theme.Name).Union(GetCustomThemeNames(), StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool IsBuiltIn(string name) => FindBuiltIn(name) != null && !IsCustom(name);

    public static bool IsCustom(string? name) => GetCustomThemeNames().Contains(name, StringComparer.OrdinalIgnoreCase);

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name[^1] is not (' ' or '.')
        && PathValidator.IsFileNameValid(name) == PathValidator.ValidationResult.Ok;

    public static string? FindNameError(string name) =>
        name.Length == 0 ? Strings.Ui_Keystrokes_AddTheme_ErrorEmpty
        : name.EndsWith('.') ? Strings.Ui_Keystrokes_AddTheme_ErrorWindowsReserved
        : !IsValidName(name) ? Strings.Ui_Keystrokes_AddTheme_ErrorInvalid
        : GetAllThemeNames().Contains(name, StringComparer.OrdinalIgnoreCase) ? Strings.Ui_Keystrokes_AddTheme_ErrorExists
        : null;

    public static string GetUniqueName(string name)
    {
        IReadOnlyList<string> taken = GetAllThemeNames();
        string candidate = name;
        for (int number = 2; taken.Contains(candidate, StringComparer.OrdinalIgnoreCase); number++)
            candidate = $"{name} {number}";
        return candidate;
    }

    public static string GetThemeFolder(string name) => Path.Combine(Paths.CustomKeystrokeThemes, name);

    public static KeystrokeTheme GetTheme(string? name)
    {
        lock (Gate)
        {
            if (IsValidName(name) && LoadCustomTheme(GetThemeFolder(name!), name!) is { } custom)
                return custom;
            KeystrokeTheme builtIn = FindBuiltIn(name) ?? BuiltIns[0];
            return builtIn.Clone(builtIn.Name);
        }
    }

    public static KeystrokeTheme ActiveTheme
    {
        get
        {
            string name = App.Settings.Prop.KeystrokesThemeName;
            lock (Gate)
            {
                if (_activeTheme == null || !string.Equals(_activeTheme.Name, name, StringComparison.OrdinalIgnoreCase))
                    _activeTheme = GetTheme(name);
                return _activeTheme;
            }
        }
    }

    public static void NotifyThemeChanged()
    {
        lock (Gate)
            _activeTheme = null;
        ActiveThemeChanged?.Invoke();
    }

    public static void NotifyThemesChanged() => ThemesChanged?.Invoke();

    public static void ActivateTheme(string name)
    {
        App.Settings.Prop.KeystrokesThemeName = name;
        App.Settings.Save();
        NotifyThemeChanged();
    }

    public static bool SaveCustomTheme(KeystrokeTheme theme, string? imagesFrom = null)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::SaveCustomTheme";

        if (!IsValidName(theme.Name))
            return false;

        lock (Gate)
        {
            try
            {
                string folder = GetThemeFolder(theme.Name);
                Directory.CreateDirectory(folder);
                CopyThemeImages(imagesFrom, folder);
                string partial = Path.Combine(folder, ThemeFileName + ".tmp");
                File.WriteAllText(partial, theme.GetXml());
                File.Move(partial, Path.Combine(folder, ThemeFileName), overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The theme could not be saved: " + ex.Message);
                return false;
            }
        }
        if (IsActive(theme.Name))
            NotifyThemeChanged();
        NotifyThemesChanged();
        return true;
    }

    private static void CopyThemeImages(string? source, string folder)
    {
        if (!Directory.Exists(source) || Path.GetFullPath(source).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
            return;
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative is ThemeFileName or LegacyFileName or ThemeFileName + ".tmp")
                continue;
            string target = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    public static bool DeleteCustomTheme(string name)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::DeleteCustomTheme";

        if (!IsCustom(name))
            return false;

        lock (Gate)
        {
            try
            {
                Directory.Delete(GetThemeFolder(name), recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The theme could not be deleted: " + ex.Message);
                return false;
            }
        }
        KeystrokeThemeLook.Store(name, new());
        if (IsActive(name))
            ActivateTheme(DefaultThemeName);
        NotifyThemesChanged();
        return true;
    }

    public static bool RenameCustomTheme(string oldName, string newName)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::RenameCustomTheme";

        bool sameTheme = string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase);
        if (!IsCustom(oldName) || !IsValidName(newName) || !sameTheme && GetAllThemeNames().Contains(newName, StringComparer.OrdinalIgnoreCase))
            return false;

        lock (Gate)
        {
            try
            {
                Directory.Move(GetThemeFolder(oldName), GetThemeFolder(newName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The theme could not be renamed: " + ex.Message);
                return false;
            }
        }
        KeystrokesLook look = KeystrokeThemeLook.For(oldName);
        KeystrokeThemeLook.Store(oldName, new());
        KeystrokeThemeLook.Store(newName, look);
        if (IsActive(oldName))
            ActivateTheme(newName);
        NotifyThemesChanged();
        return true;
    }

    public static bool ExportCustomTheme(string name, string targetPath)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::ExportCustomTheme";

        lock (Gate)
        {
            try
            {
                string folder = GetThemeFolder(name);
                if (LoadCustomTheme(folder, name) == null)
                    return false;
                if (!targetPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(Path.Combine(folder, ThemeFileName), targetPath, overwrite: true);
                    return true;
                }
                File.Delete(targetPath);
                ZipFile.CreateFromDirectory(folder, targetPath);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The theme could not be exported: " + ex.Message);
                return false;
            }
        }
    }

    public static bool ImportCustomTheme(string sourcePath, out string importedName)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::ImportCustomTheme";

        importedName = string.Empty;
        string name = Path.GetFileNameWithoutExtension(sourcePath).TrimEnd(' ', '.');
        name = GetUniqueName(IsValidName(name) ? name : "Imported Theme");
        string folder = GetThemeFolder(name);
        lock (Gate)
        {
            bool imported = false;
            try
            {
                Directory.CreateDirectory(folder);
                if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    ExtractTheme(sourcePath, folder);
                else
                    File.Copy(sourcePath, Path.Combine(folder, sourcePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? LegacyFileName : ThemeFileName));
                imported = LoadCustomTheme(folder, name) is { } theme && IsThemeSource(theme.GetXml());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The theme could not be imported: " + ex.Message);
            }
            if (!imported)
            {
                RemovePartialImport(folder);
                return false;
            }
        }
        importedName = name;
        NotifyThemesChanged();
        return true;
    }

    private static void ExtractTheme(string archivePath, string folder)
    {
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        ZipArchiveEntry theme = archive.Entries
            .Where(static entry => entry.Name is ThemeFileName or LegacyFileName)
            .OrderBy(static entry => entry.FullName.Length)
            .FirstOrDefault() ?? throw new InvalidDataException("The archive holds no theme file");
        string root = theme.FullName[..^theme.Name.Length];
        ZipArchiveEntry[] files = archive.Entries.Where(entry => entry.Name.Length > 0 && entry.FullName.StartsWith(root, StringComparison.Ordinal)).ToArray();
        if (files.Length > MaxImportedFiles || files.Sum(static entry => entry.Length) > MaxImportedBytes)
            throw new InvalidDataException("The archive is too large for a theme");

        string prefix = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (ZipArchiveEntry entry in files)
        {
            string target = Path.GetFullPath(Path.Combine(folder, entry.FullName[root.Length..]));
            if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The archive writes outside the theme folder");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static bool IsThemeSource(string source)
    {
        try
        {
            return XElement.Parse(source).Name.LocalName == CustomDialog.KeystrokeRootName;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static void RemovePartialImport(string folder)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::RemovePartialImport";

        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The unfinished import could not be removed: " + ex.Message);
        }
    }

    private static bool IsActive(string name) => string.Equals(App.Settings.Prop.KeystrokesThemeName, name, StringComparison.OrdinalIgnoreCase);

    private static KeystrokeTheme? FindBuiltIn(string? name) =>
        Array.Find(BuiltIns, theme => string.Equals(theme.Name, name, StringComparison.OrdinalIgnoreCase));

    private static KeystrokeTheme? LoadCustomTheme(string folder, string name)
    {
        const string LOG_IDENT = "KeystrokeThemeManager::LoadCustomTheme";

        string file = Path.Combine(folder, ThemeFileName);
        string legacy = Path.Combine(folder, LegacyFileName);
        try
        {
            if (File.Exists(file))
                return new KeystrokeTheme { Name = name, XmlSource = File.ReadAllText(file) };
            if (!File.Exists(legacy) || JsonSerializer.Deserialize<KeystrokeTheme>(File.ReadAllText(legacy)) is not { } theme)
                return null;
            theme.Name = name;
            File.WriteAllText(file, theme.GetXml());
            App.Logger.WriteLine(LOG_IDENT, "Converted theme " + name + " to Theme.xml");
            return theme;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not load theme " + name + ": " + ex.Message);
            return null;
        }
    }
}
