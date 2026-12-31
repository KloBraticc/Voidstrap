using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Voidstrap.Core;

public enum SettingsCatalogKind
{
	Setting,
	Section,
	Tab,
	Button,
}

public sealed record SettingsCatalogEntry(
	string Id,
	string Page,
	string Source,
	SettingsCatalogKind Kind,
	string Element,
	string Name,
	CatalogText Title,
	CatalogText Description,
	IReadOnlyList<CatalogText> Containers,
	IReadOnlyList<CatalogText> Choices,
	IReadOnlyList<string> Bindings,
	IReadOnlyList<string> Platforms);

public static partial class SettingsCatalog
{
	private const string ResourcePrefix = "Catalog/Pages/";
	private const string OwnNamespacePrefix = "clr-namespace:Voidstrap.";
	private const string SharedCaptionPrefix = "Common_";
	private const string OverlayStudio = "SessionOverlayLayoutEditor";

	private static readonly HashSet<string> IgnoredElements = new(StringComparer.Ordinal)
	{
		"DataTemplate",
		"ControlTemplate",
		"ItemsPanelTemplate",
		"Style",
		"ToolTip",
	};

	private static readonly HashSet<string> InputElements = new(StringComparer.Ordinal)
	{
		"CheckBox",
		"ComboBox",
		"NumberBox",
		"PasswordBox",
		"RadioButton",
		"Slider",
		"TextBox",
		"ToggleSwitch",
	};

	public static IReadOnlyList<SettingsCatalogEntry> Load()
	{
		Dictionary<string, XElement> documents = ReadDocuments();
		return documents.Values
			.Where(static root => root.Name.LocalName.EndsWith("Page", StringComparison.Ordinal))
			.Distinct()
			.SelectMany(root => new PageReader(ClassOf(root), documents).Read(root))
			.ToArray();
	}

	public static IReadOnlyList<SettingsCatalogEntry> LoadOverlayStudio()
	{
		Dictionary<string, XElement> documents = ReadDocuments();
		return new StudioReader(documents).Read(documents[OverlayStudio]);
	}

