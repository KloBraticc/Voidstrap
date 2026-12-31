using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class FontTextRow(Raster picture, double scale)
{
    public ImageSource Picture { get; } = AssetImage.ToPicture(picture);

    public double Width { get; } = picture.Width / scale;

    public double Height { get; } = picture.Height / scale;
}

internal sealed record FontCharacterRow(IReadOnlyList<FontCharacterCell> Cells);

internal sealed class FontCharacterCell(FontFile font, FontCharacter character, int pixels)
{
    public string Label { get; } = character.Label;

    public BitmapSource? Picture => font.DrawCharacter(character, pixels) is { } picture ? AssetImage.ToPicture(picture) : null;
}
