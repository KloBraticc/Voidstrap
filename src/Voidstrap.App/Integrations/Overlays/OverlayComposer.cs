using System;
using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Overlays;

internal readonly record struct OverlayRegion(int Left, int Top, int Right, int Bottom)
{
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    public int Width => Math.Max(0, Right - Left);

    public int Height => Math.Max(0, Bottom - Top);

    public OverlayRegion Union(OverlayRegion other)
    {
        if (IsEmpty)
            return other;
        if (other.IsEmpty)
            return this;
        return new OverlayRegion(
            Math.Min(Left, other.Left),
            Math.Min(Top, other.Top),
            Math.Max(Right, other.Right),
            Math.Max(Bottom, other.Bottom)
        );
    }

    public OverlayRegion Intersect(OverlayRegion other)
    {
        OverlayRegion shared = new(
            Math.Max(Left, other.Left),
            Math.Max(Top, other.Top),
            Math.Min(Right, other.Right),
            Math.Min(Bottom, other.Bottom)
        );
        return shared.IsEmpty ? default : shared;
    }
}

internal readonly record struct OverlayPlacement(
    int Left,
    int Top,
    int SourceWidth,
    int SourceHeight,
    double ScaleX,
    double ScaleY,
    double Opacity
)
{
    private int TargetLeft => (int)Math.Round(Left * ScaleX);

    private int TargetTop => (int)Math.Round(Top * ScaleY);

    public OverlayRegion Area =>
        new(
            TargetLeft,
            TargetTop,
            TargetLeft + Math.Max(1, (int)Math.Round(SourceWidth * ScaleX)),
            TargetTop + Math.Max(1, (int)Math.Round(SourceHeight * ScaleY))
        );

    public OverlayRegion ToTarget(OverlayRegion source)
    {
        if (source.IsEmpty)
            return default;
        if (ScaleX == 1 && ScaleY == 1)
            return new OverlayRegion(source.Left + Left, source.Top + Top, source.Right + Left, source.Bottom + Top);
        return new OverlayRegion(
            TargetLeft + (int)Math.Floor(source.Left * ScaleX) - 1,
            TargetTop + (int)Math.Floor(source.Top * ScaleY) - 1,
            source.Right >= SourceWidth ? Area.Right : TargetLeft + (int)Math.Ceiling(source.Right * ScaleX) + 1,
            source.Bottom >= SourceHeight ? Area.Bottom : TargetTop + (int)Math.Ceiling(source.Bottom * ScaleY) + 1
        ).Intersect(Area);
    }

    public int SourceX(int targetX) => Math.Min(SourceWidth - 1, (int)((targetX - TargetLeft) / ScaleX));

    public int SourceY(int targetY) => Math.Min(SourceHeight - 1, (int)((targetY - TargetTop) / ScaleY));
}

internal static class OverlayComposer
{
    private const uint AlphaMask = 0xFF000000;

    public static OverlayRegion FindChange(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int width, int height)
    {
        int stride = width * 4;
        int top = 0;
        while (top < height && previous.Slice(top * stride, stride).SequenceEqual(current.Slice(top * stride, stride)))
            top++;
        if (top == height)
            return default;
        int bottom = height;
        while (previous.Slice((bottom - 1) * stride, stride).SequenceEqual(current.Slice((bottom - 1) * stride, stride)))
            bottom--;
        int left = width;
        int right = 0;
        for (int y = top; y < bottom; y++)
        {
            ReadOnlySpan<uint> before = MemoryMarshal.Cast<byte, uint>(previous.Slice(y * stride, stride));
            ReadOnlySpan<uint> after = MemoryMarshal.Cast<byte, uint>(current.Slice(y * stride, stride));
            int first = before.CommonPrefixLength(after);
            if (first == width)
                continue;
            left = Math.Min(left, first);
            int last = width;
            while (last > right && before[last - 1] == after[last - 1])
                last--;
            right = Math.Max(right, last);
        }
        return new OverlayRegion(left, top, right, bottom);
    }

