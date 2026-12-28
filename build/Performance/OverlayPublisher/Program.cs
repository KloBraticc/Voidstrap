using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using Voidstrap;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Performance;

FieldInfo painted = typeof(LinuxGameOverlay).GetField("_painted", BindingFlags.NonPublic | BindingFlags.Static)!;
string mode = args.Length > 0 ? args[0] : "check";
int argument = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 0;
TestWindow.Connect();
RobloxWindowTracker.Current = new RobloxWindowRect(0, 0, 1920, 1080, true);
IReadOnlyDictionary<string, string> launch = LinuxGameOverlay.PrepareLaunch() ?? throw new InvalidOperationException("No overlay");
using LayerReader reader = new(launch["VOIDSTRAP_OVERLAY_SHM"]);
reader.SetGameSize(1920, 1080);
int result = mode == "check" ? Check(argument == 0 ? 200 : argument) : Measure(mode, argument == 0 ? 8 : argument);
LinuxGameOverlay.Stop();
return App.Logger.Failures == 0 ? result : 1;

int Check(int rounds)
{
    Random random = new(20261228);
    List<TestWindow> windows = [];
    for (int index = 0; index < 4; index++)
        windows.Add(new TestWindow(random.Next(1500), random.Next(800), 80 + random.Next(300), 40 + random.Next(200)));
    foreach (TestWindow window in windows)
        Paint(window, random, 12);
    TestWindow.Sync();
    Publish(windows);
    LinuxGameOverlay.Start();
    (int Width, int Height) frame = (1920, 1080);
    for (int round = 0; round < rounds; round++)
    {
        for (int step = random.Next(1, 4); step > 0; step--)
            Mutate(windows, random, ref frame);
        TestWindow.Sync();
        long started = Stopwatch.GetTimestamp();
        string difference = "";
        do
        {
            Thread.Sleep(2);
            reader.Update();
            difference = Compare(windows, frame);
        } while (difference.Length != 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds < 3000);
        if (difference.Length == 0)
            continue;
        Console.WriteLine("Round " + round + " never matched the reference: " + difference);
        return 1;
    }
    Console.WriteLine(rounds + " rounds matched the reference composition");
    return 0;
}

void Mutate(List<TestWindow> windows, Random random, ref (int Width, int Height) frame)
{
    TestWindow window = windows[random.Next(windows.Count)];
    switch (random.Next(12))
    {
        case 0:
            window.Move(random.Next(-60, 1900), random.Next(-60, 1060));
            break;
        case 1:
            window.Resize(20 + random.Next(400), 20 + random.Next(300));
            if (window.Mapped)
                Paint(window, random, 8);
            break;
        case 2:
            window.SetMapped(!window.Mapped);
            Paint(window, random, 8);
            break;
        case 3:
            window.Opacity = random.Next(3) switch { 0 => 0, 1 => 1, _ => random.NextDouble() };
            LinuxGameOverlay.SetWindowOpacity(window.Handle, window.Opacity);
            break;
        case 4:
            windows.Remove(window);
            windows.Insert(random.Next(windows.Count + 1), window);
            Publish(windows);
            break;
        case 5:
            frame = random.Next(3) switch { 0 => (1920, 1080), 1 => (1280, 720), _ => (1600, 900) };
            reader.SetGameSize(frame.Width, frame.Height);
            break;
        case 6:
            RobloxWindowTracker.Current = new RobloxWindowRect(random.Next(200), random.Next(100), 1920, 1080, true);
            break;
        case 7:
            if (windows.Count > 1 && random.Next(2) == 0)
            {
                window.SetMapped(false);
                windows.Remove(window);
            }
            else
            {
                TestWindow added = new(random.Next(1500), random.Next(800), 100, 100);
                Paint(added, random, 5);
                windows.Add(added);
            }
            Publish(windows);
            break;
        default:
            Paint(window, random, random.Next(1, 4));
            break;
    }
}

