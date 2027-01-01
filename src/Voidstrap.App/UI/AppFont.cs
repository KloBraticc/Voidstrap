using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Voidstrap.UI.Elements.Base;
using FontFamily = System.Windows.Media.FontFamily;

namespace Voidstrap.UI;

public static class AppFont
{
    private static bool _registered;

    private static readonly object[] SystemFontKeys =
    [
        SystemFonts.MessageFontFamilyKey,
        SystemFonts.StatusFontFamilyKey,
        SystemFonts.MenuFontFamilyKey,
        SystemFonts.CaptionFontFamilyKey,
        SystemFonts.SmallCaptionFontFamilyKey,
        SystemFonts.IconFontFamilyKey,
    ];

    private static FontFamily? _current;

    private static readonly System.Collections.Generic.HashSet<FontFamily> AppliedFamilies = [];

    private static readonly FontFamily LinuxWpfUiFontFamily = Voidstrap.Utility.Platform.IsMacOS
        ? new(
            new Uri(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Fonts")
                    + Path.DirectorySeparatorChar
            ),
            "./#Inter 18pt, ./#Selawik, Helvetica Neue"
        )
        : new("Inter 18pt, Selawik, Segoe UI Variable, Segoe UI, Ubuntu, Cantarell, Noto Sans, DejaVu Sans, Liberation Sans");

    public static bool HasCustomFont => _current != null;

    public static FontFamily CurrentFontFamily => _current ?? DefaultFontFamily;

    public static FontFamily MonoFamily { get; } = new("Cascadia Mono, Consolas, Menlo, SF Mono, Monaco, DejaVu Sans Mono, Liberation Mono, Noto Sans Mono, Ubuntu Mono, Courier New, monospace");

    private static FontFamily DefaultFontFamily
    {
        get
        {
            if (Voidstrap.Utility.Platform.UsesPortableUi)
            {
                return LinuxWpfUiFontFamily;
            }

            if (Application.Current?.TryFindResource("ContentControlThemeFontFamily") is FontFamily fontFamily)
            {
                return fontFamily;
            }

            return new FontFamily("Segoe UI");
        }
    }

    public static string CurrentFontName
    {
        get
        {
            try
            {
                if (_current == null)
                {
                    return "";
                }
                string text = string.Join(" ", _current.FamilyNames.Values);
                return string.IsNullOrWhiteSpace(text) ? "" : text;
            }
            catch
            {
                return "";
            }
        }
    }

    public static void Initialize()
    {
        Load();
        Register();
        ApplyToAllWindows();
    }

