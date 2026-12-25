using System.Runtime.InteropServices;

namespace Voidstrap.UI.Elements.Controls;

internal sealed partial class AvatarClock
{
    private const double ShortestFlush = 0.0005;

    private const int HollowLimit = 4;

    private const int RefreshCheck = 120;

    private readonly bool _composed = Voidstrap.Utility.Platform.IsWindows;

    private int _untilCheck;

    public double Period { get; private set; } = 1.0 / 60.0;

    public static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public void Update()
    {
        if (!_composed || --_untilCheck > 0)
            return;
        _untilCheck = RefreshCheck;
        TimingInfo info = new() { Size = (uint)Marshal.SizeOf<TimingInfo>() };
        if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) != 0)
            return;
        double period = info.RefreshPeriod / (double)Stopwatch.Frequency;
        if (period is > 0.001 and < 0.1)
            Period = period;
    }

    public double WaitUntil(double due)
    {
        double now = Now();
        if (!_composed)
        {
            if (due > now)
                Thread.Sleep(TimeSpan.FromSeconds(due - now));
            return Now();
        }
        int hollow = 0;
        do
        {
            double before = now;
            int result = DwmFlush();
            now = Now();
            hollow = result == 0 && now - before > ShortestFlush ? 0 : hollow + 1;
            if (hollow < HollowLimit)
                continue;
            Thread.Sleep(1);
            now = Now();
        } while (now < due - Period * 0.5);
        return now;
    }

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmFlush")]
    private static partial int DwmFlush();

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmGetCompositionTimingInfo")]
    private static partial int DwmGetCompositionTimingInfo(IntPtr window, ref TimingInfo info);

    [StructLayout(LayoutKind.Explicit, Size = 292, Pack = 1)]
    private struct TimingInfo
    {
        [FieldOffset(0)]
        public uint Size;

        [FieldOffset(12)]
        public ulong RefreshPeriod;
    }
}
