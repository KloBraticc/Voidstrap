#if CROSSPLAT
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Tmds.DBus;
using Voidstrap.Utility;

namespace Voidstrap.UI;

// Video memory can be empty or garbled after the PC slept, and the driver does not report that. So every window is drawn
// again on a new GPU device once the PC is awake.
internal static class LinuxSleepWatch
{
    private const string LogIdent = "LinuxSleepWatch";

    private static readonly TimeSpan WakeTime = TimeSpan.FromSeconds(1);

    private static Connection? _connection;

    private static IDisposable? _watch;

    private static int _started;

    internal static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            _ = WatchAsync();
    }

    private static async Task WatchAsync()
    {
        Connection? connection = null;
        try
        {
            string? address = Tmds.DBus.Address.System;
            if (string.IsNullOrWhiteSpace(address))
                return;
            connection = LinuxSessionBus.Open(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            ILoginManager login = connection.CreateProxy<ILoginManager>("org.freedesktop.login1", "/org/freedesktop/login1");
            _watch = await login.WatchPrepareForSleepAsync(OnSleepChanged, OnStopped).ConfigureAwait(false);
            _connection = connection;
        }
        catch (Exception ex)
        {
            connection?.Dispose();
            App.Logger?.WriteWarning(LogIdent, "The PC going to sleep cannot be followed: " + ex.GetBaseException().Message);
        }
    }

    private static void OnStopped(Exception ex)
    {
        App.Logger?.WriteWarning(LogIdent, "Sleep notifications stopped: " + ex.GetBaseException().Message);
        _watch = null;
        _connection = null;
    }

    private static void OnSleepChanged(bool goingToSleep)
    {
        App.Logger?.WriteLine(LogIdent, goingToSleep ? "The PC is going to sleep" : "The PC woke up");
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (goingToSleep || dispatcher is null || dispatcher.HasShutdownStarted)
            return;
        try
        {
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RedrawSoon));
        }
        catch (InvalidOperationException) { }
    }

    private static void RedrawSoon()
    {
        DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = WakeTime };
        timer.Tick += delegate
        {
            timer.Stop();
            LinuxSharedGpuDevice.ReplaceDevice("The PC slept");
        };
        timer.Start();
    }
}

[DBusInterface("org.freedesktop.login1.Manager")]
public interface ILoginManager : IDBusObject
{
    Task<IDisposable> WatchPrepareForSleepAsync(Action<bool> handler, Action<Exception>? onError = null);
}
#endif