    public static void Clear(Span<byte> target, int targetWidth, OverlayRegion region)
    {
        for (int y = region.Top; y < region.Bottom; y++)
            target.Slice((y * targetWidth + region.Left) * 4, region.Width * 4).Clear();
    }

    public static bool HasContent(ReadOnlySpan<byte> source, OverlayPlacement placement, OverlayRegion frame)
    {
        OverlayRegion region = placement.Area.Intersect(frame);
        ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(source);
        for (int y = region.Top; y < region.Bottom; y++)
        {
            int row = placement.SourceY(y) * placement.SourceWidth;
            for (int x = region.Left; x < region.Right; x++)
            {
                uint alpha = pixels[row + placement.SourceX(x)] >> 24;
                if (alpha != 0 && (int)(alpha * placement.Opacity) != 0)
                    return true;
            }
        }
        return false;
    }

    public static void Blend(Span<byte> target, int targetWidth, ReadOnlySpan<byte> source, OverlayPlacement placement, OverlayRegion region)
    {
        region = region.Intersect(placement.Area);
        bool direct = placement.ScaleX == 1 && placement.ScaleY == 1 && placement.Opacity == 1;
        for (int y = region.Top; y < region.Bottom; y++)
        {
            Span<byte> row = target.Slice((y * targetWidth + region.Left) * 4, region.Width * 4);
            int sourceRow = placement.SourceY(y) * placement.SourceWidth;
            if (direct)
                BlendRow(row, source.Slice((sourceRow + region.Left - placement.Left) * 4, region.Width * 4));
            else
                BlendScaledRow(row, source.Slice(sourceRow * 4, placement.SourceWidth * 4), placement, region.Left);
        }
    }

    private static void BlendRow(Span<byte> targetBytes, ReadOnlySpan<byte> sourceBytes)
    {
        Span<uint> target = MemoryMarshal.Cast<byte, uint>(targetBytes);
        ReadOnlySpan<uint> source = MemoryMarshal.Cast<byte, uint>(sourceBytes);
        for (int x = 0; x < target.Length && x < source.Length; x++)
        {
            uint pixel = source[x];
            uint alpha = pixel & AlphaMask;
            if (alpha == 0)
                continue;
            uint below = target[x];
            target[x] = below == 0 || alpha == AlphaMask ? pixel : Over(pixel, below, 255 - (alpha >> 24));
        }
    }

    private static uint Over(uint pixel, uint below, uint inverse)
    {
        uint blue = Math.Min(255, (pixel & 255) + (below & 255) * inverse / 255);
        uint green = Math.Min(255, ((pixel >> 8) & 255) + ((below >> 8) & 255) * inverse / 255);
        uint red = Math.Min(255, ((pixel >> 16) & 255) + ((below >> 16) & 255) * inverse / 255);
        uint alpha = (pixel >> 24) + (below >> 24) * inverse / 255;
        return blue | green << 8 | red << 16 | alpha << 24;
    }

    private static void BlendScaledRow(Span<byte> target, ReadOnlySpan<byte> source, OverlayPlacement placement, int left)
    {
        double opacity = placement.Opacity;
        for (int index = 0; index < target.Length; index += 4)
        {
            int pixel = placement.SourceX(left + index / 4) * 4;
            int alpha = (int)(source[pixel + 3] * opacity);
            if (alpha == 0)
                continue;
            int inverse = 255 - alpha;
            target[index] = (byte)Math.Min(255, (int)(source[pixel] * opacity) + target[index] * inverse / 255);
            target[index + 1] = (byte)Math.Min(255, (int)(source[pixel + 1] * opacity) + target[index + 1] * inverse / 255);
            target[index + 2] = (byte)Math.Min(255, (int)(source[pixel + 2] * opacity) + target[index + 2] * inverse / 255);
            target[index + 3] = (byte)(alpha + target[index + 3] * inverse / 255);
        }
    }
}
