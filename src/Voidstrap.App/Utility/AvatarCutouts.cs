using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidstrap.Integrations;

namespace Voidstrap.Utility;

internal static class AvatarCutouts
{
    private const int MaxPictures = 12;

    private const int VisibleAlpha = 24;

    private const double FrameSize = 420;

    private static readonly TimeSpan LooksFreshFor = TimeSpan.FromMinutes(10);

    private static readonly ConcurrentDictionary<long, (string Url, DateTime FoundUtc)> Urls = new();

    private static readonly Lock Gate = new();

    private static readonly LinkedList<(string Url, BitmapSource Picture)> Pictures = new();

    public static BitmapSource? Find(long userId) => Urls.TryGetValue(userId, out (string Url, DateTime FoundUtc) found) ? FindPicture(found.Url) : null;

    public static async Task PrepareAsync(IReadOnlyList<long> userIds, int pictures, CancellationToken token)
    {
        await FindUrlsAsync(userIds, token).ConfigureAwait(false);
        foreach (long userId in userIds.Take(pictures))
            await LoadAsync(userId, token).ConfigureAwait(false);
    }

    public static async Task<BitmapSource?> LoadAsync(long userId, CancellationToken token)
    {
        await FindUrlsAsync([userId], token).ConfigureAwait(false);
        if (!Urls.TryGetValue(userId, out (string Url, DateTime FoundUtc) found))
            return null;
        if (FindPicture(found.Url) is { } known)
            return known;
        if (await DynamicRenderSystem.LoadWebImageAsync(found.Url, DynamicRenderSystem.FallbackDecodeWidth).ConfigureAwait(false) is not { } whole)
            return null;
        BitmapSource? picture = await Task.Run(() => CutOut(whole), token).ConfigureAwait(false);
        if (picture == null)
            return null;
        lock (Gate)
        {
            if (FindPicture(found.Url) is { } other)
                return other;
            Pictures.AddFirst((found.Url, picture));
            if (Pictures.Count > MaxPictures)
                Pictures.RemoveLast();
        }
        return picture;
    }

    private static async Task FindUrlsAsync(IEnumerable<long> userIds, CancellationToken token)
    {
        DateTime now = DateTime.UtcNow;
        List<long> wanted = userIds.Where(id => id > 0 && !(Urls.TryGetValue(id, out (string Url, DateTime FoundUtc) found) && now - found.FoundUtc < LooksFreshFor)).ToList();
        if (wanted.Count == 0)
            return;
        foreach ((long id, string url) in await RobloxChat.GetAvatarUrlsAsync(wanted, token).ConfigureAwait(false))
            Urls[id] = (url, now);
    }

    private static BitmapSource? FindPicture(string url)
    {
        lock (Gate)
        {
            for (LinkedListNode<(string Url, BitmapSource Picture)>? node = Pictures.First; node != null; node = node.Next)
            {
                if (node.Value.Url != url)
                    continue;
                Pictures.Remove(node);
                Pictures.AddFirst(node);
                return node.Value.Picture;
            }
        }
        return null;
    }

    private static BitmapSource? CutOut(BitmapSource whole)
    {
        BitmapSource source = whole.Format == PixelFormats.Bgra32 ? whole : new FormatConvertedBitmap(whole, PixelFormats.Bgra32, null, 0);
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);
        int left = width;
        int top = height;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (pixels[y * stride + x * 4 + 3] < VisibleAlpha)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        if (right < 0)
            return null;
        int partWidth = right - left + 1;
        int partHeight = bottom - top + 1;
        int partStride = partWidth * 4;
        byte[] part = new byte[partStride * partHeight];
        for (int y = 0; y < partHeight; y++)
            Buffer.BlockCopy(pixels, (top + y) * stride + left * 4, part, y * partStride, partStride);
        double dpi = 96d * Math.Max(width, height) / FrameSize;
        BitmapSource picture = BitmapSource.Create(partWidth, partHeight, dpi, dpi, PixelFormats.Bgra32, null, part, partStride);
        picture.Freeze();
        return picture;
    }
}
