using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace Voidstrap.UI;

public static class LinuxFontCatalog
{
#if CROSSPLAT
	private static readonly string[] FallbackAliasNames =
	[
		"Segoe UI",
		"Segoe UI Variable",
		"Segoe UI Semibold",
		"Segoe UI Light",
		"Segoe UI Semilight",
		"Arial"
	];
#endif

    public static void Warm()
    {
#if CROSSPLAT
		_ = Task.Run(ScanSystemFonts);
		_ = Task.Run(LoadSystemFamilies);
#endif
    }

    public static void Install()
    {
#if CROSSPLAT
		if (!Voidstrap.Utility.Platform.UsesLinuxHost)
			return;

		if (FontsField is not { } fontsField || LockField?.GetValue(null) is not object gate)
		{
			App.Logger.WriteLine("LinuxFontCatalog", "The renderer font catalog was not found, keeping its order");
			return;
		}

		ProGPU.Text.FontApi.GetSystemFonts();
		int moved = 0;
		ProGPU.Text.FontInfo? fallbackInfo = null;
		lock (gate)
		{
			if (fontsField.GetValue(null) is not List<ProGPU.Text.FontInfo> fonts)
				return;

			EnsureBundledFontsPresent(fonts);

			List<ProGPU.Text.FontInfo> regular = new(fonts.Count);
			List<ProGPU.Text.FontInfo> others = new(fonts.Count);
			foreach (ProGPU.Text.FontInfo font in fonts)
			{
				if (font.Weight == 400 && !font.IsItalic && font.Width == 5)
					regular.Add(font);
				else
					others.Add(font);
			}

			moved = regular.Count;
			fonts.Clear();
			fonts.AddRange(regular);
			fonts.AddRange(others);

			fallbackInfo = FindBundledRegular(fonts);
			if (fallbackInfo is not null)
			{
				foreach (string alias in FallbackAliasNames)
				{
					if (!fonts.Exists(font => string.Equals(font.FamilyName, alias, StringComparison.OrdinalIgnoreCase)))
					{
						fonts.Add(new ProGPU.Text.FontInfo
						{
							Name = alias,
							FamilyName = alias,
							FilePath = fallbackInfo.FilePath,
							FaceIndex = fallbackInfo.FaceIndex,
							Weight = fallbackInfo.Weight,
							Width = fallbackInfo.Width,
							IsItalic = fallbackInfo.IsItalic
						});
					}
				}
			}
		}

		if (fallbackInfo is not null)
		{
			try
			{
				ProGPU.Text.TtfFont? fallbackFont = ProGPU.Text.FontManager.LoadSystemFont(fallbackInfo);
				if (fallbackFont is not null)
					ProGPU.Text.FontApi.RegisterPlatformFallbackFont(fallbackFont);
			}
			catch
			{
			}
		}

		App.Logger.WriteLine("LinuxFontCatalog", "Name lookups now prefer the regular face of " + moved + " font files");
#endif
    }

#if CROSSPLAT
	private static readonly FieldInfo? FontsField = typeof(ProGPU.Text.FontApi).GetField("s_cachedSystemFonts", BindingFlags.NonPublic | BindingFlags.Static);

	private static readonly FieldInfo? LockField = typeof(ProGPU.Text.FontApi).GetField("s_cachedSystemFontsLock", BindingFlags.NonPublic | BindingFlags.Static);

	// The renderer reads its font files one by one, this fills the same catalog in the same order on every core
	private static void ScanSystemFonts()
	{
		try
		{
			if (FontsField is null || LockField?.GetValue(null) is not object gate)
				return;
			lock (gate)
			{
				if (FontsField.GetValue(null) is null)
					FontsField.SetValue(null, ReadSystemFonts());
			}
		}
		catch (Exception ex)
		{
			App.Logger?.WriteLine("LinuxFontCatalog", "The fonts could not be read ahead, the renderer reads them itself: " + ex.Message);
		}
	}

