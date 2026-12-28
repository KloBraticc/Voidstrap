namespace Voidstrap.Platform.Linux;

public sealed class KWinButtonLayout
{
	public const string Help = "help";
	public const string Minimize = "minimize";
	public const string Maximize = "maximize";
	public const string Close = "close";

	private const string Section = "[org.kde.kdecoration2]";

	public static KWinButtonLayout Default { get; } = new([], [Help, Minimize, Maximize, Close]);

	private KWinButtonLayout(IReadOnlyList<string> left, IReadOnlyList<string> right)
	{
		Left = left;
		Right = right;
	}

	public IReadOnlyList<string> Left { get; }

	public IReadOnlyList<string> Right { get; }

	public static KWinButtonLayout? ReadCurrent()
	{
		if (!(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Contains("KDE", StringComparison.OrdinalIgnoreCase))
			return null;
		try
		{
			string file = Path.Combine(LinuxFlatpakHost.GetHostXdgDirectory("XDG_CONFIG_HOME", ".config"), "kwinrc");
			return File.Exists(file) ? Parse(File.ReadLines(file)) : Default;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public static KWinButtonLayout Parse(IEnumerable<string> lines)
	{
		ArgumentNullException.ThrowIfNull(lines);
		string? left = null;
		string? right = null;
		bool inSection = false;
		foreach (string line in lines)
		{
			string trimmed = line.Trim();
			if (trimmed.StartsWith('['))
				inSection = trimmed.Equals(Section, StringComparison.Ordinal);
			else if (inSection && trimmed.StartsWith("ButtonsOnLeft=", StringComparison.Ordinal))
				left = trimmed["ButtonsOnLeft=".Length..];
			else if (inSection && trimmed.StartsWith("ButtonsOnRight=", StringComparison.Ordinal))
				right = trimmed["ButtonsOnRight=".Length..];
		}

		List<string> leftButtons = ParseSide(left ?? string.Empty);
		List<string> rightButtons = right is null ? [.. Default.Right] : ParseSide(right);
		rightButtons.RemoveAll(leftButtons.Contains);
		rightButtons.InsertRange(0, Default.Right.Where(button => !leftButtons.Contains(button) && !rightButtons.Contains(button)).ToArray());
		return new KWinButtonLayout(leftButtons, rightButtons);
	}

	private static List<string> ParseSide(string side)
	{
		return side
			.Select(static letter => letter switch
			{
				'H' => Help,
				'I' => Minimize,
				'A' => Maximize,
				'X' => Close,
				_ => string.Empty
			})
			.Where(static name => name.Length > 0)
			.Distinct()
			.ToList();
	}
}
