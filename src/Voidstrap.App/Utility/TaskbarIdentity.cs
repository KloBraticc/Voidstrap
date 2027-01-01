using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Voidstrap.Utility;

internal static partial class TaskbarIdentity
{
    private const uint RelaunchCommandKey = 2;

    private const uint RelaunchIconKey = 3;

    private const uint RelaunchNameKey = 4;

    private const uint AppIdKey = 5;

    private const ushort VarTypeEmpty = 0;

    private const ushort VarTypeString = 31;

    private static readonly Guid PropertyStoreInterface = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    private static readonly StrategyBasedComWrappers Wrappers = new();

    public static void Apply(IntPtr handle)
    {
        if (!Paths.StartedByLauncher || handle == IntPtr.Zero)
            return;
        string launcher = Paths.Process;
        Write(handle, "\"" + launcher + "\"", App.ProjectName, launcher + ",0", Shortcut.AppUserModelId);
    }

    public static void Clear(IntPtr handle)
    {
        if (Paths.StartedByLauncher && handle != IntPtr.Zero)
            Write(handle, null, null, null, null);
    }

    private static void Write(IntPtr handle, string? command, string? name, string? icon, string? appId)
    {
        const string LOG_IDENT = "TaskbarIdentity::Write";
        int result = SHGetPropertyStoreForWindow(handle, PropertyStoreInterface, out IntPtr pointer);
        if (result < 0 || pointer == IntPtr.Zero)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The window property store could not be opened, error 0x" + result.ToString("X8"));
            return;
        }
        IPropertyStore? store = null;
        try
        {
            store = (IPropertyStore)Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
            int failure = Math.Min(0, Set(store, RelaunchCommandKey, command));
            failure = Math.Min(failure, Set(store, RelaunchNameKey, name));
            failure = Math.Min(failure, Set(store, RelaunchIconKey, icon));
            failure = Math.Min(failure, Set(store, AppIdKey, appId));
            failure = Math.Min(failure, store.Commit());
            if (failure < 0)
                App.Logger.WriteWarning(LOG_IDENT, "The taskbar identity could not be written, error 0x" + failure.ToString("X8"));
        }
        catch (InvalidCastException ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            Marshal.Release(pointer);
            ((object?)store as ComObject)?.FinalRelease();
        }
    }

    private static int Set(IPropertyStore store, uint id, string? value)
    {
        PropertyKey key = new() { FormatId = Shortcut.AppUserModelFormat, PropertyId = id };
        PropVariant variant = new() { VarType = value == null ? VarTypeEmpty : VarTypeString, Pointer = value == null ? IntPtr.Zero : Marshal.StringToCoTaskMemUni(value) };
        try
        {
            return store.SetValue(key, variant);
        }
        finally
        {
            if (variant.Pointer != IntPtr.Zero)
                Marshal.FreeCoTaskMem(variant.Pointer);
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetPropertyStoreForWindow(IntPtr handle, in Guid riid, out IntPtr store);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid FormatId;

        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)]
        public ushort VarType;

        [FieldOffset(8)]
        public IntPtr Pointer;
    }

    [GeneratedComInterface]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    internal partial interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(in PropertyKey key, out PropVariant value);

        [PreserveSig]
        int SetValue(in PropertyKey key, in PropVariant value);

        [PreserveSig]
        int Commit();
    }
}