	private static Dictionary<string, XElement> ReadDocuments()
	{
		Dictionary<string, XElement> documents = new(StringComparer.Ordinal);
		foreach (string name in typeof(SettingsCatalog).Assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
		{
			if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
				continue;
			XElement root = XElement.Parse(ReadResource(name));
			if (ClassOf(root) is not { Length: > 0 } className)
				continue;
			documents[className] = root;
			documents[name[ResourcePrefix.Length..]] = root;
		}
		return documents;
	}

	internal static string ReadResource(string name)
	{
		using Stream stream = typeof(SettingsCatalog).Assembly.GetManifestResourceStream(name)
			?? throw new InvalidOperationException("The embedded file is missing: " + name);
		using StreamReader reader = new(stream, Encoding.UTF8);
		return reader.ReadToEnd();
	}

	private static string ClassOf(XElement root)
	{
		string name = ReadAttribute(root, "Class");
		return name[(name.LastIndexOf('.') + 1)..];
	}

	private static string ReadAttribute(XElement element, string name) =>
		element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value ?? string.Empty;

	[GeneratedRegex(@"\{Binding\s+(?:Path\s*=\s*)?(?<path>[A-Za-z_][A-Za-z0-9_.]*)\s*[,}]", RegexOptions.CultureInvariant)]
	private static partial Regex BindingPattern { get; }

	[GeneratedRegex(@"PlatformFeatureVisibility\.(?<member>\w+)", RegexOptions.CultureInvariant)]
	private static partial Regex PlatformPattern { get; }

	private static XElement? HostedBy(XElement element, IReadOnlyDictionary<string, XElement> documents)
	{
		string type = element.Name.LocalName;
		bool isOwnControl = element.Name.NamespaceName.StartsWith(OwnNamespacePrefix, StringComparison.Ordinal);
		return documents.GetValueOrDefault(type == "Frame" ? ReadAttribute(element, "Source") : isOwnControl ? type : string.Empty);
	}

	private static CatalogText[] ReadChoices(XElement element, CatalogText[] labels) =>
		element.Descendants()
			.Where(static child => child.Name.LocalName is "ComboBoxItem" or "CheckBox" or "RadioButton" or "MenuItem" or "ToggleSwitch" || child.Name.LocalName.EndsWith("Button", StringComparison.Ordinal))
			.Where(static child => !child.Ancestors().Any(static ancestor => IgnoredElements.Contains(ancestor.Name.LocalName)))
			.SelectMany(static child => new[] { "Content", "Header", "Text" }.Select(name => CatalogText.Read(ReadAttribute(child, name))))
			.Where(text => !text.IsEmpty && !text.Key.StartsWith(SharedCaptionPrefix, StringComparison.Ordinal) && !labels.Contains(text))
			.Distinct()
			.ToArray();

	private static string[] ReadBindings(XElement element) =>
		element.DescendantsAndSelf()
			.Attributes()
			.Select(static attribute => BindingPattern.Match(attribute.Value))
			.Where(static match => match.Success)
			.Select(static match => match.Groups["path"].Value)
			.Distinct(StringComparer.Ordinal)
			.ToArray();

	private sealed record Scope(string Source, CatalogText[] Containers, string[] Platforms, bool IsConditional, bool IsSetting);

	private sealed class PageReader(string page, IReadOnlyDictionary<string, XElement> documents)
	{
		private readonly List<SettingsCatalogEntry> _entries = [];
		private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);

		public List<SettingsCatalogEntry> Read(XElement root)
		{
			ReadChildren(root, new Scope(page, [], [], false, false));
			return _entries;
		}

		private void ReadChildren(XElement element, Scope scope)
		{
			foreach (XElement child in element.Elements())
				ReadElement(child, scope);
		}

		private void ReadElement(XElement element, Scope scope)
		{
			string type = element.Name.LocalName;
			string visibility = ReadAttribute(element, "Visibility");
			bool isHidden = visibility is "Collapsed" or "Hidden" && type != "Frame";
			if (isHidden || IgnoredElements.Contains(type) || type.EndsWith(".Resources", StringComparison.Ordinal))
				return;
			if (PlatformPattern.Match(visibility) is { Success: true } platform)
				scope = scope with { Platforms = [.. scope.Platforms, platform.Groups["member"].Value] };
			else if (visibility.StartsWith('{'))
				scope = scope with { IsConditional = true };

			switch (type)
			{
				case "OptionControl":
					AddEntry(element, SettingsCatalogKind.Setting, ReadLabels(element), scope);
					ReadChildren(element, scope with { IsSetting = true });
					break;
				case "CardExpander" or "CardControl" or "CardAction" or "Expander" or "TabItem":
					ReadSection(element, type, scope);
					break;
				case "CheckBox" or "ToggleSwitch" when !scope.IsSetting:
					AddEntry(element, SettingsCatalogKind.Setting, ReadLabels(element), scope);
					break;
				default:
					if (type.EndsWith("Button", StringComparison.Ordinal) && type != "RadioButton")
						AddButton(element, scope);
					else if (HostedBy(element, documents) is XElement hosted)
						ReadChildren(hosted, type == "Frame" ? scope with { Source = ClassOf(hosted) } : scope);
					else
						ReadChildren(element, scope);
					break;
			}
		}

		private void ReadSection(XElement element, string type, Scope scope)
		{
			CatalogText[] labels = ReadLabels(element);
			XElement? header = HeaderOf(element);
			bool holdsInput = header?.Descendants().Any(static child => InputElements.Contains(child.Name.LocalName)) == true
				|| type == "CardControl" && element.Descendants().Any(static child => InputElements.Contains(child.Name.LocalName));
			AddEntry(element, type == "TabItem" ? SettingsCatalogKind.Tab : holdsInput ? SettingsCatalogKind.Setting : SettingsCatalogKind.Section, labels, scope);
			if (labels.Length > 0 && type != "CardAction")
				scope = scope with { Containers = [.. scope.Containers, labels[0]] };
			foreach (XElement child in element.Elements())
			{
				if (child != header && type is not ("CardControl" or "CardAction"))
					ReadElement(child, scope);
			}
		}

		private void AddButton(XElement element, Scope scope)
		{
			CatalogText[] labels = ReadLabels(element);
			if (scope.IsConditional || scope.IsSetting || labels.Length == 0 || labels[0].Key.StartsWith(SharedCaptionPrefix, StringComparison.Ordinal))
				return;
			AddEntry(element, SettingsCatalogKind.Button, labels, scope);
		}

		private void AddEntry(XElement element, SettingsCatalogKind kind, CatalogText[] labels, Scope scope)
		{
			if (labels.Length == 0)
				return;
			string name = ReadAttribute(element, "Name");
			string id = page + "." + (name.Length > 0 ? name : labels[0].Key.Length > 0 ? labels[0].Key : labels[0].Plain);
			int uses = _ids[id] = _ids.GetValueOrDefault(id) + 1;
			_entries.Add(new SettingsCatalogEntry(
				uses == 1 ? id : id + "#" + uses,
				page,
				scope.Source,
				kind,
				element.Name.LocalName,
				name,
				labels[0],
				labels.ElementAtOrDefault(1),
				scope.Containers,
				kind is SettingsCatalogKind.Tab or SettingsCatalogKind.Section ? [] : ReadChoices(element, labels),
				kind is SettingsCatalogKind.Tab or SettingsCatalogKind.Section ? [] : ReadBindings(element),
				scope.Platforms));
		}

		private static XElement? HeaderOf(XElement element) =>
			element.Elements().FirstOrDefault(static child => child.Name.LocalName.EndsWith(".Header", StringComparison.Ordinal));

		private static CatalogText[] ReadLabels(XElement element)
		{
			CatalogText title = new[] { "Header", "HeaderText", "Content", "AutomationProperties.Name" }
				.Select(name => CatalogText.Read(ReadAttribute(element, name)))
				.FirstOrDefault(static text => !text.IsEmpty);
			CatalogText description = CatalogText.Read(ReadAttribute(element, "Description"));
			if (!title.IsEmpty)
				return [title, description];
			XElement source = HeaderOf(element) ?? element;
			return source.DescendantsAndSelf()
				.Where(child => child == source || child.Name.LocalName is "TextBlock" or "Run" or "AccessText")
				.Select(static child => CatalogText.Read(ReadAttribute(child, "Text")))
				.Where(static text => !text.IsEmpty)
				.Take(2)
				.ToArray();
		}
	}

