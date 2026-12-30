using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.Elements.Editor;

public partial class KeystrokeThemeEditorWindow
{
    private const string KeyPart = "Key";
    private const string AllKeysPart = "KeyStyle";
    private const string MousePart = "MouseCircle";
    private const string CpsPart = "CpsText";
    private const string StatPart = "StatText";
    private const string InputField = "Input";
    private const string RadiusField = "CornerRadius";

    private static readonly string[] SharedFields =
        ["Background", "PressedBackground", "Foreground", "PressedForeground", "BorderBrush", RadiusField, "Image", "PressedImage"];

    private static readonly Dictionary<string, string[]> PartFields = new()
    {
        [KeyPart] = [InputField, "Text", "Width", "Height", .. SharedFields],
        [AllKeysPart] = SharedFields,
        [MousePart] = ["Size", "Background", "DotFill", "BorderBrush"],
        [CpsPart] = [InputField, "FontSize", "Foreground"],
        [StatPart] = ["FontSize", "Foreground"],
    };

    private XDocument? _themeParts;
    private string? _themePartsSource;
    private bool _showingPart;
    private bool _capturingInput;

    private sealed record ThemePart(XElement Element)
    {
        public string Kind => Element.Name.LocalName;

        public override string ToString() =>
            Kind switch
            {
                AllKeysPart => Strings.Ui_Keystrokes_Editor_AllKeys,
                MousePart => Strings.Ui_Keystrokes_Editor_ExampleMouse,
                CpsPart => $"{Strings.Ui_Keystrokes_Editor_ExampleCps}: {(string?)Element.Attribute(InputField) ?? KeystrokeKeyNames.LeftMouse}",
                StatPart => $"{Strings.Stats_Title}: {(string?)Element.Attribute("Metric")}",
                _ => (string?)Element.Attribute(InputField) ?? KeyPart,
            };
    }

    private ThemePart? SelectedPart => PartPicker.SelectedItem as ThemePart;

    private void ReadThemeParts()
    {
        string source = CodeEditor.Text;
        if (source == _themePartsSource)
            return;

        int selected = PartPicker.SelectedIndex;
        _themePartsSource = source;
        try
        {
            using StringReader input = new(source);
            using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            _themeParts = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            KeystrokeThemeLook.GetKeyStyle(_themeParts.Root!);
        }
        catch (XmlException)
        {
            _themeParts = null;
        }
        VisualPanel.IsEnabled = _themeParts != null;
        ShowParts(null, selected);
    }

    private void ShowParts(XElement? selected, int fallback = 0)
    {
        ThemePart[] parts =
            _themeParts?.Root?.Descendants().Where(static element => PartFields.ContainsKey(element.Name.LocalName)).Select(static element => new ThemePart(element)).ToArray() ?? [];
        _showingPart = true;
        PartPicker.ItemsSource = parts;
        PartPicker.SelectedItem = parts.FirstOrDefault(part => part.Element == selected) ?? parts.ElementAtOrDefault(fallback) ?? parts.FirstOrDefault();
        _showingPart = false;
        ShowPart();
    }