string Compare(List<TestWindow> windows, (int Width, int Height) frame)
{
    RobloxWindowRect game = RobloxWindowTracker.Current;
    byte[] expected = Reference.Compose(windows, game, frame.Width, frame.Height, out List<nint> drawn);
    if (drawn.Count == 0)
        return reader.Visible ? "the overlay is still visible" : "";
    if (!reader.Visible)
        return "the overlay is hidden";
    if (!drawn.SequenceEqual((nint[])painted.GetValue(null)!))
        return "the hidden desktop windows are different";
    if (!reader.Texture.AsSpan().SequenceEqual(expected))
        return "the uploaded texture is different";
    if (!reader.ReadSlot().AsSpan().SequenceEqual(expected))
        return "the shared slot is different";
    return "";
}

int Measure(string scenario, int seconds)
{
    TestWindow dock = new(660, 960, 600, 96);
    TestWindow panel = new(1500, 60, 380, 620);
    TestWindow[] windows = scenario == "idle" ? [] : [dock, panel];
    Random random = new(7);
    foreach (TestWindow window in windows)
    {
        window.Fill(0, 0, window.Width, window.Height, 0xD0202428);
        Paint(window, random, 20);
    }
    TestWindow.Sync();
    Publish(windows);
    LinuxGameOverlay.Start();
    Thread.Sleep(1500);
    Process process = Process.GetCurrentProcess();
    List<double> latencies = [];
    process.Refresh();
    TimeSpan cpu = process.TotalProcessorTime;
    long allocated = GC.GetTotalAllocatedBytes(true);
    int collections = GC.CollectionCount(0);
    uint sequence = reader.Sequence;
    long started = Stopwatch.GetTimestamp();
    int frame = 0;
    while (Stopwatch.GetElapsedTime(started).TotalSeconds < seconds)
    {
        if (scenario is "animated" or "latency")
        {
            uint before = reader.Sequence;
            long drawn = Stopwatch.GetTimestamp();
            dock.Fill(40 + frame++ % 500, 40, 24, 24, 0xFF000000 | (uint)random.Next(0xFFFFFF));
            TestWindow.Sync();
            if (scenario == "latency")
            {
                while (reader.Sequence == before && Stopwatch.GetElapsedTime(drawn).TotalMilliseconds < 500)
                    Thread.Sleep(0);
                latencies.Add(Stopwatch.GetElapsedTime(drawn).TotalMilliseconds);
                Thread.Sleep(20 + random.Next(30));
                continue;
            }
        }
        Thread.Sleep(16);
    }
    double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
    process.Refresh();
    latencies.Sort();
    string latency = latencies.Count == 0
        ? ""
        : string.Create(CultureInfo.InvariantCulture, $",\"latency_ms_p50\":{latencies[latencies.Count / 2]:F2},\"latency_ms_p95\":{latencies[latencies.Count * 95 / 100]:F2}");
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"{{\"scenario\":\"{scenario}\",\"cpu_percent\":{(process.TotalProcessorTime - cpu).TotalSeconds / elapsed * 100:F2},\"published_per_second\":{(reader.Sequence - sequence) / elapsed:F1},\"allocated_kib_per_second\":{(GC.GetTotalAllocatedBytes(true) - allocated) / 1024.0 / elapsed:F1},\"gen0\":{GC.CollectionCount(0) - collections}{latency}}}"
    ));
    return 0;
}

static void Paint(TestWindow window, Random random, int count)
{
    for (int index = 0; index < count; index++)
    {
        uint alpha = random.Next(4) switch { 0 => 0u, 1 => 255u, _ => (uint)random.Next(256) };
        uint color = alpha << 24;
        for (int shift = 0; shift < 24; shift += 8)
            color |= (uint)random.Next((int)alpha + 1) << shift;
        window.Fill(random.Next(window.Width), random.Next(window.Height), random.Next(1, 120), random.Next(1, 80), color);
    }
}

static void Publish(IEnumerable<TestWindow> windows)
{
    Application.Current.Windows = windows.Select(window => new Window { Handle = window.Handle }).ToArray();
}
