using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voidstrap.UI.Elements.Controls;

public sealed class ColorSwatchButton : Button
{
    public const string AccentValue = "Accent";

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label),
        typeof(string),
        typeof(ColorSwatchButton),
        new PropertyMetadata(string.Empty, OnLabelChanged)
    );

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(string),
        typeof(ColorSwatchButton),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged)
    );

    public event EventHandler? ValueChanged;

    private readonly Border _swatch = new()
    {
        Width = 20,
        Height = 20,
        CornerRadius = new CornerRadius(5),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _text = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    public ColorSwatchButton()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        Padding = new Thickness(10, 6, 12, 6);
        _swatch.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
        Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _swatch, _text } };
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Value
    {
        get => (string?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    protected override void OnClick()
    {
        base.OnClick();
        RinColorPickerDialog dialog = new(ReadColor(Value), alphaEnabled: true, title: Label, allowAccent: true);
        if (dialog.ShowOwnedDialog() != true)
            return;
        Color color = dialog.SelectedColor;
        SetCurrentValue(
            ValueProperty,
            dialog.UseAccent ? AccentValue
            : color.A == byte.MaxValue ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : color.ToString(CultureInfo.InvariantCulture)
        );
    }

    private static void OnLabelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ColorSwatchButton button = (ColorSwatchButton)sender;
        button._text.Text = button.Label;
        AutomationProperties.SetName(button, button.Label);
    }

    private static void OnValueChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ColorSwatchButton button = (ColorSwatchButton)sender;
        button._swatch.Background = new SolidColorBrush(ReadColor(button.Value));
        button.ValueChanged?.Invoke(button, EventArgs.Empty);
    }

    private static Color ReadColor(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            return Colors.Transparent;
        if (value.Equals(AccentValue, StringComparison.OrdinalIgnoreCase))
            return SystemAccent.Get();
        if (value.StartsWith('{') && value.EndsWith('}'))
            return (Application.Current?.TryFindResource(value[1..^1]) as SolidColorBrush)?.Color ?? Colors.Transparent;
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch (FormatException)
        {
            return Colors.Transparent;
        }
    }
}
