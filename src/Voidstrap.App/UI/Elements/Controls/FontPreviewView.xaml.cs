using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

public partial class FontPreviewView : UserControl
{
    private const int CellSize = 44;

    private const double ScrollBarWidth = 22;

    private const double TextMargin = 8;

    private const double SampleSize = 24;

    private static readonly double[] TextSizes = [40, 28, 20, 14];

    private FontFile? _font;

    private byte[]? _collection;

    private double _drawnWidth;

    public FontPreviewView()
    {
        InitializeComponent();
    }

    internal void Show(byte[] data, FontFile font)
    {
        Clear();
        if (font.Faces > 1)
        {
            Faces.ItemsSource = Enumerable.Range(1, font.Faces).ToList();
            Faces.SelectedIndex = 0;
            Faces.Visibility = Visibility.Visible;
            _collection = data;
        }
        ShowFont(font);
    }

    internal void Clear()
    {
        Rows.ItemsSource = null;
        _collection = null;
        Faces.ItemsSource = null;
        Faces.Visibility = Visibility.Collapsed;
        FontName.Text = "";
        _font?.Dispose();
        _font = null;
        Sample.Text = "";
    }

    private void ShowFont(FontFile font)
    {
        FontFile? previous = _font;
        _font = font;
        FontName.Text = font.Name;
        ShowRows();
        previous?.Dispose();
    }

    private void ShowRows()
    {
        double width = _drawnWidth = Rows.ActualWidth;
        double room = width - Rows.Padding.Left - ScrollBarWidth;
        if (_font is not { } font || room < CellSize)
            return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        List<object> rows = [.. DrawTexts(font, (int)((room - TextMargin) * scale), scale), string.Format(Strings.Ui_Preview_Characters, font.Characters.Count)];
        int pixels = (int)Math.Round(CellSize * scale);
        rows.AddRange(font.Characters.Chunk((int)(room / CellSize)).Select(characters => new FontCharacterRow(characters.Select(character => new FontCharacterCell(font, character, pixels)).ToList())));
        Rows.ItemsSource = rows;
    }

    private List<FontTextRow> DrawTexts(FontFile font, int width, double scale)
    {
        string typed = Sample.Text.Trim();
        IEnumerable<(string Text, double Size)> texts = typed.Length > 0
            ? TextSizes.Select(size => (typed, size))
            : font.FindSamples().Select(static text => (text, SampleSize));
        return texts
            .Select(text => font.DrawText(text.Text, text.Size * scale, width))
            .OfType<Raster>()
            .Select(picture => new FontTextRow(picture, scale))
            .ToList();
    }

    private void Sample_TextChanged(object sender, TextChangedEventArgs e) => ShowRows();

    private void Rows_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width != _drawnWidth)
            ShowRows();
    }

    private void Faces_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_collection != null && Faces.SelectedIndex >= 0 && FontFile.Open(_collection, Faces.SelectedIndex) is { } font)
            ShowFont(font);
    }
}
