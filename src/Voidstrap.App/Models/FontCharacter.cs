namespace Voidstrap.Models;

public readonly record struct FontCharacter(int Code, uint Glyph)
{
    public string Label => Code > 0 ? "U+" + Code.ToString("X4", CultureInfo.InvariantCulture) : "#" + Glyph.ToString(CultureInfo.InvariantCulture);
}
