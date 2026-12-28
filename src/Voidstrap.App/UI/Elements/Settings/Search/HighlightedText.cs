using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Voidstrap.Core.Search;
using TextRange = Voidstrap.Core.Search.TextRange;

namespace Voidstrap.UI.Elements.Settings.Search;

public sealed record HighlightedText(string Text, IReadOnlyList<TextRange> Ranges)
{
    public static readonly DependencyProperty ContentProperty = DependencyProperty.RegisterAttached(
        "Content",
        typeof(HighlightedText),
        typeof(HighlightedText),
        new PropertyMetadata(null, OnContentChanged)
    );

    public static HighlightedText Plain(string text) => new(text, []);

    public static HighlightedText Find(string text, SearchQuery query) => new(text, SearchHighlighter.Find(text, query));

    public static HighlightedText? GetContent(DependencyObject element) => (HighlightedText?)element.GetValue(ContentProperty);

    public static void SetContent(DependencyObject element, HighlightedText? value) => element.SetValue(ContentProperty, value);

    private static void OnContentChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock block)
            return;
        block.Inlines.Clear();
        if (e.NewValue is not HighlightedText content)
            return;
        int position = 0;
        foreach (TextRange range in content.Ranges)
        {
            AddRun(block, content.Text[position..range.Start], false);
            AddRun(block, content.Text[range.Start..range.End], true);
            position = range.End;
        }
        AddRun(block, content.Text[position..], false);
        if (Voidstrap.Utility.Platform.IsWindows)
            return;
        LinuxInlineText.Sanitize(block);
        LinuxTextGuard.Refresh(block);
    }

    private static void AddRun(TextBlock block, string text, bool isMatch)
    {
        if (text.Length == 0)
            return;
        Run run = new(text);
        if (isMatch)
        {
            run.FontWeight = FontWeights.SemiBold;
            run.SetResourceReference(TextElement.ForegroundProperty, "SystemAccentBrush");
        }
        block.Inlines.Add(run);
    }
}
