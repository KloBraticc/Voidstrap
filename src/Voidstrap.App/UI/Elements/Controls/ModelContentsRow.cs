using System.Windows;
using Voidstrap.Integrations;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class ModelContentsRow(RbxmInstance node, int depth)
{
    private const double Step = 14;

    public RbxmInstance Node { get; } = node;

    public int Depth { get; } = depth;

    public string Name { get; } = node.Name.Length > 0 ? node.Name : node.ClassName;

    public string ClassName { get; } = node.ClassName;

    public bool HasChildren { get; } = node.Children.Count > 0;

    public bool IsExpanded { get; init; }

    public Thickness Indent => new(Depth * Step, 0, 0, 0);

    public SymbolRegular Arrow => IsExpanded ? SymbolRegular.ChevronDown20 : SymbolRegular.ChevronRight20;
}
