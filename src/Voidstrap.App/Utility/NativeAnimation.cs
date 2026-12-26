using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal sealed unsafe partial class NativeAnimation : IDisposable
{
    private const string Library = "voidimage";

    [LibraryImport(Library, EntryPoint = "vi_animation_open")]
    private static partial int Open(byte* data, nuint length, uint maxWidth, uint maxHeight, out uint width, out uint height, out IntPtr animation);

    [LibraryImport(Library, EntryPoint = "vi_animation_next")]
    private static partial int Next(IntPtr animation, byte* pixels, nuint length, out uint delay, out uint index);

    [LibraryImport(Library, EntryPoint = "vi_animation_close")]
    private static partial void Close(IntPtr animation);

    private IntPtr _handle;

    private NativeAnimation(IntPtr handle, int width, int height)
    {
        _handle = handle;
        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    public static NativeAnimation? TryOpen(byte[] bytes, int maxWidth, int maxHeight)
    {
        if (!NativeImaging.IsAvailable)
            return null;
        fixed (byte* data = bytes)
            return Open(data, (nuint)bytes.Length, (uint)maxWidth, (uint)maxHeight, out uint width, out uint height, out IntPtr handle) == 0
                ? new NativeAnimation(handle, (int)width, (int)height)
                : null;
    }

    public bool TryReadFrame(byte[] pixels, out int delayMs, out int index)
    {
        fixed (byte* output = pixels)
        {
            int status = Next(_handle, output, (nuint)pixels.Length, out uint delay, out uint frame);
            delayMs = (int)Math.Min(delay, 10000);
            index = (int)frame;
            return status == 0;
        }
    }

    public void Dispose()
    {
        IntPtr handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
            Close(handle);
    }
}
