using System.Text.RegularExpressions;

namespace Voidstrap.Core;

public readonly partial record struct CatalogText
{
	private CatalogText(string key, string plain)
	{
		Key = key;
		Plain = plain;
	}

	public string Key => field ?? string.Empty;

	public string Plain => field ?? string.Empty;

	public bool IsEmpty => Key.Length == 0 && Plain.Length == 0;

	public static CatalogText Read(string? markup)
	{
		if (string.IsNullOrWhiteSpace(markup))
			return default;
		if (ResourcePattern.Match(markup) is { Success: true } resource)
			return new CatalogText(resource.Groups["key"].Value, string.Empty);
		return markup.StartsWith('{') ? default : new CatalogText(string.Empty, markup.Trim());
	}

	public override string ToString() =>
		Key.Length == 0 ? Plain : KeyPattern.Replace(Key, " ").Trim();

	[GeneratedRegex(@"^\{\s*(?:\w+:Loc\s+(?:Key\s*=\s*)?|x:Static\s+\w+:Strings\.)(?<key>\w+)\s*\}$", RegexOptions.CultureInvariant)]
	private static partial Regex ResourcePattern { get; }

	[GeneratedRegex("^(?:Ui|Menu|Common)_|_(?:Title|Description)$|_|(?<=[a-z])(?=[A-Z])", RegexOptions.CultureInvariant)]
	private static partial Regex KeyPattern { get; }
}