	private static List<ProGPU.Text.FontInfo> ReadSystemFonts()
	{
		EnumerationOptions options = new()
		{
			RecurseSubdirectories = true,
			IgnoreInaccessible = true,
			AttributesToSkip = FileAttributes.None
		};
		List<string> files = [];
		HashSet<string> seen = new(StringComparer.Ordinal);
		foreach (string directory in ProGPU.Text.FontApi.GetSystemFontDirectories())
		{
			if (!Directory.Exists(directory))
				continue;
			try
			{
				foreach (string file in Directory.EnumerateFiles(directory, "*.*", options))
				{
					if (Path.GetExtension(file).ToLowerInvariant() is ".ttf" or ".ttc" or ".otf" && seen.Add(file))
						files.Add(file);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		List<ProGPU.Text.FontInfo>[] parsed = new List<ProGPU.Text.FontInfo>[files.Count];
		Parallel.For(0, files.Count, index => parsed[index] = ProGPU.Text.FontApi.ParseFontInfos(files[index]));

		Dictionary<string, string> shared = new(StringComparer.Ordinal);
		HashSet<(string, string, int)> known = [];
		List<ProGPU.Text.FontInfo> fonts = [];
		foreach (List<ProGPU.Text.FontInfo> faces in parsed)
		{
			foreach (ProGPU.Text.FontInfo font in faces)
			{
				if (!known.Add((font.Name.ToUpperInvariant(), font.FilePath.ToUpperInvariant(), font.FaceIndex)))
					continue;
				font.Name = Share(shared, font.Name);
				font.FamilyName = Share(shared, font.FamilyName);
				font.FilePath = Share(shared, font.FilePath);
				fonts.Add(font);
			}
		}
		fonts.Sort((first, second) => string.Compare(first.Name, second.Name, StringComparison.OrdinalIgnoreCase));
		return fonts;
	}

	private static string Share(Dictionary<string, string> shared, string value)
	{
		if (shared.TryGetValue(value, out string? known))
			return known;
		shared.Add(value, value);
		return value;
	}

	private static void ReadSystemFamilies()
	{
		const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
		try
		{
			Assembly core = typeof(System.Windows.Media.FontFamily).Assembly;
			object? factory = core.GetType("MS.Internal.FontCache.DWriteFactory")?.GetProperty("Instance", Hidden)?.GetValue(null);
			Type? faceType = core.GetType("MS.Internal.Text.TextInterface.PortableFontData");
			FieldInfo? collection = factory?.GetType().GetField("_systemFontCollection", Hidden);
			FieldInfo? sources = factory?.GetType().GetField("_fontSourceFactory", Hidden);
			MethodInfo? createSource = sources?.FieldType.GetMethod("Create");
			MethodInfo? loadFaces = faceType?.GetMethod("LoadFaces", Hidden);
			MethodInfo? collect = collection?.FieldType.GetMethod("FromFontData", Hidden);
			if (
				faceType is null || collection is null || createSource is null || loadFaces is null || collect is null
				|| sources?.GetValue(factory) is not object sourceFactory
				|| factory?.GetType().GetField("_systemFontCollectionLock", Hidden)?.GetValue(factory) is not object gate
				|| factory.GetType().GetMethod("GetSystemFontUris", Hidden)?.Invoke(null, null) is not IEnumerable<Uri> found
			)
				return;

			lock (gate)
			{
				if (collection.GetValue(factory) is not null)
					return;
				List<Uri> files = [.. found];
				IEnumerable?[] parsed = new IEnumerable?[files.Count];
				Parallel.For(0, files.Count, index =>
				{
					try
					{
						parsed[index] = loadFaces.Invoke(null, [files[index], createSource.Invoke(sourceFactory, [files[index].AbsoluteUri])]) as IEnumerable;
					}
					catch (TargetInvocationException ex) when (ex.InnerException is IOException or FormatException or UnauthorizedAccessException or NotSupportedException)
					{
					}
				});
				IList faces = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(faceType))!;
				foreach (IEnumerable? file in parsed)
				{
					if (file is null)
						continue;
					foreach (object face in file)
						faces.Add(face);
				}
				collection.SetValue(factory, collect.Invoke(null, [faces]));
			}
		}
		catch (Exception ex)
		{
			App.Logger?.WriteLine("LinuxFontCatalog", "The font families could not be read ahead, the interface reads them itself: " + ex.Message);
		}
	}

	private static void LoadSystemFamilies()
	{
		ReadSystemFamilies();
		try
		{
			_ = new System.Windows.Media.FontFamily("Selawik").GetTypefaces();
		}
		catch
		{
		}
	}

	private static void EnsureBundledFontsPresent(List<ProGPU.Text.FontInfo> fonts)
	{
		if (fonts.Exists(font => string.Equals(font.FamilyName, "Inter 18pt", StringComparison.OrdinalIgnoreCase))
			&& fonts.Exists(font => string.Equals(font.FamilyName, "Selawik", StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}

		try
		{
			string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "fonts", "voidstrap");
			if (!Directory.Exists(directory))
				return;

			foreach (string file in Directory.EnumerateFiles(directory, "*.ttf"))
			{
				if (fonts.Exists(font => string.Equals(font.FilePath, file, StringComparison.Ordinal)))
					continue;
				fonts.AddRange(ProGPU.Text.FontApi.ParseFontInfos(file));
			}
		}
		catch
		{
		}
	}

	private static ProGPU.Text.FontInfo? FindBundledRegular(List<ProGPU.Text.FontInfo> fonts)
	{
		foreach (string preferred in new[] { "Inter 18pt", "Selawik" })
		{
			ProGPU.Text.FontInfo? regular = fonts.Find(font =>
				string.Equals(font.FamilyName, preferred, StringComparison.OrdinalIgnoreCase)
				&& font.Weight == 400
				&& !font.IsItalic);
			if (regular is not null)
				return regular;

			ProGPU.Text.FontInfo? any = fonts.Find(font =>
				string.Equals(font.FamilyName, preferred, StringComparison.OrdinalIgnoreCase));
			if (any is not null)
				return any;
		}

		return fonts.Count > 0 ? fonts[0] : null;
	}
#endif
}
