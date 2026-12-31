using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal static partial class NativeImaging
{
    [LibraryImport(Library, EntryPoint = "vi_font_open")]
    private static unsafe partial int FontOpen(byte* data, nuint length, uint index, out uint faces, out FontHandle font);

    [LibraryImport(Library, EntryPoint = "vi_font_close")]
    private static partial void FontClose(IntPtr font);

    [LibraryImport(Library, EntryPoint = "vi_font_name")]
    private static partial int FontName(FontHandle font, out IntPtr result, out nuint resultLength);

    [LibraryImport(Library, EntryPoint = "vi_font_characters")]
    private static partial int FontCharacters(FontHandle font, out IntPtr result, out nuint resultLength);

    [LibraryImport(Library, EntryPoint = "vi_font_draw_text")]
    private static unsafe partial int FontDrawText(
        FontHandle font,
        byte* text,
        nuint textLength,
        float size,
        uint maxWidth,
        out uint width,
        out uint height,
        out IntPtr result,
        out nuint resultLength
    );

    [LibraryImport(Library, EntryPoint = "vi_font_draw_glyph")]
    private static partial int FontDrawGlyph(FontHandle font, uint glyph, uint cell, out uint width, out uint height, out IntPtr result, out nuint resultLength);

    public static unsafe FontHandle? OpenFont(byte[] bytes, int index, out int faces)
    {
        faces = 0;
        if (bytes.Length == 0 || index < 0 || !IsAvailable)
            return null;
        fixed (byte* data = bytes)
        {
            int status = FontOpen(data, (nuint)bytes.Length, (uint)index, out uint count, out FontHandle font);
            if (status == StatusOk && !font.IsInvalid)
            {
                faces = (int)Math.Min(count, ushort.MaxValue);
                return font;
            }
            font.Dispose();
            return null;
        }
    }

    public static string ReadFontName(FontHandle font) =>
        Encoding.UTF8.GetString(Take(FontName(font, out IntPtr result, out nuint length), result, length) ?? []);

    public static byte[] ReadFontCharacters(FontHandle font) => Take(FontCharacters(font, out IntPtr result, out nuint length), result, length) ?? [];

    public static unsafe Raster? DrawFontText(FontHandle font, string text, double size, int maxWidth)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(text);
        if (encoded.Length == 0 || maxWidth <= 0)
            return null;
        fixed (byte* data = encoded)
        {
            int status = FontDrawText(font, data, (nuint)encoded.Length, (float)size, (uint)maxWidth, out uint width, out uint height, out IntPtr result, out nuint length);
            return ToRaster(Take(status, result, length), width, height);
        }
    }

    public static Raster? DrawFontGlyph(FontHandle font, uint glyph, int cell)
    {
        int status = FontDrawGlyph(font, glyph, (uint)cell, out uint width, out uint height, out IntPtr result, out nuint length);
        return ToRaster(Take(status, result, length), width, height);
    }

    private static Raster? ToRaster(byte[]? pixels, uint width, uint height) => pixels == null ? null : new Raster((int)width, (int)height, pixels);

    private static byte[]? Take(int status, IntPtr result, nuint length)
    {
        if (status != StatusOk)
            return null;
        try
        {
            byte[] taken = GC.AllocateUninitializedArray<byte>(checked((int)length));
            Marshal.Copy(result, taken, 0, taken.Length);
            return taken;
        }
        finally
        {
            Free(result, length);
        }
    }

    internal sealed class FontHandle : SafeHandle
    {
        public FontHandle()
            : base(IntPtr.Zero, ownsHandle: true) { }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            FontClose(handle);
            return true;
        }
    }
}
