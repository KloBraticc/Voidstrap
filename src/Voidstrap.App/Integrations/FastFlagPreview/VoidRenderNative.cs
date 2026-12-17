using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FastFlagPreview
{
    internal static partial class VoidRenderNative
    {
        private const string Library = "voidrender";

        public const int TimePlace = 0;
        public const int TimeCycle = 2;

        [LibraryImport(Library, EntryPoint = "vr_open", StringMarshalling = StringMarshalling.Utf8)]
        public static partial IntPtr Open(string path);

        [LibraryImport(Library, EntryPoint = "vr_close")]
        public static partial void Close(IntPtr scene);

        [LibraryImport(Library, EntryPoint = "vr_render")]
        public static unsafe partial int Render(IntPtr scene, uint* bgra, int width, int height, int stride);

        [LibraryImport(Library, EntryPoint = "vr_set_camera")]
        public static partial int SetCamera(IntPtr scene, float eyeX, float eyeY, float eyeZ, float targetX, float targetY, float targetZ, float fieldOfView);

        [LibraryImport(Library, EntryPoint = "vr_set_time_of_day")]
        public static partial int SetTimeOfDay(IntPtr scene, float hour);

        [LibraryImport(Library, EntryPoint = "vr_set_time_mode")]
        public static partial int SetTimeMode(IntPtr scene, int mode, float speed);

        [LibraryImport(Library, EntryPoint = "vr_set_option", StringMarshalling = StringMarshalling.Utf8)]
        public static partial int SetOption(IntPtr scene, string name, double value);

        [LibraryImport(Library, EntryPoint = "vr_last_error")]
        private static partial IntPtr LastErrorPointer();

        public static string LastError() => Marshal.PtrToStringUTF8(LastErrorPointer()) ?? "";
    }
}
