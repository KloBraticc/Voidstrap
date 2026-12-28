using System;
using System.Runtime.InteropServices;

namespace Voidstrap.Performance;

internal sealed partial class TestWindow
{
    private const int TrueColor = 4;
    private const int InputOutput = 1;
    private const nuint BackPixel = 1 << 1;
    private const nuint BorderPixel = 1 << 3;
    private const nuint OverrideRedirect = 1 << 9;
    private const nuint Colormap = 1 << 13;

    private static nint _display;
    private static nint _root;
    private static VisualInfo _visual;
    private static nint _colormap;
    private readonly nint _context;

    public nint Handle { get; }
    public int Left { get; private set; }
    public int Top { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool Mapped { get; private set; } = true;
    public double Opacity { get; set; } = 1;
    public byte[] Pixels { get; private set; }

    public static void Connect()
    {
        _display = XOpenDisplay(0);
        if (_display == 0)
            throw new InvalidOperationException("No X display");
        _root = XDefaultRootWindow(_display);
        if (XMatchVisualInfo(_display, XDefaultScreen(_display), 32, TrueColor, out _visual) == 0)
            throw new InvalidOperationException("No 32 bit visual");
        _colormap = XCreateColormap(_display, _root, _visual.Visual, 0);
        XCompositeRedirectSubwindows(_display, _root, 0);
        XSync(_display, 0);
    }

    public static void Sync() => XSync(_display, 0);

    public TestWindow(int left, int top, int width, int height)
    {
        (Left, Top, Width, Height) = (left, top, width, height);
        Pixels = new byte[width * height * 4];
        WindowAttributes attributes = new() { OverrideRedirect = 1, Colormap = _colormap };
        Handle = XCreateWindow(
            _display, _root, left, top, (uint)width, (uint)height, 0, 32, InputOutput, _visual.Visual,
            BackPixel | BorderPixel | OverrideRedirect | Colormap, ref attributes
        );
        _context = XCreateGC(_display, Handle, 0, 0);
        XMapWindow(_display, Handle);
    }

    public void Fill(int left, int top, int width, int height, uint premultiplied)
    {
        width = Math.Min(width, Width - left);
        height = Math.Min(height, Height - top);
        if (!Mapped || width <= 0 || height <= 0)
            return;
        XSetForeground(_display, _context, premultiplied);
        XFillRectangle(_display, Handle, _context, left, top, (uint)width, (uint)height);
        Span<uint> pixels = MemoryMarshal.Cast<byte, uint>(Pixels.AsSpan());
        for (int y = top; y < top + height; y++)
            pixels.Slice(y * Width + left, width).Fill(premultiplied);
    }

    public void Move(int left, int top)
    {
        (Left, Top) = (left, top);
        XMoveWindow(_display, Handle, left, top);
    }

    public void Resize(int width, int height)
    {
        (Width, Height) = (width, height);
        Pixels = new byte[width * height * 4];
        XResizeWindow(_display, Handle, (uint)width, (uint)height);
        XClearWindow(_display, Handle);
    }

    public void SetMapped(bool mapped)
    {
        if (Mapped == mapped)
            return;
        Mapped = mapped;
        if (mapped)
        {
            Array.Clear(Pixels);
            XMapWindow(_display, Handle);
            XClearWindow(_display, Handle);
        }
        else
        {
            XUnmapWindow(_display, Handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VisualInfo
    {
        public nint Visual;
        public nint VisualId;
        public int Screen;
        public int Depth;
        public int Class;
        public nuint RedMask;
        public nuint GreenMask;
        public nuint BlueMask;
        public int ColormapSize;
        public int BitsPerRgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowAttributes
    {
        public nint BackgroundPixmap;
        public nuint BackgroundPixel;
        public nint BorderPixmap;
        public nuint BorderPixel;
        public int BitGravity;
        public int WinGravity;
        public int BackingStore;
        public nuint BackingPlanes;
        public nuint BackingPixel;
        public int SaveUnder;
        public nint EventMask;
        public nint DoNotPropagateMask;
        public int OverrideRedirect;
        public nint Colormap;
        public nint Cursor;
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial nint XDefaultRootWindow(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XDefaultScreen(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XMatchVisualInfo(nint display, int screen, int depth, int visualClass, out VisualInfo info);

    [LibraryImport("libX11.so.6")]
    private static partial nint XCreateColormap(nint display, nint window, nint visual, int allocate);

    [LibraryImport("libX11.so.6")]
    private static partial nint XCreateWindow(
        nint display, nint parent, int x, int y, uint width, uint height, uint border, int depth, uint windowClass, nint visual,
        nuint mask, ref WindowAttributes attributes
    );

    [LibraryImport("libX11.so.6")]
    private static partial nint XCreateGC(nint display, nint window, nuint mask, nint values);

    [LibraryImport("libX11.so.6")]
    private static partial int XMapWindow(nint display, nint window);

    [LibraryImport("libX11.so.6")]
    private static partial int XUnmapWindow(nint display, nint window);

    [LibraryImport("libX11.so.6")]
    private static partial int XMoveWindow(nint display, nint window, int x, int y);

    [LibraryImport("libX11.so.6")]
    private static partial int XResizeWindow(nint display, nint window, uint width, uint height);

    [LibraryImport("libX11.so.6")]
    private static partial int XClearWindow(nint display, nint window);

    [LibraryImport("libX11.so.6")]
    private static partial int XSetForeground(nint display, nint context, nuint pixel);

    [LibraryImport("libX11.so.6")]
    private static partial int XFillRectangle(nint display, nint window, nint context, int x, int y, uint width, uint height);

    [LibraryImport("libX11.so.6")]
    private static partial int XSync(nint display, int discard);

    [LibraryImport("libXcomposite.so.1")]
    private static partial void XCompositeRedirectSubwindows(nint display, nint window, int update);
}
