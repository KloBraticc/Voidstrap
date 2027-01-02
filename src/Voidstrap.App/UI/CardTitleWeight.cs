using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace Voidstrap.UI;

public static class CardTitleWeight
{
    private static readonly FontWeight TitleWeight = FontWeights.Medium;

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(CardControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnCardLoaded));
        EventManager.RegisterClassHandler(typeof(CardExpander), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnCardLoaded));
        EventManager.RegisterClassHandler(typeof(CardAction), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnCardLoaded));
    }

    private static void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Control card)
            return;

        object? header = HeaderOf(card);
        switch (header)
        {
            case string:
                if (!ApplyToPresenter(card, header, card is CardExpander))
                {
                    card.SizeChanged -= OnCardFirstSized;
                    card.SizeChanged += OnCardFirstSized;
                }
                break;
            case DependencyObject element:
                if (card is CardExpander && element is FrameworkElement root && root.ReadLocalValue(FrameworkElement.VerticalAlignmentProperty) == DependencyProperty.UnsetValue)
                    root.VerticalAlignment = VerticalAlignment.Center;
                if (FindFirstText(element) is TextBlock title)
                    Apply(title);
                break;
        }
    }

    private static object? HeaderOf(Control card) => card switch
    {
        CardControl control => control.Header,
        CardExpander expander => expander.Header,
        ContentControl content => content.Content,
        _ => null
    };

    private static void OnCardFirstSized(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Control card)
            return;
        card.SizeChanged -= OnCardFirstSized;
        if (HeaderOf(card) is string header)
            ApplyToPresenter(card, header, card is CardExpander);
    }

    private static void Apply(TextBlock title)
    {
        if (title.ReadLocalValue(TextBlock.FontWeightProperty) == DependencyProperty.UnsetValue)
            title.FontWeight = TitleWeight;
    }

    private static bool ApplyToPresenter(DependencyObject root, object header, bool center)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ContentPresenter presenter && ReferenceEquals(presenter.Content, header))
            {
                TextElement.SetFontWeight(presenter, TitleWeight);
                if (center)
                    presenter.VerticalAlignment = VerticalAlignment.Center;
                return true;
            }
            if (ApplyToPresenter(child, header, center))
                return true;
        }
        return false;
    }

    private static TextBlock? FindFirstText(DependencyObject root)
    {
        if (root is TextBlock text)
            return text;

        int count = root is Visual ? VisualTreeHelper.GetChildrenCount(root) : 0;
        for (int i = 0; i < count; i++)
        {
            if (FindFirstText(VisualTreeHelper.GetChild(root, i)) is TextBlock found)
                return found;
        }

        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject node && FindFirstText(node) is TextBlock found)
                return found;
        }
        return null;
    }
}
