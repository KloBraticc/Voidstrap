#if CROSSPLAT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ProGPU.Backend;

namespace Voidstrap.UI;

// The renderer can only free an image while the window that showed it still exists. Images are usually collected after
// their window closed, so every closed window left its images in video memory until Voidstrap exited. They also kept a
// lost GPU device and all of its memory alive.
internal static class LinuxWindowImages
{
    private const int FirstPrune = 128;

    private delegate bool TextureLookup(ImageSource image, out GpuTexture? texture);

    private static readonly TextureLookup? FindTexture = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost)
        .Assembly.GetType("System.Windows.Media.ProGPU.Composition.Mil.WpfBitmapSourceImageAdapter", false)
        ?.GetMethod("TryGetGpuTexture", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
        ?.CreateDelegate<TextureLookup>();

    private static readonly ConditionalWeakTable<WgpuContext, WindowImages> Windows = new();

    private static readonly ConditionalWeakTable<GpuTexture, object> Known = new();

    internal static void Track(WgpuContext context, object? image)
    {
        if (
            image is not ImageSource source
            || FindTexture?.Invoke(source, out GpuTexture? texture) is not true
            || texture is null
            || !ReferenceEquals(texture.Context, context)
            || !Known.TryAdd(texture, Known)
        )
            return;
        WindowImages images = Windows.GetOrCreateValue(context);
        lock (images)
        {
            if (images.Textures.Count >= images.PruneAt)
            {
                images.Textures.RemoveAll(static entry => !entry.TryGetTarget(out GpuTexture? known) || known.IsDisposed);
                images.PruneAt = Math.Max(FirstPrune, images.Textures.Count * 2);
            }
            // An image that is about to be collected still has to be found here, its own clean up would come too late
            images.Textures.Add(new WeakReference<GpuTexture>(texture, trackResurrection: true));
        }
    }

    internal static void Release(WgpuContext context)
    {
        if (!Windows.TryGetValue(context, out WindowImages? images))
            return;
        lock (images)
        {
            foreach (WeakReference<GpuTexture> entry in images.Textures)
            {
                if (entry.TryGetTarget(out GpuTexture? texture))
                    texture.Dispose();
            }
            images.Textures.Clear();
        }
    }

    private sealed class WindowImages
    {
        internal readonly List<WeakReference<GpuTexture>> Textures = [];

        internal int PruneAt = FirstPrune;
    }
}
#endif
