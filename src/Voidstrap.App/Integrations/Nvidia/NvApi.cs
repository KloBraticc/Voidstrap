using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Nvidia;

internal enum NvStatus
{
    Ok = 0,
    Error = -1,
    LibraryNotFound = -2,
    NoImplementation = -3,
    EndEnumeration = -7,
    InvalidUserPrivilege = -137,
    SettingNotFound = -160,
    ProfileNotFound = -163,
    ExecutableNotFound = -166,
}

internal static unsafe partial class NvApi
{
    internal const int StringLength = 2048;

    internal const int BinaryLength = 4096;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Setting
    {
        public uint Version;
        public fixed char Name[StringLength];
        public uint Id;
        public uint Type;
        public uint Location;
        public uint IsCurrentPredefined;
        public uint IsPredefinedValid;
        public fixed byte Predefined[BinaryLength + 4];
        public fixed byte Current[BinaryLength + 4];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Profile
    {
        public uint Version;
        public fixed char Name[StringLength];
        public uint GpuSupport;
        public uint IsPredefined;
        public uint ApplicationCount;
        public uint SettingCount;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Application
    {
        public uint Version;
        public uint IsPredefined;
        public fixed char Name[StringLength];
        public fixed char FriendlyName[StringLength];
        public fixed char Launcher[StringLength];
    }

    private static readonly Lazy<NvStatus> Initialized = new(Initialize);

    internal static NvStatus Status => Initialized.Value;

    [LibraryImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial void* QueryInterface(uint id);

    internal static uint VersionOf<T>() where T : unmanaged => (uint)sizeof(T) | (1u << 16);

    private static NvStatus Initialize()
    {
        if (!OperatingSystem.IsWindows())
            return NvStatus.LibraryNotFound;
        try
        {
            var initialize = (delegate* unmanaged[Cdecl]<NvStatus>)QueryInterface(0x0150E828);
            return initialize == null ? NvStatus.NoImplementation : initialize();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return NvStatus.LibraryNotFound;
        }
    }

    internal static NvStatus CreateSession(out nint session)
    {
        session = 0;
        var call = (delegate* unmanaged[Cdecl]<nint*, NvStatus>)QueryInterface(0x0694D52E);
        fixed (nint* handle = &session)
            return call == null ? NvStatus.NoImplementation : call(handle);
    }

    internal static NvStatus DestroySession(nint session) => CallSession(0xDAD9CFF8, session);

    internal static NvStatus LoadSettings(nint session) => CallSession(0x375DBD6B, session);

    internal static NvStatus SaveSettings(nint session) => CallSession(0xFCBC7E14, session);

    internal static NvStatus RestoreProfile(nint session, nint profile)
    {
        var call = (delegate* unmanaged[Cdecl]<nint, nint, NvStatus>)QueryInterface(0xFA5F6134);
        return call == null ? NvStatus.NoImplementation : call(session, profile);
    }

    internal static NvStatus RestoreSetting(nint session, nint profile, uint id)
    {
        NvStatus status = CallSetting(0x53F0381E, 0, session, profile, id);
        return status == NvStatus.SettingNotFound ? CallSetting(0xD20D29DF, 0xE4A26362, session, profile, id) : status;
    }

    internal static NvStatus FindProfile(nint session, string name, out nint profile)
    {
        profile = 0;
        var call = (delegate* unmanaged[Cdecl]<nint, char*, nint*, NvStatus>)QueryInterface(0x7E4A9A0B);
        char* text = stackalloc char[StringLength];
        CopyText(name, text);
        fixed (nint* handle = &profile)
            return call == null ? NvStatus.NoImplementation : call(session, text, handle);
    }

    internal static NvStatus FindApplication(nint session, string executable, out nint profile)
    {
        profile = 0;
        var call = (delegate* unmanaged[Cdecl]<nint, char*, nint*, Application*, NvStatus>)QueryInterface(0xEEE566B2);
        char* text = stackalloc char[StringLength];
        CopyText(executable, text);
        Application application = default;
        application.Version = VersionOf<Application>();
        fixed (nint* handle = &profile)
            return call == null ? NvStatus.NoImplementation : call(session, text, handle, &application);
    }

    internal static NvStatus CreateProfile(nint session, string name, out nint profile)
    {
        profile = 0;
        var call = (delegate* unmanaged[Cdecl]<nint, Profile*, nint*, NvStatus>)QueryInterface(0xCC176068);
        Profile info = default;
        info.Version = VersionOf<Profile>();
        CopyText(name, info.Name);
        fixed (nint* handle = &profile)
            return call == null ? NvStatus.NoImplementation : call(session, &info, handle);
    }

    internal static NvStatus CreateApplication(nint session, nint profile, string executable)
    {
        var call = (delegate* unmanaged[Cdecl]<nint, nint, Application*, NvStatus>)QueryInterface(0x4347A9DE);
        Application application = default;
        application.Version = VersionOf<Application>();
        CopyText(executable, application.Name);
        CopyText(executable, application.FriendlyName);
        return call == null ? NvStatus.NoImplementation : call(session, profile, &application);
    }

    internal static NvStatus GetProfileName(nint session, nint profile, out string name)
    {
        name = "";
        var call = (delegate* unmanaged[Cdecl]<nint, nint, Profile*, NvStatus>)QueryInterface(0x61CD6FD6);
        Profile info = default;
        info.Version = VersionOf<Profile>();
        NvStatus status = call == null ? NvStatus.NoImplementation : call(session, profile, &info);
        if (status == NvStatus.Ok)
            name = new string(info.Name);
        return status;
    }

    internal static NvStatus SetSetting(nint session, nint profile, Setting* setting)
    {
        var current = (delegate* unmanaged[Cdecl]<nint, nint, Setting*, uint, uint, NvStatus>)QueryInterface(0x8A2CF5F5);
        if (current != null)
            return current(session, profile, setting, 0, 0);
        var legacy = (delegate* unmanaged[Cdecl]<nint, nint, Setting*, NvStatus>)QueryInterface(0x577DD202);
        return legacy == null ? NvStatus.NoImplementation : legacy(session, profile, setting);
    }

    internal static NvStatus EnumSettings(nint session, nint profile, uint start, ref uint count, Setting* settings)
    {
        void* address = Query(0xCFD6983E, 0xAE3039DA);
        var call = (delegate* unmanaged[Cdecl]<nint, nint, uint, uint*, Setting*, NvStatus>)address;
        fixed (uint* total = &count)
            return call == null ? NvStatus.NoImplementation : call(session, profile, start, total, settings);
    }

    private static void* Query(uint id, uint fallback)
    {
        void* address = QueryInterface(id);
        return address == null && fallback != 0 ? QueryInterface(fallback) : address;
    }

    private static NvStatus CallSession(uint id, nint session)
    {
        var call = (delegate* unmanaged[Cdecl]<nint, NvStatus>)QueryInterface(id);
        return call == null ? NvStatus.NoImplementation : call(session);
    }

    private static NvStatus CallSetting(uint id, uint fallback, nint session, nint profile, uint setting)
    {
        var call = (delegate* unmanaged[Cdecl]<nint, nint, uint, NvStatus>)Query(id, fallback);
        return call == null ? NvStatus.SettingNotFound : call(session, profile, setting);
    }

    private static void CopyText(string text, char* target)
    {
        Span<char> destination = new(target, StringLength);
        destination.Clear();
        text.AsSpan(0, Math.Min(text.Length, StringLength - 1)).CopyTo(destination);
    }
}