    public static void Register()
    {
        if (_registered)
        {
            return;
        }
        _registered = true;
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            (RoutedEventHandler)
                delegate (object sender, RoutedEventArgs _)
                {
                    if (sender is Window window)
                    {
                        Apply(window);
                    }
                }
        );
        EventManager.RegisterClassHandler(typeof(Page), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnControlShown));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler(OnControlShown));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnControlShown));
    }

    private static void OnControlShown(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement control)
        {
            ApplyTo(control);
        }
    }

    private static void Load()
    {
        if (_current != null)
            AppliedFamilies.Add(_current);
        _current = null;
        if (Voidstrap.Utility.Platform.UsesPortableUi)
            SetRendererFonts(null);
        try
        {
            string appFontPath = App.Settings.Prop.AppFontPath;
            if (!string.IsNullOrEmpty(appFontPath) && File.Exists(appFontPath))
            {
                _current = Voidstrap.Utility.Platform.UsesPortableUi
                    ? LoadPortable(appFontPath)
                    : LoadWindowsFont(appFontPath);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("AppFont", "The custom font could not be loaded: " + ex.Message);
            _current = null;
        }
    }

#if CROSSPLAT
	private static System.Collections.Generic.List<ProGPU.Text.FontInfo>? _rendererFonts;

	private static FontFamily? LoadPortable(string path)
	{
		System.Collections.Generic.List<ProGPU.Text.FontInfo> faces = ProGPU.Text.FontApi.ParseFontInfos(path);
		if (faces.Count == 0)
			return null;
		ProGPU.Text.FontInfo primary = faces.FirstOrDefault(face => face.Weight == 400 && !face.IsItalic) ?? faces[0];
		if (string.IsNullOrWhiteSpace(primary.FamilyName))
			return null;
		SetRendererFonts(faces);
		string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
		App.Logger?.WriteLine("AppFont", "Loaded the custom font " + primary.FamilyName + " with " + faces.Count + " faces");
		return new FontFamily(new Uri(directory + Path.DirectorySeparatorChar), "./#" + primary.FamilyName);
	}

	private static void SetRendererFonts(System.Collections.Generic.List<ProGPU.Text.FontInfo>? faces)
	{
		try
		{
			System.Reflection.FieldInfo? fontsField = typeof(ProGPU.Text.FontApi).GetField(
				"s_cachedSystemFonts",
				System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
			);
			System.Reflection.FieldInfo? lockField = typeof(ProGPU.Text.FontApi).GetField(
				"s_cachedSystemFontsLock",
				System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
			);
			if (fontsField is null || lockField?.GetValue(null) is not object gate)
			{
				App.Logger?.WriteWarning(
					"AppFont",
					"The renderer font catalog was not found, the custom font only applies where it is drawn by name"
				);
				return;
			}
			ProGPU.Text.FontApi.GetSystemFonts();
			lock (gate)
			{
				if (fontsField.GetValue(null) is not System.Collections.Generic.List<ProGPU.Text.FontInfo> catalog)
					return;
				if (_rendererFonts != null)
					catalog.RemoveAll(_rendererFonts.Contains);
				_rendererFonts = faces;
				if (faces != null)
					catalog.InsertRange(0, faces.OrderBy(face => face.Weight == 400 && !face.IsItalic ? 0 : 1));
			}
		}
		catch (Exception ex)
		{
			App.Logger?.WriteWarning("AppFont", "The custom font could not be registered with the renderer: " + ex.Message);
		}
	}
#else
    private static FontFamily? LoadPortable(string path) => LoadWindowsFont(path);

    private static void SetRendererFonts(object? faces) { }
#endif

    private static FontFamily? LoadWindowsFont(string path)
    {
        string fullPath = Path.GetFullPath(path);
        Uri fileUri = new(fullPath, UriKind.Absolute);
        System.Collections.Generic.HashSet<string> targetNames = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            GlyphTypeface glyphTypeface = new(fileUri);
            foreach (string name in glyphTypeface.FamilyNames.Values)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    targetNames.Add(name);
            }
            foreach (string name in glyphTypeface.Win32FamilyNames.Values)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    targetNames.Add(name);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("AppFont", "Could not inspect font family metadata: " + ex.Message);
        }

        System.Collections.Generic.ICollection<FontFamily> families = Fonts.GetFontFamilies(fileUri);
        if (targetNames.Count > 0)
        {
            foreach (FontFamily family in families)
            {
                if (family.FamilyNames.Values.Any(targetNames.Contains))
                    return family;
            }

            string? directory = Path.GetDirectoryName(fullPath);
            string? primaryName = targetNames.FirstOrDefault();
            if (!string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(primaryName))
            {
                if (!directory.EndsWith(Path.DirectorySeparatorChar))
                    directory += Path.DirectorySeparatorChar;
                return new FontFamily(new Uri(directory, UriKind.Absolute), "./#" + primaryName);
            }
        }

        return families.FirstOrDefault();
    }

    private static void ApplyTo(FrameworkElement control)
    {
        try
        {
            object local = control.ReadLocalValue(TextElement.FontFamilyProperty);
            bool ours = local == DependencyProperty.UnsetValue
                || local is FontFamily family && (AppliedFamilies.Contains(family) || IsMissingWindowsFont(family));
            if (!ours)
            {
                return;
            }
            if (_current != null || Voidstrap.Utility.Platform.UsesPortableUi)
            {
                FontFamily target = CurrentFontFamily;
                if (!ReferenceEquals(local, target))
                {
                    AppliedFamilies.Add(target);
                    control.SetValue(TextElement.FontFamilyProperty, target);
                }
            }
            else if (local != DependencyProperty.UnsetValue)
            {
                control.ClearValue(TextElement.FontFamilyProperty);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("AppFont", "The font could not be applied: " + ex.Message);
        }
    }

    // Overlay windows ask for the Windows interface font by name, which Linux replaces with an unrelated one
    private static bool IsMissingWindowsFont(FontFamily family) =>
        Voidstrap.Utility.Platform.UsesLinuxHost && family.Source is "Segoe UI" or "Segoe UI Variable Text";

    public static void Apply(Window window)
    {
        if (window == null || !Voidstrap.Utility.Platform.UsesPortableUi && window is not WpfUiWindow)
        {
            return;
        }
        ApplyTo(window);
    }

    public static void ApplyToAllWindows()
    {
        Application current = Application.Current;
        if (current == null)
        {
            return;
        }
        if (Voidstrap.Utility.Platform.UsesPortableUi)
        {
            current.Resources["ContentControlThemeFontFamily"] = CurrentFontFamily;
        }
        foreach (object key in SystemFontKeys)
        {
            if (_current != null || Voidstrap.Utility.Platform.UsesPortableUi)
                current.Resources[key] = CurrentFontFamily;
            else
                current.Resources.Remove(key);
        }
        foreach (Window window in current.Windows)
        {
            Apply(window);
            ApplyToPages(window);
        }
    }

    private static void ApplyToPages(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is Page page)
            {
                ApplyTo(page);
            }
            ApplyToPages(child);
        }
    }

    public static bool SetFromFile(string sourcePath)
    {
        App.Settings.Prop.AppFontPath = sourcePath;
        App.Settings.Save();
        Load();
        ApplyToAllWindows();
        return _current != null;
    }

    public static void Clear()
    {
        App.Settings.Prop.AppFontPath = "";
        App.Settings.Save();
        if (_current != null)
            AppliedFamilies.Add(_current);
        _current = null;
        if (Voidstrap.Utility.Platform.UsesPortableUi)
            SetRendererFonts(null);
        ApplyToAllWindows();
    }
}
