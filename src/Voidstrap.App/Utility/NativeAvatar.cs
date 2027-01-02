using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal abstract class NativeAvatarHandle() : SafeHandle(IntPtr.Zero, true)
{
    public override bool IsInvalid => handle == IntPtr.Zero;
}

internal sealed class AvatarBuildHandle : NativeAvatarHandle
{
    protected override bool ReleaseHandle()
    {
        NativeAvatar.FreeBuild(handle);
        return true;
    }
}

internal sealed class AvatarSceneHandle : NativeAvatarHandle
{
    private long _size;

    public void Adopt(nint scene)
    {
        SetHandle(scene);
        _size = (long)NativeAvatar.SceneSize(scene);
        if (_size > 0)
            GC.AddMemoryPressure(_size);
    }

    protected override bool ReleaseHandle()
    {
        NativeAvatar.FreeScene(handle);
        if (_size > 0)
            GC.RemoveMemoryPressure(_size);
        return true;
    }
}

internal sealed class AvatarBackdropHandle : NativeAvatarHandle
{
    protected override bool ReleaseHandle()
    {
        NativeAvatar.FreeBackdrop(handle);
        return true;
    }
}

internal sealed class AvatarAnimationHandle : NativeAvatarHandle
{
    protected override bool ReleaseHandle()
    {
        NativeAvatar.FreeAnimation(handle);
        return true;
    }
}

internal sealed class AvatarStageHandle : NativeAvatarHandle
{
    protected override bool ReleaseHandle()
    {
        NativeAvatar.FreeStage(handle);
        return true;
    }
}

internal static unsafe partial class NativeAvatar
{
    private const string Library = "voidimage";

    [StructLayout(LayoutKind.Sequential)]
    public struct Host
    {
        public nint Context;
        public delegate* unmanaged[Cdecl]<nint, long, void> Fetch;
        public delegate* unmanaged[Cdecl]<nint, byte*, nuint, void> Log;
        public delegate* unmanaged[Cdecl]<nint, nint, void> Done;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Listener
    {
        public nint Context;
        public delegate* unmanaged[Cdecl]<nint, void> Ready;
        public delegate* unmanaged[Cdecl]<nint, byte*, nuint, void> Failed;
        public delegate* unmanaged[Cdecl]<nint, void> Closed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Frame
    {
        public nint Pixels;
        public int Width;
        public int Height;
        public uint Scene;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NamedFile
    {
        public byte* Name;
        public nuint NameLength;
        public byte* Data;
        public nuint Length;
    }

    [LibraryImport(Library, EntryPoint = "vi_avatar_build")]
    private static partial AvatarBuildHandle CreateBuild(Host host, byte* outfit, nuint outfitLength, byte* content, nuint contentLength);

    [LibraryImport(Library, EntryPoint = "vi_avatar_build_start")]
    public static partial void StartBuild(AvatarBuildHandle build);

    [LibraryImport(Library, EntryPoint = "vi_avatar_build_supply")]
    private static partial void Supply(AvatarBuildHandle build, long id, byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "vi_avatar_build_stop")]
    public static partial void StopBuild(AvatarBuildHandle build);

    [LibraryImport(Library, EntryPoint = "vi_avatar_build_free")]
    public static partial void FreeBuild(nint build);

    [LibraryImport(Library, EntryPoint = "vi_avatar_forget")]
    private static partial void ForgetParts();

    [LibraryImport(Library, EntryPoint = "vi_avatar_scene_from_render")]
    private static partial nint ReadRender(byte* shapes, nuint shapesLength, byte* materials, nuint materialsLength, NamedFile* files, nuint count, float* bounds, float* camera);

    [LibraryImport(Library, EntryPoint = "vi_avatar_scene_size")]
    public static partial ulong SceneSize(nint scene);

    [LibraryImport(Library, EntryPoint = "vi_avatar_scene_free")]
    public static partial void FreeScene(nint scene);

    [LibraryImport(Library, EntryPoint = "vi_avatar_backdrop")]
    public static partial AvatarBackdropHandle CreateBackdrop(byte* pixels, int width, int height);

    [LibraryImport(Library, EntryPoint = "vi_avatar_backdrop_free")]
    public static partial void FreeBackdrop(nint backdrop);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage")]
    public static partial AvatarStageHandle CreateStage(Listener listener, [MarshalAs(UnmanagedType.Bool)] bool everyFrame);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_free")]
    public static partial void FreeStage(nint stage);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_show")]
    public static partial uint Show(AvatarStageHandle stage, AvatarSceneHandle scene, [MarshalAs(UnmanagedType.Bool)] bool aim);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_backdrop")]
    public static partial void SetBackdrop(AvatarStageHandle stage, AvatarBackdropHandle backdrop);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_resize")]
    public static partial void Resize(AvatarStageHandle stage, int width, int height);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_active")]
    public static partial void SetActive(AvatarStageHandle stage, [MarshalAs(UnmanagedType.Bool)] bool active, [MarshalAs(UnmanagedType.Bool)] bool calm);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_hold")]
    public static partial void Hold(AvatarStageHandle stage, [MarshalAs(UnmanagedType.Bool)] bool held);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_turn")]
    public static partial void Turn(AvatarStageHandle stage, double yaw, double pitch);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_shift")]
    public static partial void Shift(AvatarStageHandle stage, double right, double up);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_zoom")]
    public static partial void Zoom(AvatarStageHandle stage, double factor);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_rotate")]
    public static partial void Rotate(AvatarStageHandle stage, [MarshalAs(UnmanagedType.Bool)] bool turning);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_stand")]
    public static partial void Stand(AvatarStageHandle stage, double turned);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_still")]
    public static partial void SetStill(AvatarStageHandle stage, [MarshalAs(UnmanagedType.Bool)] bool still);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_play")]
    public static partial void Play(AvatarStageHandle stage, AvatarAnimationHandle animation, double seconds);

    [LibraryImport(Library, EntryPoint = "vi_avatar_animation")]
    private static partial AvatarAnimationHandle ReadAnimation(byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "vi_avatar_animation_free")]
    public static partial void FreeAnimation(nint animation);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_recenter")]
    public static partial void Recenter(AvatarStageHandle stage);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_take")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TakeFrame(AvatarStageHandle stage, out Frame frame);

