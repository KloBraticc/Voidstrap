using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal static partial class NativeImaging
{
    private const string Library = "voidimage";

    private const int StateUnknown = 0;
    private const int StateReady = 1;
    private const int StateMissing = 2;

    private const int StatusOk = 0;
    private const int StatusUnsupported = 2;
    private const int StatusEnd = 5;

    private const int FilterBicubic = 0;

    private static int _state;

    [LibraryImport(Library, EntryPoint = "vi_version")]
    private static partial uint Version();

    [LibraryImport(Library, EntryPoint = "vi_decode_open")]
    private static unsafe partial int DecodeOpen(
        byte* data,
        nuint length,
        uint maxWidth,
        ulong maxBytes,
        out uint width,
        out uint height,
        out IntPtr picture
    );

    [LibraryImport(Library, EntryPoint = "vi_decode_read")]
    private static unsafe partial int DecodeRead(IntPtr picture, byte* pixels, nuint length);

    [LibraryImport(Library, EntryPoint = "vi_decode_close")]
    private static partial void DecodeClose(IntPtr picture);

    [LibraryImport(Library, EntryPoint = "vi_resize_bgra")]
    private static unsafe partial int ResizeBgra(
        byte* pixels,
        nuint length,
        uint width,
        uint height,
        uint newWidth,
        uint newHeight,
        uint filter,
        byte* result,
        nuint resultLength
    );

    [LibraryImport(Library, EntryPoint = "vi_encode_bgra")]
    private static unsafe partial int EncodeBgra(
        byte* pixels,
        nuint length,
        uint width,
        uint height,
        uint format,
        uint level,
        out IntPtr result,
        out nuint resultLength
    );

    [LibraryImport(Library, EntryPoint = "vi_identify")]
    private static unsafe partial int Identify(byte* data, nuint length, out uint width, out uint height);

    [LibraryImport(Library, EntryPoint = "vi_animation_open")]
    internal static unsafe partial int AnimationOpen(
        byte* data,
        nuint length,
        uint maxWidth,
        uint maxHeight,
        ulong maxBytes,
        uint filter,
        uint repeat,
        out uint width,
        out uint height,
        out IntPtr animation
    );

    [LibraryImport(Library, EntryPoint = "vi_animation_next")]
    internal static unsafe partial int AnimationNext(IntPtr animation, byte* pixels, nuint length, out uint delay, out uint index);

    [LibraryImport(Library, EntryPoint = "vi_animation_close")]
    internal static partial void AnimationClose(IntPtr animation);

    [LibraryImport(Library, EntryPoint = "vi_encode_gif_frames")]
    private static unsafe partial int EncodeGifFrames(
        byte* pixels,
        nuint length,
        uint width,
        uint height,
        uint count,
        uint delayMs,
        out IntPtr result,
        out nuint resultLength
    );

    [LibraryImport(Library, EntryPoint = "vi_texture_decode")]
    private static unsafe partial int TextureDecode(byte* data, nuint length, uint format, uint width, uint height, byte* pixels, nuint pixelsLength);

    [LibraryImport(Library, EntryPoint = "vi_free")]
    private static partial void Free(IntPtr pixels, nuint length);

    private const uint RequiredVersion = 9;

    public static bool IsAvailable
    {
        get
        {
            int state = Volatile.Read(ref _state);
            if (state != StateUnknown)
                return state == StateReady;
            int resolved;
            string reason = "";
            try
            {
                uint version = Version();
                resolved = version >= RequiredVersion ? StateReady : StateMissing;
                reason = "version " + version + " is older than " + RequiredVersion;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                resolved = StateMissing;
                reason = ex.GetType().Name;
            }
            Interlocked.CompareExchange(ref _state, resolved, StateUnknown);
            if (resolved == StateMissing)
                App.Logger?.WriteWarning("NativeImaging", "Native image library is not usable (" + reason + "), using the managed decoder");
            return resolved == StateReady;
        }
    }

    public static unsafe bool TryDecodeBgra(byte[] bytes, int maxWidth, long maxBytes, out int width, out int height, out byte[] pixels)
    {
        width = 0;
        height = 0;
        pixels = Array.Empty<byte>();
        if (bytes == null || bytes.Length == 0 || maxBytes <= 0 || !IsAvailable)
            return false;
        IntPtr picture = IntPtr.Zero;
        try
        {
            fixed (byte* data = bytes)
            {
                int status = DecodeOpen(
                    data,
                    (nuint)bytes.Length,
                    (uint)Math.Max(0, maxWidth),
                    (ulong)maxBytes,
                    out uint decodedWidth,
                    out uint decodedHeight,
                    out picture
                );
                if (status != StatusOk || picture == IntPtr.Zero)
                    return false;
                ulong expected = (ulong)decodedWidth * decodedHeight * 4;
                if (
                    decodedWidth == 0
                    || decodedHeight == 0
                    || decodedWidth > int.MaxValue
                    || decodedHeight > int.MaxValue
                    || expected > (ulong)maxBytes
                    || expected > int.MaxValue
                )
                    return false;
                byte[] managed = GC.AllocateUninitializedArray<byte>((int)expected);
                fixed (byte* output = managed)
                    status = DecodeRead(picture, output, (nuint)managed.Length);
                if (status != StatusOk)
                    return false;
                width = (int)decodedWidth;
                height = (int)decodedHeight;
                pixels = managed;
                return true;
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("NativeImaging", "Native decode failed: " + ex.Message);
            return false;
        }
        finally
        {
            if (picture != IntPtr.Zero)
                DecodeClose(picture);
        }
    }

    public static unsafe bool TryDecodeBlocks(ReadOnlySpan<byte> bytes, BlockFormat format, int width, int height, out byte[] pixels)
    {
        const string LOG_IDENT = "NativeImaging::TryDecodeBlocks";
        pixels = [];
        long expected = (long)width * height * 4;
        if (bytes.IsEmpty || width <= 0 || height <= 0 || expected > Array.MaxLength || !IsAvailable)
            return false;
        byte[] decoded = GC.AllocateUninitializedArray<byte>((int)expected);
        int status;
        fixed (byte* data = bytes)
        fixed (byte* output = decoded)
            status = TextureDecode(data, (nuint)bytes.Length, (uint)format, (uint)width, (uint)height, output, (nuint)decoded.Length);
        if (status != StatusOk)
        {
            App.Logger?.WriteWarning(LOG_IDENT, $"A {format} texture could not be decoded, status {status}");
            return false;
        }
        pixels = decoded;
        return true;
    }

    public static unsafe bool TryResizeBgra(
        byte[] pixels,
        int width,
        int height,
        int newWidth,
        int newHeight,
        int filter,
        out byte[] result
    )
    {
        result = Array.Empty<byte>();
        if (
            pixels == null
            || width <= 0
            || height <= 0
            || newWidth <= 0
            || newHeight <= 0
            || pixels.LongLength != (long)width * height * 4
            || !IsAvailable
        )
            return false;
        long expected = (long)newWidth * newHeight * 4;
        if (expected > int.MaxValue)
            return false;
        try
        {
            byte[] resized = GC.AllocateUninitializedArray<byte>((int)expected);
            fixed (byte* data = pixels)
            fixed (byte* output = resized)
            {
                int status = ResizeBgra(
                    data,
                    (nuint)pixels.Length,
                    (uint)width,
                    (uint)height,
                    (uint)newWidth,
                    (uint)newHeight,
                    (uint)filter,
                    output,
                    (nuint)resized.Length
                );
                if (status != StatusOk)
                    return false;
            }
            result = resized;
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("NativeImaging", "Native resize failed: " + ex.Message);
            return false;
        }
    }

    public static unsafe bool TryEncodeBgra(byte[] pixels, int width, int height, int format, int level, out byte[] encoded)
    {
        encoded = Array.Empty<byte>();
        if (pixels == null || width <= 0 || height <= 0 || pixels.LongLength != (long)width * height * 4 || !IsAvailable)
            return false;
        IntPtr native = IntPtr.Zero;
        nuint length = 0;
        try
        {
            int status;
            fixed (byte* data = pixels)
                status = EncodeBgra(
                    data,
                    (nuint)pixels.Length,
                    (uint)width,
                    (uint)height,
                    (uint)format,
                    (uint)level,
                    out native,
                    out length
                );
            if (status != 0 || native == IntPtr.Zero || length == 0 || length > int.MaxValue)
                return false;
            encoded = GC.AllocateUninitializedArray<byte>((int)length);
            Marshal.Copy(native, encoded, 0, encoded.Length);
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("NativeImaging", "Native encode failed: " + ex.Message);
            encoded = Array.Empty<byte>();
            return false;
        }
        finally
        {
            if (native != IntPtr.Zero)
                Free(native, length);
        }
    }

    public static unsafe bool TryIdentify(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes == null || bytes.Length == 0 || !IsAvailable)
            return false;
        try
        {
            int status;
            uint identifiedWidth;
            uint identifiedHeight;
            fixed (byte* data = bytes)
                status = Identify(data, (nuint)bytes.Length, out identifiedWidth, out identifiedHeight);
            if (
                status != 0
                || identifiedWidth == 0
                || identifiedHeight == 0
                || identifiedWidth > int.MaxValue
                || identifiedHeight > int.MaxValue
            )
                return false;
            width = (int)identifiedWidth;
            height = (int)identifiedHeight;
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("NativeImaging", "Native identify failed: " + ex.Message);
            return false;
        }
    }

    public static unsafe bool TryDecodeAnimationBgra(
        byte[] bytes,
        int maxWidth,
        int maxHeight,
        int maxFrames,
        long maxBytes,
        out int width,
        out int height,
        out byte[][] frames,
        out int[] delays
    )
    {
        width = 0;
        height = 0;
        frames = Array.Empty<byte[]>();
        delays = Array.Empty<int>();
        if (bytes == null || bytes.Length == 0 || maxBytes <= 0 || maxFrames <= 0 || !IsAvailable)
            return false;
        IntPtr animation = IntPtr.Zero;
        try
        {
            List<byte[]> decodedFrames = [];
            List<int> decodedDelays = [];
            int status;
            uint decodedWidth;
            uint decodedHeight;
            fixed (byte* data = bytes)
                status = AnimationOpen(
                    data,
                    (nuint)bytes.Length,
                    (uint)Math.Max(0, maxWidth),
                    (uint)Math.Max(0, maxHeight),
                    (ulong)maxBytes,
                    FilterBicubic,
                    0,
                    out decodedWidth,
                    out decodedHeight,
                    out animation
                );
            if (status == StatusOk)
            {
                long frameBytes = (long)decodedWidth * decodedHeight * 4;
                long budget = Math.Clamp(maxBytes / frameBytes, 1, maxFrames);
                while (status == StatusOk && decodedFrames.Count < budget)
                {
                    byte[] frame = GC.AllocateUninitializedArray<byte>(checked((int)frameBytes));
                    uint delay;
                    fixed (byte* output = frame)
                        status = AnimationNext(animation, output, (nuint)frame.Length, out delay, out _);
                    if (status != StatusOk)
                        break;
                    decodedFrames.Add(frame);
                    decodedDelays.Add(unchecked((int)delay));
                }
                if (status is not (StatusOk or StatusEnd))
                    return false;
            }
            else if (status != StatusUnsupported)
            {
                return false;
            }
            if (decodedFrames.Count == 0)
            {
                if (!TryDecodeStill(bytes, maxWidth, maxHeight, maxBytes, out width, out height, out byte[] still))
                    return false;
                frames = [still];
                delays = [0];
                return true;
            }
            width = (int)decodedWidth;
            height = (int)decodedHeight;
            frames = [.. decodedFrames];
            delays = [.. decodedDelays];
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("NativeImaging", "Native animation decode failed: " + ex.Message);
            return false;
        }
        finally
        {
            if (animation != IntPtr.Zero)
                AnimationClose(animation);
        }
    }

    private static bool TryDecodeStill(
        byte[] bytes,
        int maxWidth,
        int maxHeight,
        long maxBytes,
        out int width,
        out int height,
        out byte[] pixels
    )
    {
        if (!TryDecodeBgra(bytes, 0, maxBytes, out width, out height, out pixels))
            return false;
        double scale = Math.Min(
            maxWidth > 0 ? (double)maxWidth / width : double.MaxValue,
            maxHeight > 0 ? (double)maxHeight / height : double.MaxValue
        );
        if (scale >= 1)
            return true;
        int newWidth = (int)Math.Max(1, Math.Round(width * scale, MidpointRounding.AwayFromZero));
        int newHeight = (int)Math.Max(1, Math.Round(height * scale, MidpointRounding.AwayFromZero));
        if (!TryResizeBgra(pixels, width, height, newWidth, newHeight, FilterBicubic, out pixels))
            return false;
        width = newWidth;
        height = newHeight;
        return true;
    }

    public static unsafe bool TryEncodeGifFrames(byte[] pixels, int width, int height, int count, int delayMs, out byte[] encoded)
    {
        encoded = Array.Empty<byte>();
        if (
            pixels == null
            || width <= 0
            || height <= 0
            || count <= 0
            || pixels.LongLength != (long)width * height * 4 * count
            || !IsAvailable
        )
            return false;
        IntPtr native = IntPtr.Zero;
        nuint length = 0;
        try
        {
            int status;
            fixed (byte* data = pixels)
                status = EncodeGifFrames(
                    data,
                    (nuint)pixels.Length,
                    (uint)width,
                    (uint)height,
                    (uint)count,
                    (uint)Math.Max(0, delayMs),
                    out native,
                    out length
                );
            if (status != 0 || native == IntPtr.Zero || length == 0 || length > int.MaxValue)
                return false;
            encoded = GC.AllocateUninitializedArray<byte>((int)length);
            Marshal.Copy(native, encoded, 0, encoded.Length);
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("NativeImaging", "Native GIF encode failed: " + ex.Message);
            encoded = Array.Empty<byte>();
            return false;
        }
        finally
        {
            if (native != IntPtr.Zero)
                Free(native, length);
        }
    }
}
