using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace Voidstrap.UI.Elements.Controls;

public sealed class ReusingGrid : Panel
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items),
        typeof(IEnumerable),
        typeof(ReusingGrid),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, OnItemsChanged)
    );

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate),
        typeof(DataTemplate),
        typeof(ReusingGrid),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, OnItemTemplateChanged)
    );

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns),
        typeof(int),
        typeof(ReusingGrid),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure)
    );

    private int _count;

    public IEnumerable? Items
    {
        get => (IEnumerable?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private static void OnItemsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e) => ((ReusingGrid)element).ShowItems();

    private static void OnItemTemplateChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        foreach (ContentPresenter cell in ((ReusingGrid)element).Children)
            cell.ContentTemplate = (DataTemplate?)e.NewValue;
    }

    private void ShowItems()
    {
        _count = 0;
        foreach (object item in Items ?? Array.Empty<object>())
        {
            if (_count == Children.Count)
                Children.Add(new ContentPresenter { ContentTemplate = ItemTemplate });
            ContentPresenter cell = (ContentPresenter)Children[_count++];
            cell.Content = item;
            cell.Visibility = Visibility.Visible;
        }
        for (int index = _count; index < Children.Count; index++)
            Children[index].Visibility = Visibility.Collapsed;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int columns = Math.Max(1, Columns);
        Size cell = new(availableSize.Width / columns, double.PositiveInfinity);
        double width = 0;
        double height = 0;
        for (int start = 0; start < _count; start += columns)
        {
            double row = 0;
            for (int index = start; index < Math.Min(_count, start + columns); index++)
            {
                UIElement child = Children[index];
                child.Measure(cell);
                width = Math.Max(width, child.DesiredSize.Width);
                row = Math.Max(row, child.DesiredSize.Height);
            }
            height += row;
        }
        return new Size(width * columns, Math.Ceiling(height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int columns = Math.Max(1, Columns);
        double width = finalSize.Width / columns;
        double top = 0;
        for (int start = 0; start < _count; start += columns)
        {
            int end = Math.Min(_count, start + columns);
            double row = 0;
            for (int index = start; index < end; index++)
                row = Math.Max(row, Children[index].DesiredSize.Height);
            for (int index = start; index < end; index++)
                Children[index].Arrange(new Rect((index - start) * width, top, width, row));
            top += row;
        }
        return finalSize;
    }
}
