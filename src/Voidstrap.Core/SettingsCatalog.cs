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
		return documents.Values
			.Where(static root => root.Name.LocalName.EndsWith("Page", StringComparison.Ordinal))
			.Distinct()
			.SelectMany(root => new PageReader(ClassOf(root), documents).Read(root))
			.ToArray();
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
					else if (HostedBy(element) is XElement hosted)
						ReadChildren(hosted, type == "Frame" ? scope with { Source = ClassOf(hosted) } : scope);
					else
						ReadChildren(element, scope);
					break;
			}
		}

		private XElement? HostedBy(XElement element)
		{
			string type = element.Name.LocalName;
			bool isOwnControl = element.Name.NamespaceName.StartsWith(OwnNamespacePrefix, StringComparison.Ordinal);
			return documents.GetValueOrDefault(type == "Frame" ? ReadAttribute(element, "Source") : isOwnControl ? type : string.Empty);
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
	}
}
