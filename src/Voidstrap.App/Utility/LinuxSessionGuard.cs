using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using Voidstrap.Models;

namespace Voidstrap.Utility;

// The dock, the overlays, the tray and Discord all live in one process while a game runs. A small shell waits for that
// process to end, and starts it again when it did not end on purpose and the game is still open.
internal static class LinuxSessionGuard
{
    private const string LogIdent = "LinuxSessionGuard";

    private const string RestartsVariable = "VOIDSTRAP_SESSION_RESTARTS";

    private const int MostRestarts = 3;

    // The line it reads never arrives when Voidstrap crashes, the system only closes the pipe then.
    private const string Script = """
        started=$(date +%s)
        IFS= read -r word
        [ "$word" = done ] && exit 0
        sleep 1
        kill -0 "$1" 2> /dev/null || exit 0
        [ $(($(date +%s) - started)) -gt 600 ] && VOIDSTRAP_SESSION_RESTARTS=0
        VOIDSTRAP_SESSION_RESTARTS=$((${VOIDSTRAP_SESSION_RESTARTS:-0} + 1))
        export VOIDSTRAP_SESSION_RESTARTS
        exec "$2" -watcher "$3"
        """;

    private static readonly object Sync = new();

    private static Process? _shell;

    private static bool _failed;

    public static void Arm(WatcherData session)
    {
        if (!Platform.UsesLinuxHost || session.ProcessId <= 0 || Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed)
            return;
        _ = int.TryParse(Environment.GetEnvironmentVariable(RestartsVariable), NumberStyles.None, CultureInfo.InvariantCulture, out int restarts);
        if (restarts >= MostRestarts)
        {
            App.Logger.WriteLine(LogIdent, "This session already came back " + restarts + " times, it stays closed the next time");
            return;
        }
        lock (Sync)
        {
            if (_shell is not null)
                return;
            try
            {
                string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(session)));
                ProcessStartInfo start = new("/bin/sh") { UseShellExecute = false, RedirectStandardInput = true, WorkingDirectory = "/" };
                foreach (
                    string argument in new[]
                    {
                        "-c",
                        Script,
                        "voidstrap-session",
                        session.ProcessId.ToString(CultureInfo.InvariantCulture),
                        Paths.LaunchExecutable,
                        data,
                    }
                )
                    start.ArgumentList.Add(argument);
                _shell = Process.Start(start);
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LogIdent, "The session cannot come back after a crash: " + ex.Message);
            }
        }
    }

    // Only the way out differs from here on, the app still shows the error and closes.
    public static void ReportFailure() => Volatile.Write(ref _failed, true);

    public static void Disarm()
    {
        lock (Sync)
        {
            if (_shell is null)
                return;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            try
            {
                if (!Volatile.Read(ref _failed))
                    _shell.StandardInput.Write("done\n");
                _shell.StandardInput.Close();
            }
            catch (Exception) { }
            _shell.Dispose();
            _shell = null;
        }
    }

    private static void OnProcessExit(object? sender, EventArgs e) => Disarm();
}