    private void OnPartChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_showingPart)
            ShowPart();
    }

    private void ShowPart()
    {
        StopInputCapture();
        ThemePart? part = SelectedPart;
        string[] fields = part == null ? [] : PartFields[part.Kind];
        bool single = part != null && part.Kind != AllKeysPart;
        PartActions.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
        ResetPartButton.Visibility = part?.Kind == KeyPart ? Visibility.Visible : Visibility.Collapsed;

        _showingPart = true;
        foreach (FrameworkElement row in FieldRows.Children)
        {
            string field = (string)row.Tag;
            bool shown = fields.Contains(field);
            row.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown)
                ShowField(field);
        }
        _showingPart = false;
    }

    private void ShowField(string field)
    {
        string? own = (string?)SelectedPart!.Element.Attribute(field);
        string? value = own ?? InheritedValue(field);
        switch (FindFieldControl(field))
        {
            case ColorSwatchButton swatch:
                swatch.Value = value;
                break;
            case TextBox { IsKeyboardFocused: false } box:
                box.Text = own ?? string.Empty;
                break;
            case Slider slider:
                slider.Value = double.TryParse(value?.Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;
                break;
            case TextBlock image:
                image.Text = value?.Replace("theme://", string.Empty);
                break;
            case Button capture:
                capture.Content = value ?? KeystrokeKeyNames.LeftMouse;
                break;
        }
    }

    private string? InheritedValue(string field)
    {
        XElement root = _themeParts!.Root!;
        if (SelectedPart!.Kind is KeyPart or AllKeysPart && (string?)KeystrokeThemeLook.GetKeyStyle(root).Attribute(field) is { } shared)
            return shared;
        KeystrokesLook defaults = KeystrokeThemeLook.Defaults;
        return field switch
        {
            "Background" => defaults.KeyColor,
            "PressedBackground" or "DotFill" => defaults.PressedColor,
            "Foreground" => defaults.TextColor,
            "PressedForeground" => defaults.PressedTextColor,
            "BorderBrush" => defaults.BorderColor,
            RadiusField => defaults.CornerRadius?.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    private FrameworkElement? FindFieldControl(string field) =>
        field switch
        {
            InputField => InputButton,
            RadiusField => RadiusSlider,
            "Image" => ImageName,
            "PressedImage" => PressedImageName,
            _ => FieldRows.Children.Cast<FrameworkElement>().Where(row => (string)row.Tag == field).Select(FindEditor).FirstOrDefault(),
        };

    private static FrameworkElement? FindEditor(FrameworkElement row) =>
        row is Panel panel ? panel.Children.OfType<TextBox>().FirstOrDefault() : row;

    private void SetField(string field, string? value)
    {
        if (_showingPart || SelectedPart is not { } part || _themeParts?.Root is not { } root)
            return;
        if (part.Kind == AllKeysPart && value != null)
            KeystrokeThemeLook.SetForKeys(root, field, value);
        else if (value == null)
            KeystrokeThemeLook.Clear(part.Element, field);
        else
            KeystrokeThemeLook.Set(part.Element, field, value);
        ApplyParts(part.Element);
    }

    private void ApplyParts(XElement? selected)
    {
        _themePartsSource = _themeParts!.ToString(SaveOptions.DisableFormatting);
        ReplaceCode(_themePartsSource);
        ShowParts(selected);
    }

    private void OnColorChanged(object? sender, EventArgs e)
    {
        if (sender is ColorSwatchButton { Tag: string field, Value: { } value })
            SetField(field, value);
    }

    private void OnFieldTextChanged(object sender, TextChangedEventArgs e)
    {
        TextBox box = (TextBox)sender;
        string field = (string)((FrameworkElement)box.Parent).Tag;
        string text = box.Text.Trim();
        if (text.Length == 0)
            SetField(field, null);
        else if (field == "Text")
            SetField(field, box.Text);
        else if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) && number is > 0 and <= 1000)
            SetField(field, number.ToString(CultureInfo.InvariantCulture));
    }

    private void OnRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        SetField(RadiusField, Math.Round(e.NewValue).ToString(CultureInfo.InvariantCulture));

    private void OnChooseImage(object sender, RoutedEventArgs e)
    {
        if (ImportImage() is { } image)
            SetField((string)((FrameworkElement)sender).Tag, image);
    }

    private void OnClearImage(object sender, RoutedEventArgs e) => SetField((string)((FrameworkElement)sender).Tag, null);

    private void OnInputClicked(object sender, RoutedEventArgs e)
    {
        _capturingInput = true;
        InputButton.Content = Strings.Ui_RiShade_OverlayKey_Press;
        InputButton.Focus();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingInput)
            return;
        e.Handled = true;
        if (e.Key == Key.Escape)
            ShowPart();
        else
            FinishInputCapture(KeystrokeKeyNames.FromEvent(e));
    }

    private void OnInputMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_capturingInput)
            return;
        e.Handled = true;
        FinishInputCapture(KeystrokeKeyNames.FromButton(e.ChangedButton));
    }

    private void OnInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_capturingInput)
            ShowPart();
    }

    private void FinishInputCapture(string? name)
    {
        if (name == null)
            return;
        StopInputCapture();
        SetField(InputField, name);
    }

    private void StopInputCapture() => _capturingInput = false;

    private void OnResetPart(object sender, RoutedEventArgs e)
    {
        if (SelectedPart is not { } part || _themeParts == null)
            return;
        foreach (string field in PartFields[KeyPart].Where(static field => field != InputField))
            KeystrokeThemeLook.Clear(part.Element, field);
        ApplyParts(part.Element);
    }

    private void OnAddPart(object sender, RoutedEventArgs e)
    {
        if (_themeParts?.Root is not { } root)
            return;
        string kind = (string)((FrameworkElement)sender).Tag;
        XElement part = new(kind);
        if (kind != MousePart)
            part.SetAttributeValue(InputField, kind == CpsPart ? KeystrokeKeyNames.LeftMouse : "E");
        XElement? anchor = SelectedPart is { Kind: not AllKeysPart } selected
            ? selected.Element
            : root.Descendants().LastOrDefault(static element => element.Name.LocalName == KeyPart);
        if (kind == KeyPart && anchor != null)
        {
            part.SetAttributeValue("Margin", "3,0,0,0");
            anchor.AddAfterSelf(part);
        }
        else
        {
            part.SetAttributeValue("Margin", "0,3,0,0");
            (root.Elements().FirstOrDefault(static element => element.Name.LocalName == "StackPanel") ?? root).Add(part);
        }
        ApplyParts(part);
    }

    private void OnDeletePart(object sender, RoutedEventArgs e)
    {
        if (SelectedPart is not { Kind: not AllKeysPart } part)
            return;
        part.Element.Remove();
        ApplyParts(null);
    }

    private void OnMovePartUp(object sender, RoutedEventArgs e) => MovePart(-1);

    private void OnMovePartDown(object sender, RoutedEventArgs e) => MovePart(1);

    private void MovePart(int step)
    {
        if (SelectedPart is not { Kind: not AllKeysPart } part)
            return;
        XElement element = part.Element;
        XElement? neighbor = step < 0 ? element.ElementsBeforeSelf().LastOrDefault() : element.ElementsAfterSelf().FirstOrDefault();
        XElement? row = element.Parent;
        if (neighbor != null && neighbor.Name.LocalName != AllKeysPart)
        {
            element.Remove();
            if (step < 0)
                neighbor.AddBeforeSelf(element);
            else
                neighbor.AddAfterSelf(element);
        }
        else if (row != null && NeighborRow(row, step) is { } target)
        {
            element.Remove();
            if (step < 0)
                target.Add(element);
            else
                target.AddFirst(element);
        }
        else
        {
            return;
        }
        ApplyParts(element);
    }

    private static XElement? NeighborRow(XElement row, int step)
    {
        XElement? neighbor = step < 0 ? row.ElementsBeforeSelf().LastOrDefault() : row.ElementsAfterSelf().FirstOrDefault();
        return neighbor?.Name.LocalName == "StackPanel" ? neighbor : null;
    }
}
