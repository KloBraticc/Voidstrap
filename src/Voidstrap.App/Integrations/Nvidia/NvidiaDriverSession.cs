using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Nvidia;

internal sealed record NvidiaSetting(NvidiaValue Value, bool IsPredefined);

internal sealed class NvidiaDriverException(string action, NvStatus status) : Exception(action + ": " + status);

internal sealed unsafe class NvidiaDriverSession : IDisposable
{
    private const string FallbackProfile = "Voidstrap";

    private const int ReadChunk = 64;

    private static readonly string[] Executables = [App.RobloxPlayerExeName, App.RobloxStudioAppName + ".exe"];

    private nint _session;

    public NvidiaDriverSession()
    {
        Check("NVAPI", NvApi.Status);
        Check("Create session", NvApi.CreateSession(out _session));
        NvStatus status = NvApi.LoadSettings(_session);
        if (status == NvStatus.Ok)
            return;
        Dispose();
        Check("Load settings", status);
    }

    public void Dispose()
    {
        if (_session == 0)
            return;
        NvApi.DestroySession(_session);
        _session = 0;
    }

    public void Save() => Check("Save settings", NvApi.SaveSettings(_session));

    public List<string> FindRobloxProfiles(bool create)
    {
        List<string> profiles = [];
        foreach (string executable in Executables)
        {
            NvStatus status = NvApi.FindApplication(_session, executable, out nint profile);
            if (status == NvStatus.ExecutableNotFound)
            {
                if (!create)
                    continue;
                if (NvApi.FindProfile(_session, FallbackProfile, out profile) != NvStatus.Ok)
                    Check("Create profile", NvApi.CreateProfile(_session, FallbackProfile, out profile));
                status = NvApi.CreateApplication(_session, profile, executable);
            }
            Check("Find " + executable, status);
            Check("Read profile", NvApi.GetProfileName(_session, profile, out string name));
            if (!profiles.Contains(name))
                profiles.Add(name);
        }
        return profiles;
    }

    public Dictionary<uint, NvidiaSetting> Read(string profileName)
    {
        Dictionary<uint, NvidiaSetting> settings = [];
        if (!TryFindProfile(profileName, out nint profile))
            return settings;

        NvApi.Setting* buffer = (NvApi.Setting*)NativeMemory.Alloc(ReadChunk, (nuint)sizeof(NvApi.Setting));
        try
        {
            uint start = 0;
            uint count;
            do
            {
                NativeMemory.Clear(buffer, (nuint)(ReadChunk * sizeof(NvApi.Setting)));
                for (int i = 0; i < ReadChunk; i++)
                    buffer[i].Version = NvApi.VersionOf<NvApi.Setting>();
                count = ReadChunk;
                NvStatus status = NvApi.EnumSettings(_session, profile, start, ref count, buffer);
                if (status == NvStatus.EndEnumeration)
                    break;
                Check("Read settings", status);
                count = Math.Min(count, ReadChunk);
                for (int i = 0; i < count; i++)
                    settings[buffer[i].Id] = new NvidiaSetting(ReadValue(buffer + i), buffer[i].IsCurrentPredefined != 0);
                start += count;
            } while (count == ReadChunk);
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
        return settings;
    }

    public NvStatus Write(string profileName, uint id, NvidiaValue? value)
    {
        if (!TryFindProfile(profileName, out nint profile))
            return value is null ? NvStatus.Ok : NvStatus.ProfileNotFound;
        if (value is null)
        {
            NvStatus status = NvApi.RestoreSetting(_session, profile, id);
            return status == NvStatus.SettingNotFound ? NvStatus.Ok : status;
        }

        NvApi.Setting* setting = (NvApi.Setting*)NativeMemory.AllocZeroed((nuint)sizeof(NvApi.Setting));
        try
        {
            setting->Version = NvApi.VersionOf<NvApi.Setting>();
            setting->Id = id;
            setting->Type = (uint)value.Type;
            WriteValue(setting, value);
            return NvApi.SetSetting(_session, profile, setting);
        }
        finally
        {
            NativeMemory.Free(setting);
        }
    }

    public void Restore(string profileName)
    {
        if (TryFindProfile(profileName, out nint profile))
            Check("Restore profile", NvApi.RestoreProfile(_session, profile));
    }

    private bool TryFindProfile(string name, out nint profile)
    {
        NvStatus status = NvApi.FindProfile(_session, name, out profile);
        if (status == NvStatus.ProfileNotFound)
            return false;
        Check("Find profile", status);
        return true;
    }

    private static NvidiaValue ReadValue(NvApi.Setting* setting)
    {
        NvSettingType type = (NvSettingType)setting->Type;
        byte* data = setting->Current;
        string text = type switch
        {
            NvSettingType.Binary => Convert.ToBase64String(new ReadOnlySpan<byte>(data + 4, (int)Math.Min(*(uint*)data, NvApi.BinaryLength))),
            NvSettingType.AnsiString => Encoding.Latin1.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(data)),
            NvSettingType.String => new string((char*)data),
            NvSettingType.Qword => (*(ulong*)data).ToString(CultureInfo.InvariantCulture),
            _ => (*(uint*)data).ToString(CultureInfo.InvariantCulture),
        };
        return new NvidiaValue(type, text);
    }

    private static void WriteValue(NvApi.Setting* setting, NvidiaValue value)
    {
        byte* data = setting->Current;
        Span<byte> target = new(data, NvApi.BinaryLength);
        switch (value.Type)
        {
            case NvSettingType.Binary:
                byte[] bytes = Convert.FromBase64String(value.Text);
                *(uint*)data = (uint)bytes.Length;
                bytes.CopyTo(new Span<byte>(data + 4, NvApi.BinaryLength));
                break;
            case NvSettingType.AnsiString:
                Encoding.Latin1.GetBytes(value.Text, target);
                break;
            case NvSettingType.String:
                Encoding.Unicode.GetBytes(value.Text, target);
                break;
            case NvSettingType.Qword:
                *(ulong*)data = ulong.Parse(value.Text, CultureInfo.InvariantCulture);
                break;
            default:
                *(uint*)data = uint.Parse(value.Text, CultureInfo.InvariantCulture);
                break;
        }
    }

    private static void Check(string action, NvStatus status)
    {
        if (status != NvStatus.Ok)
            throw new NvidiaDriverException(action, status);
    }
}
