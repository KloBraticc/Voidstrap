using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

public partial class ModelContentsView : UserControl
{
    private const int AutoExpandLimit = 300;

    private const int MaxDetailsLength = 200000;

    private List<ModelContentsRow> _rows = [];

    public ModelContentsView()
    {
        InitializeComponent();
        Details.FontFamily = AppFont.MonoFamily;
    }

    internal void Show(IReadOnlyList<RbxmInstance> roots)
    {
        bool expandsAll = roots.SelectMany(static root => root.Descendants()).Take(AutoExpandLimit).Count() < AutoExpandLimit;
        List<ModelContentsRow> rows = [];
        foreach (RbxmInstance root in roots)
            AddRows(rows, root, 0, expandsAll ? int.MaxValue : 1);
        _rows = rows;
        Nodes.ItemsSource = _rows;
        Nodes.SelectedItem = rows.FirstOrDefault(static row => ModelDetails.IsScript(row.Node)) ?? rows.FirstOrDefault();
        if (Nodes.SelectedItem != null)
            Nodes.ScrollIntoView(Nodes.SelectedItem);
    }

    internal void Clear()
    {
        _rows = [];
        Nodes.ItemsSource = null;
        Details.Clear();
    }

    private static void AddRows(List<ModelContentsRow> rows, RbxmInstance node, int depth, int expandedLevels)
    {
        bool isExpanded = expandedLevels > 0 && node.Children.Count > 0;
        rows.Add(new ModelContentsRow(node, depth) { IsExpanded = isExpanded });
        if (!isExpanded)
            return;
        foreach (RbxmInstance child in node.Children)
            AddRows(rows, child, depth + 1, expandedLevels - 1);
    }

    private void Toggle(ModelContentsRow row)
    {
        int index = _rows.IndexOf(row);
        if (index < 0 || !row.HasChildren)
            return;
        bool hadFocus = Nodes.IsKeyboardFocusWithin;
        bool wasSelected = ReferenceEquals(Nodes.SelectedItem, row);
        ModelContentsRow changed = new(row.Node, row.Depth) { IsExpanded = !row.IsExpanded };
        List<ModelContentsRow> rows = _rows.Take(index).Append(changed).ToList();
        int next = index + 1;
        if (row.IsExpanded)
            while (next < _rows.Count && _rows[next].Depth > row.Depth)
                next++;
        else
            foreach (RbxmInstance child in row.Node.Children)
                rows.Add(new ModelContentsRow(child, row.Depth + 1));
        rows.AddRange(_rows.Skip(next));
        object? selected = wasSelected ? changed : Nodes.SelectedItem;
        _rows = rows;
        Nodes.ItemsSource = _rows;
        Nodes.SelectedItem = selected is ModelContentsRow kept && _rows.Contains(kept) ? kept : changed;
        Nodes.ScrollIntoView(changed);
        if (!hadFocus)
            return;
        Nodes.UpdateLayout();
        (Nodes.ItemContainerGenerator.ContainerFromItem(Nodes.SelectedItem) as UIElement)?.Focus();
    }

    private void Nodes_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nodes.SelectedItem is not ModelContentsRow row)
            return;
        string text = ModelDetails.Describe(row.Node);
        Details.Text = text.Length > MaxDetailsLength ? text[..MaxDetailsLength] : text;
        Details.ScrollToHome();
    }

    private void Nodes_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(e.OriginalSource) is { } row)
            Toggle(row);
    }

    private void Arrow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1 || RowOf(sender) is not { HasChildren: true } row)
            return;
        e.Handled = true;
        Toggle(row);
    }

    private void Nodes_KeyDown(object sender, KeyEventArgs e)
    {
        if (Nodes.SelectedItem is not ModelContentsRow { HasChildren: true } row || e.Key is not (Key.Left or Key.Right) || row.IsExpanded != (e.Key == Key.Left))
            return;
        e.Handled = true;
        Toggle(row);
    }

    private static ModelContentsRow? RowOf(object source) => source is FrameworkElement { DataContext: ModelContentsRow row } ? row : null;
}
