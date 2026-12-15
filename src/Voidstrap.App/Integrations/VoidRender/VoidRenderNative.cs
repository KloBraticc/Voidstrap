using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.VoidRender;

internal static partial class VoidRenderNative
{
    private const string Library = "voidrender";

    [LibraryImport(Library, EntryPoint = "vr_open", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint Open(string path);

    [LibraryImport(Library, EntryPoint = "vr_close")]
    internal static partial void Close(nint scene);

    [LibraryImport(Library, EntryPoint = "vr_step")]
    internal static partial void Step(nint scene, double dt);

    [LibraryImport(Library, EntryPoint = "vr_render")]
    internal static partial int Render(nint scene, nint bgra, int width, int height, int strideBytes);

    [LibraryImport(Library, EntryPoint = "vr_load_avatar_obj", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int LoadAvatarObj(nint scene, string objPath, string pngPath);

    [LibraryImport(Library, EntryPoint = "vr_pointer")]
    internal static partial int Pointer(nint scene, int kind, float x, float y, int width, int height);

    [LibraryImport(Library, EntryPoint = "vr_last_error")]
    private static partial nint LastErrorPointer();

    internal static string LastError()
    {
        try
        {
            nint pointer = LastErrorPointer();
            return pointer == 0 ? "" : Marshal.PtrToStringUTF8(pointer) ?? "";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return ex.Message;
        }
    }
}
