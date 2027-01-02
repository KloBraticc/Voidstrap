using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Voidstrap.UI.ViewModels.Chat;

namespace Voidstrap.UI.Elements.Chat;

public sealed class ChatLineView : StackPanel
{
    private const double WidestBubble = 420;

    private const double UnsentOpacity = 0.6;

    private static readonly CornerRadius MyCorners = new(14, 14, 4, 14);

    private static readonly CornerRadius TheirCorners = new(14, 14, 14, 4);

    private static readonly CubicEase Settle = new() { EasingMode = EasingMode.EaseOut };

    private ChatLine? _line;

    public ChatLineView()
    {
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => Follow(e.NewValue as ChatLine);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_line == null)
            Follow(DataContext as ChatLine);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Follow(null);

    private void Follow(ChatLine? line)
    {
        if (_line == line)
            return;
        if (_line != null)
            _line.Changed -= Show;
        _line = line;
        if (line == null)
            return;
        line.Changed += Show;
        Show();
    }

    private void Show()
    {
        if (_line is not { } line)
            return;
        Children.Clear();
        Margin = new Thickness(0, line.Gap, 0, 0);
        if (line.When != null)
            Children.Add(CreateText(line.When, 11, "TextFillColorTertiaryBrush", HorizontalAlignment.Center, new Thickness(0, 14, 0, 6)));
        if (line.Sender != null)
            Children.Add(CreateText(line.Sender, 11, "TextFillColorSecondaryBrush", HorizontalAlignment.Left, new Thickness(12, 0, 0, 3)));
        FrameworkElement words = line.IsNotice
            ? CreateText(line.Text, 12, "TextFillColorTertiaryBrush", HorizontalAlignment.Center, new Thickness(0, 4, 0, 4))
            : CreateBubble(line);
        Children.Add(words);
        if (line.IsFailed)
            Children.Add(CreateText(Strings.Ui_Chat_NotSent, 11, "SystemFillColorCriticalBrush", HorizontalAlignment.Right, new Thickness(0, 3, 4, 0)));
        Cursor = line.IsFailed ? Cursors.Hand : null;
        if (!line.IsNew)
            return;
        line.IsNew = false;
        if (!LinuxUiPerformance.ReducedMotion)
            Appear(words, line.IsMine);
    }

    private static Border CreateBubble(ChatLine line)
    {
        TextBlock words = CreateText(line.Text, 13, line.IsMine ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush", HorizontalAlignment.Left, default);
        if (line.IsHidden)
            words.FontStyle = FontStyles.Italic;
        Border bubble = new()
        {
            MaxWidth = WidestBubble,
            Padding = new Thickness(13, 8, 13, 8),
            HorizontalAlignment = line.IsMine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            CornerRadius = line.IsMine ? MyCorners : TheirCorners,
            Opacity = line.IsSending || line.IsFailed ? UnsentOpacity : 1,
            Child = words,
        };
        bubble.SetResourceReference(Border.BackgroundProperty, line.IsMine ? "AccentFillColorDefaultBrush" : "ControlFillColorDefaultBrush");
        return bubble;
    }

    private static TextBlock CreateText(string text, double size, string brush, HorizontalAlignment side, Thickness margin)
    {
        TextBlock block = new()
        {
            Text = text,
            FontSize = size,
            Margin = margin,
            HorizontalAlignment = side,
            TextAlignment = side == HorizontalAlignment.Center ? TextAlignment.Center : TextAlignment.Left,
            TextWrapping = TextWrapping.Wrap,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static void Appear(FrameworkElement words, bool isMine)
    {
        ScaleTransform zoom = new();
        words.RenderTransformOrigin = new Point(isMine ? 1 : 0, 1);
        words.RenderTransform = zoom;
        DoubleAnimation grow = new(0.8, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = Settle };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        words.BeginAnimation(OpacityProperty, new DoubleAnimation(0, words.Opacity, TimeSpan.FromMilliseconds(140)) { FillBehavior = FillBehavior.Stop });
    }
}
