using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Resources;

namespace Voidstrap.Utility;

internal static class IconFontLoader
{
    private static readonly (string ResourceKey, string FileName, string FamilyName, string ResourcePath)[] Fonts = new[]
    {
        (
            "FluentSystemIcons",
            "FluentSystemIcons-Regular.ttf",
            "FluentSystemIcons-Regular",
            "pack://application:,,,/Resources/Fonts/SymbolIcons/FluentSystemIcons-Regular.ttf"
        ),
        (
            "FluentSystemIconsFilled",
            "FluentSystemIcons-Filled.ttf",
            "FluentSystemIcons-Filled",
            Platform.UsesPortableUi
                ? "pack://application:,,,/Resources/Fonts/SymbolIcons/FluentSystemIcons-Filled.ttf"
                : "pack://application:,,,/Wpf.Ui;component/Fonts/FluentSystemIcons-Filled.ttf"
        ),
    };

    private static string FontDirectory()
    {
        if (!Platform.IsWindows && !Platform.IsMacOS)
        {
            string? xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            string root = !string.IsNullOrWhiteSpace(xdgCache)
                ? xdgCache
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            if (!string.IsNullOrWhiteSpace(root))
                return Path.Combine(root, "voidstrap", "Fonts");
        }
        return Path.Combine(Path.GetTempPath(), "Voidstrap", "Fonts");
    }

    public static void Install()
    {
        if (Platform.IsWindows)
        {
            RegisterFromResources("FluentSystemIcons", "FluentSystemIcons-Regular");
            return;
        }
        string directory;
        try
        {
            directory = FontDirectory();
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("IconFontLoader::Install", "Could not create font directory: " + ex.Message);
            return;
        }

        foreach ((string resourceKey, string fileName, string familyName, string resourcePath) in Fonts)
        {
            try
            {
                string path = Path.Combine(directory, fileName);
                if (!Extract(resourcePath, path))
                {
                    App.Logger?.WriteWarning("IconFontLoader::Install", "Could not extract " + fileName);
                    continue;
                }
                System.Windows.Media.FontFamily family = new System.Windows.Media.FontFamily(
                    new Uri(directory + Path.DirectorySeparatorChar),
                    "./#" + familyName
                );
                if (!HasGlyphs(family))
                {
                    App.Logger?.WriteWarning("IconFontLoader::Install", familyName + " loaded from disk but exposes no glyphs");
                    continue;
                }
                Application.Current.Resources[resourceKey] = family;
                App.Logger?.WriteLine("IconFontLoader::Install", "Registered " + familyName + " from " + path);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("IconFontLoader::Install", "Failed for " + fileName + ": " + ex.Message);
            }
        }
    }

    private static void RegisterFromResources(string resourceKey, string familyName)
    {
        try
        {
            System.Windows.Media.FontFamily family = new System.Windows.Media.FontFamily(
                new Uri("pack://application:,,,/Resources/Fonts/SymbolIcons/"),
                "./#" + familyName
            );
            if (!HasGlyphs(family))
            {
                App.Logger?.WriteWarning("IconFontLoader::RegisterFromResources", familyName + " exposes no glyphs in the application resources");
                return;
            }
            Application.Current.Resources[resourceKey] = family;
            App.Logger?.WriteLine("IconFontLoader::RegisterFromResources", "Registered " + familyName + " from the application resources");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("IconFontLoader::RegisterFromResources", "Failed for " + familyName + ": " + ex.Message);
        }
    }

    private static bool Extract(string resourcePath, string destination)
    {
        string? temporary = null;
        try
        {
            StreamResourceInfo? info = Application.GetResourceStream(new Uri(resourcePath, UriKind.Absolute));
            if (info?.Stream == null)
            {
                return false;
            }
            using Stream source = info.Stream;
            using MemoryStream content = new MemoryStream();
            source.CopyTo(content);
            byte[] current = content.ToArray();
            if (File.Exists(destination) && File.ReadAllBytes(destination).AsSpan().SequenceEqual(current))
            {
                return true;
            }
            temporary = destination + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temporary, current);
            File.Move(temporary, destination, true);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (temporary != null && File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch { }
        }
    }

    public static System.Windows.Media.FontFamily? Resolve(string familyName)
    {
        try
        {
            string directory = FontDirectory();
            if (!Directory.Exists(directory))
                return null;

            return new System.Windows.Media.FontFamily(new Uri(directory + Path.DirectorySeparatorChar), "./#" + familyName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool HasGlyphs(System.Windows.Media.FontFamily family)
    {
        try
        {
            foreach (Typeface typeface in family.GetTypefaces())
            {
                if (typeface.TryGetGlyphTypeface(out GlyphTypeface glyphTypeface) && glyphTypeface.GlyphCount > 0)
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }
}
