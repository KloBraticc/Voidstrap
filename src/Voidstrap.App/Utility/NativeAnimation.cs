namespace Voidstrap.Utility;

internal sealed unsafe class NativeAnimation : IDisposable
{
    private const uint FilterBilinear = 2;
    private const uint Repeat = 1;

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
            return NativeImaging.AnimationOpen(
                data,
                (nuint)bytes.Length,
                (uint)maxWidth,
                (uint)maxHeight,
                ulong.MaxValue,
                FilterBilinear,
                Repeat,
                out uint width,
                out uint height,
                out IntPtr handle
            ) == 0
                ? new NativeAnimation(handle, (int)width, (int)height)
                : null;
    }

    public bool TryReadFrame(byte[] pixels, out int delayMs, out int index)
    {
        fixed (byte* output = pixels)
        {
            int status = NativeImaging.AnimationNext(_handle, output, (nuint)pixels.Length, out uint delay, out uint frame);
            delayMs = (int)Math.Min(delay, 10000);
            index = (int)frame;
            return status == 0;
        }
    }

    public void Dispose()
    {
        IntPtr handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
            NativeImaging.AnimationClose(handle);
    }
}
