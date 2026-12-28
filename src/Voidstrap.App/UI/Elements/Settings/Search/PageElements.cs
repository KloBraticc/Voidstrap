using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Voidstrap.Core;
using Voidstrap.UI.Elements.Controls;
using OwnExpander = Voidstrap.UI.Elements.Controls.Expander;

namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed class PageElements
{
    private readonly Dictionary<DependencyObject, DependencyObject?> _parents = [];

    private readonly List<FrameworkElement> _elements = [];

    public PageElements(FrameworkElement page) => Add(page, null);

    public FrameworkElement? Find(SettingsCatalogEntry setting)
    {
        if (setting.Name.Length > 0 && _elements.Find(element => element.Name == setting.Name) is { } named)
            return named;
        List<(FrameworkElement Element, int Score)> found = [];
        foreach (FrameworkElement element in _elements.Where(element => HasText(element, setting.Title)))
        {
            FrameworkElement? owner = Ancestors(element).Prepend(element).FirstOrDefault(parent => parent.GetType().Name == setting.Element);
            int score = setting.Containers.Count(container => Ancestors(element).Any(parent => HasText(parent, container)));
            found.Add((owner ?? element, score + (owner == element ? 100 : owner != null ? 50 : 0)));
        }
        if (found.Count == 0)
            return null;
        int best = found.Max(static item => item.Score);
        List<FrameworkElement> matches = found.Where(item => item.Score == best).Select(static item => item.Element).Distinct().ToList();
        return matches[Math.Min(OccurrenceOf(setting.Id), matches.Count) - 1];
    }

    public FrameworkElement? FindText(CatalogText text) => _elements.Find(element => HasText(element, text));

    public void Reveal(FrameworkElement target)
    {
        foreach (FrameworkElement element in Ancestors(target).Reverse().Append(target))
        {
            if (element is TabItem { IsSelected: false } tab)
                tab.SetCurrentValue(TabItem.IsSelectedProperty, true);
            else if (element is System.Windows.Controls.Expander { IsExpanded: false } && CanOpen(element, System.Windows.Controls.Expander.IsExpandedProperty))
                element.SetCurrentValue(System.Windows.Controls.Expander.IsExpandedProperty, true);
            else if (element is OwnExpander { IsExpanded: false } && CanOpen(element, OwnExpander.IsExpandedProperty))
                element.SetCurrentValue(OwnExpander.IsExpandedProperty, true);
        }
    }

    public FrameworkElement? NearestVisible(FrameworkElement hidden)
    {
        FrameworkElement? parent = Ancestors(hidden).FirstOrDefault(static element => element.IsVisible);
        int index = _elements.IndexOf(hidden);
        FrameworkElement? before = _elements.Take(index).LastOrDefault(element => element is OptionControl && element.IsVisible && parent != null && Ancestors(element).Contains(parent));
        return before ?? parent;
    }

    public IEnumerable<FrameworkElement> Ancestors(FrameworkElement element)
    {
        for (DependencyObject? parent = _parents.GetValueOrDefault(element); parent != null; parent = _parents.GetValueOrDefault(parent))
        {
            if (parent is FrameworkElement ancestor)
                yield return ancestor;
        }
    }

    private void Add(DependencyObject element, DependencyObject? parent)
    {
        if (!_parents.TryAdd(element, parent))
            return;
        if (element is FrameworkElement added)
            _elements.Add(added);
        foreach (object? child in ChildrenOf(element).ToList())
        {
            if (child is DependencyObject next)
                Add(next, element);
        }
    }

    private static IEnumerable<object?> ChildrenOf(DependencyObject element)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(element))
            yield return child;
        if (element is OptionControl option)
        {
            yield return option.HeaderExtra;
            yield return option.InnerContent;
        }
        if (element is OwnExpander expander)
            yield return expander.InnerContent;
        if (element is Frame frame)
            yield return frame.Content;
        if (element is not Visual)
            yield break;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            yield return VisualTreeHelper.GetChild(element, index);
    }

    private static bool CanOpen(FrameworkElement element, DependencyProperty isExpanded) =>
        element.IsEnabled && BindingOperations.GetBindingBase(element, isExpanded) == null;

    private static bool HasText(FrameworkElement element, CatalogText text)
    {
        if (text.IsEmpty)
            return false;
        string path = "[" + text.Key + "]";
        string shown = text.Key.Length > 0 ? LocalizedStrings.Find(text.Key) ?? "" : text.Plain;
        LocalValueEnumerator values = element.GetLocalValueEnumerator();
        while (values.MoveNext())
        {
            if (values.Current.Value is BindingExpression binding ? text.Key.Length > 0 && binding.ParentBinding.Path?.Path == path : values.Current.Value is string value && value.Length > 0 && value == shown)
                return true;
        }
        return false;
    }

    private static int OccurrenceOf(string id) =>
        id.LastIndexOf('#') is int mark and >= 0 && int.TryParse(id.AsSpan(mark + 1), out int occurrence) ? Math.Max(1, occurrence) : 1;
}