    [LibraryImport(Library, EntryPoint = "vi_avatar_stage_give_back")]
    public static partial void GiveFrameBack(AvatarStageHandle stage);

    [LibraryImport(Library, EntryPoint = "vi_avatar_snapshot_write")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteSnapshot(AvatarSceneHandle scene, AvatarBackdropHandle backdrop, int width, int height, byte* path, nuint pathLength);

    [LibraryImport(Library, EntryPoint = "vi_avatar_snapshot_read")]
    private static partial nint OpenSnapshot(byte* path, nuint pathLength, out int width, out int height);

    [LibraryImport(Library, EntryPoint = "vi_avatar_snapshot_pixels")]
    private static partial nint SnapshotPixels(nint snapshot);

    [LibraryImport(Library, EntryPoint = "vi_avatar_snapshot_free")]
    private static partial void FreeSnapshot(nint snapshot);

    public static AvatarBuildHandle CreateBuild(Host host, string outfit, string content)
    {
        byte[] lines = Encoding.UTF8.GetBytes(outfit);
        byte[] folder = Encoding.UTF8.GetBytes(content);
        fixed (byte* linesStart = lines, folderStart = folder)
            return CreateBuild(host, linesStart, (nuint)lines.Length, folderStart, (nuint)folder.Length);
    }

    public static void Supply(AvatarBuildHandle build, long id, byte[]? bytes)
    {
        fixed (byte* data = bytes)
            Supply(build, id, data, (nuint)(bytes?.Length ?? 0));
    }

    public static AvatarAnimationHandle ReadAnimation(byte[] bytes)
    {
        fixed (byte* data = bytes)
            return ReadAnimation(data, (nuint)bytes.Length);
    }

    public static void Forget()
    {
        if (NativeImaging.IsAvailable)
            ForgetParts();
    }

    public static nint ReadRender(byte[] shapes, byte[] materials, IReadOnlyList<(string Name, byte[] Data)> pictures, float[]? bounds, float[]? camera)
    {
        List<GCHandle> pins = [];
        byte* Pin(byte[] bytes)
        {
            GCHandle pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            pins.Add(pin);
            return (byte*)pin.AddrOfPinnedObject();
        }
        try
        {
            NamedFile[] files = new NamedFile[pictures.Count];
            for (int i = 0; i < files.Length; i++)
            {
                byte[] name = Encoding.UTF8.GetBytes(pictures[i].Name);
                files[i] = new NamedFile { Name = Pin(name), NameLength = (nuint)name.Length, Data = Pin(pictures[i].Data), Length = (nuint)pictures[i].Data.Length };
            }
            fixed (byte* shapesStart = shapes, materialsStart = materials)
            fixed (NamedFile* filesStart = files)
            fixed (float* boundsStart = bounds, cameraStart = camera)
                return ReadRender(shapesStart, (nuint)shapes.Length, materialsStart, (nuint)materials.Length, filesStart, (nuint)files.Length, boundsStart, cameraStart);
        }
        finally
        {
            foreach (GCHandle pin in pins)
                pin.Free();
        }
    }

    public static bool WriteSnapshot(AvatarSceneHandle scene, AvatarBackdropHandle backdrop, int width, int height, string path)
    {
        byte[] name = Encoding.UTF8.GetBytes(path);
        fixed (byte* start = name)
            return WriteSnapshot(scene, backdrop, width, height, start, (nuint)name.Length);
    }

    public static T? ReadSnapshot<T>(string path, Func<nint, int, int, T> use)
        where T : class
    {
        byte[] name = Encoding.UTF8.GetBytes(path);
        nint snapshot;
        int width;
        int height;
        fixed (byte* start = name)
            snapshot = OpenSnapshot(start, (nuint)name.Length, out width, out height);
        if (snapshot == 0)
            return null;
        try
        {
            return use(SnapshotPixels(snapshot), width, height);
        }
        finally
        {
            FreeSnapshot(snapshot);
        }
    }

    public static string ReadText(byte* text, nuint length) => Encoding.UTF8.GetString(text, (int)length);
}
