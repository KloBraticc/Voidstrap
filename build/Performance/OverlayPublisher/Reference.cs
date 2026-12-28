using System;
using System.Collections.Generic;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Performance;

internal static class Reference
{
    public static byte[] Compose(List<TestWindow> windows, RobloxWindowRect game, int width, int height, out List<nint> drawn)
    {
        byte[] pixels = new byte[width * height * 4];
        double scaleX = (double)width / game.Width;
        double scaleY = (double)height / game.Height;
        drawn = [];
        foreach (TestWindow window in windows)
        {
            if (!window.Mapped || window.Opacity <= 0)
                continue;
            if (Composite(pixels, width, height, window, window.Left - game.Left, window.Top - game.Top, scaleX, scaleY))
                drawn.Add(window.Handle);
        }
        return pixels;
    }

    private static bool Composite(byte[] pixels, int width, int height, TestWindow window, int left, int top, double scaleX, double scaleY)
    {
        byte[] capture = window.Pixels;
        double opacity = window.Opacity;
        int destinationLeft = (int)Math.Round(left * scaleX);
        int destinationTop = (int)Math.Round(top * scaleY);
        int destinationWidth = Math.Max(1, (int)Math.Round(window.Width * scaleX));
        int destinationHeight = Math.Max(1, (int)Math.Round(window.Height * scaleY));
        bool drawn = false;
        for (int y = Math.Max(0, -destinationTop); y < destinationHeight; y++)
        {
            int targetY = destinationTop + y;
            if (targetY >= height)
                break;
            int sourceY = Math.Min(window.Height - 1, (int)(y / scaleY));
            for (int x = Math.Max(0, -destinationLeft); x < destinationWidth; x++)
            {
                int targetX = destinationLeft + x;
                if (targetX >= width)
                    break;
                int sourceX = Math.Min(window.Width - 1, (int)(x / scaleX));
                int source = (sourceY * window.Width + sourceX) * 4;
                int alpha = (int)(capture[source + 3] * opacity);
                if (alpha == 0)
                    continue;
                int target = (targetY * width + targetX) * 4;
                int inverse = 255 - alpha;
                pixels[target] = (byte)Math.Min(255, (int)(capture[source] * opacity) + pixels[target] * inverse / 255);
                pixels[target + 1] = (byte)Math.Min(255, (int)(capture[source + 1] * opacity) + pixels[target + 1] * inverse / 255);
                pixels[target + 2] = (byte)Math.Min(255, (int)(capture[source + 2] * opacity) + pixels[target + 2] * inverse / 255);
                pixels[target + 3] = (byte)(alpha + pixels[target + 3] * inverse / 255);
                drawn = true;
            }
        }
        return drawn;
    }
}