	private sealed class StudioReader(IReadOnlyDictionary<string, XElement> documents)
	{
		private const string TabSuffix = "Inspector";

		private readonly List<SettingsCatalogEntry> _entries = [];
		private readonly Dictionary<(string Tab, CatalogText Text), List<XElement>> _rows = [];
		private CatalogText _section;

		public List<SettingsCatalogEntry> Read(XElement root)
		{
			foreach (XElement tab in root.Descendants().Where(static element => ReadAttribute(element, "Name").EndsWith(TabSuffix, StringComparison.Ordinal)))
			{
				_section = default;
				ReadChildren(tab, ReadAttribute(tab, "Name")[..^TabSuffix.Length], [], false);
			}
			return _entries;
		}

		private void ReadChildren(XElement element, string tab, string[] platforms, bool isHidden)
		{
			foreach (XElement child in element.Elements())
				ReadElement(child, tab, platforms, isHidden);
		}

		private void ReadElement(XElement element, string tab, string[] platforms, bool isHidden)
		{
			string type = element.Name.LocalName;
			if (IgnoredElements.Contains(type) || type.EndsWith(".Resources", StringComparison.Ordinal))
				return;
			string visibility = ReadAttribute(element, "Visibility");
			isHidden |= visibility is "Collapsed" or "Hidden";
			if (PlatformPattern.Match(visibility) is { Success: true } platform)
				platforms = [.. platforms, platform.Groups["member"].Value];
			CountTexts(element, tab);
			if (type == "TextBlock")
				AddText(element, tab, platforms, isHidden);
			ReadChildren(HostedBy(element, documents) ?? element, tab, platforms, isHidden);
		}

		private void CountTexts(XElement element, string tab)
		{
			if (RowOf(element) is not { } row)
				return;
			foreach (CatalogText text in element.Attributes().Select(static attribute => CatalogText.Read(attribute.Value)).Where(static text => text.Key.Length > 0))
			{
				if (!_rows.TryGetValue((tab, text), out List<XElement>? rows))
					_rows[(tab, text)] = rows = [];
				if (!rows.Contains(row))
					rows.Add(row);
			}
		}

		private void AddText(XElement element, string tab, string[] platforms, bool isHidden)
		{
			CatalogText title = CatalogText.Read(ReadAttribute(element, "Text"));
			if (title.Key.Length == 0)
				return;
			if (IsStyled(element, "Section"))
				_section = title;
			bool isGroup = element.Parent?.Elements().First() == element && element.Ancestors().Take(2).Any(static parent => parent.Name.LocalName.EndsWith(".Header", StringComparison.Ordinal));
			if (isHidden || !isGroup && !IsStyled(element, "Label") || RowOf(element) is not { } row)
				return;
			XElement input = element.Ancestors().First(static parent => parent.Name.LocalName is "Grid" or "Border" or "CardExpander");
			_entries.Add(new SettingsCatalogEntry(
				string.Join('.', OverlayStudio, tab, title.Key) + "#" + (_rows[(tab, title)].IndexOf(row) + 1),
				OverlayStudio,
				tab,
				isGroup ? SettingsCatalogKind.Section : SettingsCatalogKind.Setting,
				row.Name.LocalName,
				string.Empty,
				title,
				CatalogText.Read(element.ElementsAfterSelf().Where(sibling => isGroup || IsStyled(sibling, "Hint")).Select(static hint => ReadAttribute(hint, "Text")).FirstOrDefault() ?? string.Empty),
				_section.IsEmpty ? [] : [_section],
				isGroup ? [] : ReadChoices(input, [title]),
				isGroup ? [] : ReadBindings(input),
				platforms));
		}

		private static XElement? RowOf(XElement element) =>
			element.Ancestors().FirstOrDefault(static parent => parent.Name.LocalName is "Border" or "CardExpander");

		private static bool IsStyled(XElement element, string style) => ReadAttribute(element, "Style") == "{StaticResource " + style + "}";
	}
}
