using System.Buffers.Binary;

namespace Voidstrap.Integrations;

internal sealed class FontFile : IDisposable
{
    private const int ThumbnailWidth = 512;

    private static readonly uint[] Signatures = [0x00010000, 0x4F54544F, 0x74746366, 0x74727565];

    private static readonly string[] ThumbnailLetters = ["Aa", "Аа", "Αα"];

    private static readonly string[] Samples =
    [
        "ABCDEFGHIJKLMNOPQRSTUVWXYZ abcdefghijklmnopqrstuvwxyz 0123456789",
        "АБВГДЕЖЗИЙКЛМН абвгдежзийклмн",
        "ΑΒΓΔΕΖΗΘΙΚΛ αβγδεζηθικλ",
        "مرحبا بالعالم",
        "שלום עולם",
        "नमस्ते दुनिया",
        "নমস্কার বিশ্ব",
        "ਸਤ ਸ੍ਰੀ ਅਕਾਲ",
        "નમસ્તે દુનિયા",
        "வணக்கம் உலகம்",
        "నమస్కారం ప్రపంచం",
        "ನಮಸ್ಕಾರ ಜಗತ್ತು",
        "നമസ്കാരം ലോകം",
        "ආයුබෝවන් ලෝකය",
        "สวัสดีชาวโลก",
        "ສະບາຍດີຊາວໂລກ",
        "မင်္ဂလာပါကမ္ဘာ",
        "សួស្តីពិភពលោក",
        "გამარჯობა მსოფლიო",
        "Բարեւ աշխարհ",
        "こんにちは世界",
        "你好世界",
        "안녕하세요 세계",
        "😀🎮🔥🚀🎉👍",
    ];

    private readonly NativeImaging.FontHandle _font;

    private FontFile(NativeImaging.FontHandle font, int faces)
    {
        _font = font;
        Faces = faces;
        Name = NativeImaging.ReadFontName(font);
        Characters = ReadCharacters(font);
    }

    public string Name { get; }

    public int Faces { get; }

    public IReadOnlyList<FontCharacter> Characters { get; }

    public static bool IsFont(ReadOnlySpan<byte> data) => data.Length > 12 && Signatures.Contains(BinaryPrimitives.ReadUInt32BigEndian(data));

    public static FontFile? Open(byte[] data, int face = 0) =>
        NativeImaging.OpenFont(data, face, out int faces) is { } font ? new FontFile(font, faces) : null;

    public static bool IsReadable(byte[] data)
    {
        if (!NativeImaging.IsAvailable)
            return IsFont(data);
        using NativeImaging.FontHandle? font = IsFont(data) ? NativeImaging.OpenFont(data, 0, out _) : null;
        return font != null;
    }

    public static Raster? DrawThumbnail(byte[] data, int size)
    {
        using FontFile? font = Open(data);
        if (font == null || font.Characters.Count == 0)
            return null;
        return font.FindCovered(ThumbnailLetters).FirstOrDefault() is { } letters
            ? font.DrawText(letters, size, ThumbnailWidth)
            : font.DrawCharacter(font.Characters[font.Characters.Count / 2], size);
    }

    public IReadOnlyList<string> FindSamples() => FindCovered(Samples);

    public Raster? DrawText(string text, double size, int maxWidth) => NativeImaging.DrawFontText(_font, text, size, maxWidth);

    public Raster? DrawCharacter(FontCharacter character, int cell) => NativeImaging.DrawFontGlyph(_font, character.Glyph, cell);

    private List<string> FindCovered(string[] texts)
    {
        HashSet<int> known = Characters.Select(static character => character.Code).ToHashSet();
        return texts.Where(text => text.EnumerateRunes().All(letter => Rune.IsWhiteSpace(letter) || known.Contains(letter.Value))).ToList();
    }

    private static List<FontCharacter> ReadCharacters(NativeImaging.FontHandle font)
    {
        const int entryBytes = 8;
        ReadOnlySpan<byte> entries = NativeImaging.ReadFontCharacters(font);
        List<FontCharacter> characters = new(entries.Length / entryBytes);
        for (; entries.Length >= entryBytes; entries = entries[entryBytes..])
        {
            int code = BinaryPrimitives.ReadInt32LittleEndian(entries);
            if (code == 0 || IsVisible(new Rune(code)))
                characters.Add(new FontCharacter(code, BinaryPrimitives.ReadUInt32LittleEndian(entries[4..])));
        }
        return characters;
    }

    private static bool IsVisible(Rune letter) =>
        Rune.GetUnicodeCategory(letter)
            is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
        && letter.Value is not (>= 0xFE00 and <= 0xFE0F);

    public void Dispose() => _font.Dispose();
}
