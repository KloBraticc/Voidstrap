using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Integrations.Overlays;

// The homepage background is drawn inside Sober or Mocktail, and this file is all that part gets to know. The number in it
// keeps changing while Roblox shows its home screen, so the background also goes away once Voidstrap is gone
internal static class LinuxHomeScreenSignal
{
    private const int BeatMilliseconds = 250;
    private static readonly Lock Gate = new();
    private static Timer? _beats;
    private static uint _number = (uint)Environment.TickCount64;
    private static bool _failureLogged;

    public static void Set(bool visible)
    {
        lock (Gate)
        {
            if (visible == (_beats != null))
                return;
            if (visible)
                _beats = new Timer(OnBeat, null, BeatMilliseconds, BeatMilliseconds);
            else
                StopBeats();
            Write(visible);
        }
    }

    private static void OnBeat(object? state)
    {
        lock (Gate)
        {
            if (_beats == null)
                return;
            bool visible = OverlayHub.LinuxHomepageSignalWanted;
            if (!visible)
                StopBeats();
            Write(visible);
        }
    }

    private static void StopBeats()
    {
        _beats?.Dispose();
        _beats = null;
    }

    private static void Write(bool visible)
    {
        try
        {
            Span<byte> value = stackalloc byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32LittleEndian(value, ++_number << 1 | (visible ? 1u : 0u));
            using SafeFileHandle file = File.OpenHandle(
                LinuxEffectLayers.HomeScreenSignalFile,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.ReadWrite
            );
            RandomAccess.Write(file, value, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_failureLogged)
                return;
            _failureLogged = true;
            App.Logger.WriteWarning(
                "LinuxHomeScreenSignal",
                "The home screen signal could not be written, the homepage background stays off: " + ex.Message
            );
        }
    }
}
