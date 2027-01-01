#if CROSSPLAT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Voidstrap.UI;

// When the GPU device is lost the graphics library explains why only in its own log, and which window was opening or
// closing at that moment is just as important. Both are written to the Voidstrap log so a report shows the cause.
internal static unsafe class LinuxGpuMessages
{
    private const string LogIdent = "LinuxGpuMessages";

    private const int WarningLevel = 2;

    private const int MostRepeats = 3;

    private const int MostKinds = 40;

    private const int KeptWindowChanges = 14;

    private static readonly TimeSpan RecentChanges = TimeSpan.FromSeconds(5);

    private static readonly string[] Expected = ["Suboptimal present", "Unrecognized present mode", "Unable to find extension"];

    private static readonly object Sync = new();

    private static readonly Dictionary<string, int> Seen = new(StringComparer.Ordinal);

    private static readonly Queue<(long At, string Change)> WindowChanges = new();

    private static bool _attached;

    internal static void Attach(ProGPU.Backend.WgpuContext context)
    {
        if (_attached || context.Wgpu is not { } library)
            return;
        _attached = true;
        try
        {
            if (
                library.Context.TryGetProcAddress("wgpuSetLogLevel", out nint setLevel)
                && library.Context.TryGetProcAddress("wgpuSetLogCallback", out nint setCallback)
            )
            {
                ((delegate* unmanaged[Cdecl]<int, void>)setLevel)(WarningLevel);
                ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, byte*, void*, void>, void*, void>)setCallback)(
                    &OnMessage,
                    null
                );
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The graphics library keeps its messages to itself: " + ex.Message);
        }
    }

    internal static void Watch(Window window)
    {
        Note(window, "created");
        window.IsVisibleChanged += OnVisibleChanged;
        window.Closed += OnClosed;
    }

    internal static string DescribeRecentWindows()
    {
        StringBuilder text = new();
        lock (Sync)
        {
            foreach ((long at, string change) in WindowChanges)
            {
                TimeSpan ago = Stopwatch.GetElapsedTime(at);
                if (ago > RecentChanges)
                    continue;
                text.Append(text.Length == 0 ? "" : ", ")
                    .Append(change)
                    .Append(' ')
                    .Append(((long)ago.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))
                    .Append(" ms ago");
            }
        }
        return text.Length == 0 ? "no window opened or closed just before" : text.ToString();
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Window window)
            Note(window, e.NewValue is true ? "shown" : "hidden");
    }

    private static void OnClosed(object? sender, EventArgs e)
    {
        if (sender is not Window window)
            return;
        Note(window, "closed");
        window.IsVisibleChanged -= OnVisibleChanged;
        window.Closed -= OnClosed;
    }

    private static void Note(Window window, string change)
    {
        lock (Sync)
        {
            while (WindowChanges.Count >= KeptWindowChanges)
                WindowChanges.Dequeue();
            WindowChanges.Enqueue((Stopwatch.GetTimestamp(), window.GetType().Name + " " + change));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMessage(int level, byte* message, void* userData)
    {
        try
        {
            string text = Marshal.PtrToStringUTF8((nint)message) ?? string.Empty;
            if (text.Length == 0 || Array.Exists(Expected, known => text.StartsWith(known, StringComparison.Ordinal)))
                return;
            lock (Sync)
            {
                if (!Seen.TryGetValue(text, out int count) && Seen.Count >= MostKinds)
                    return;
                Seen[text] = count + 1;
                if (count >= MostRepeats)
                    return;
            }
            App.Logger?.WriteWarning(LogIdent, text.ReplaceLineEndings(" "));
        }
        catch (Exception) { }
    }
}
#endif
