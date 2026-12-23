using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Controls;

public static class ExpanderIcon
{
    public static readonly DependencyProperty SymbolProperty = DependencyProperty.RegisterAttached(
        "Symbol",
        typeof(SymbolRegular),
        typeof(ExpanderIcon),
        new PropertyMetadata(SymbolRegular.Empty, OnSymbolChanged)
    );

    public static SymbolRegular GetSymbol(DependencyObject element) => (SymbolRegular)element.GetValue(SymbolProperty);

    public static void SetSymbol(DependencyObject element, SymbolRegular value) => element.SetValue(SymbolProperty, value);

    private static void OnSymbolChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not System.Windows.Controls.Expander expander)
            return;
        expander.Loaded -= OnLoaded;
        if (expander.IsLoaded)
            Apply(expander);
        else
            expander.Loaded += OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Expander expander)
            return;
        expander.Loaded -= OnLoaded;
        Apply(expander);
    }

    private static void Apply(System.Windows.Controls.Expander expander)
    {
        expander.ApplyTemplate();
        if (expander.Template?.FindName("ExpanderToggleButton", expander) is not ToggleButton toggle)
            return;
        toggle.ApplyTemplate();
        if (toggle.Template?.FindName("ContentPresenter", toggle) is not ContentPresenter header)
            return;
        if (GetSymbol(expander) == SymbolRegular.Empty)
            header.ClearValue(ContentPresenter.ContentTemplateProperty);
        else
            header.SetResourceReference(ContentPresenter.ContentTemplateProperty, "ExpanderIconHeaderTemplate");
    }
}
