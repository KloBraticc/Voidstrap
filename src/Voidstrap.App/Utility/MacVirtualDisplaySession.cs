using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Voidstrap.Utility;

internal sealed partial class MacVirtualDisplaySession : IDisposable
{
    private const string LogIdent = "VirtualDisplay";
    private static readonly SemaphoreSlim SessionSlot = new(1, 1);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static MacVirtualDisplaySession? _prestarted;
    private Process? _process;
    private bool _disposed;
    private bool _started;

    public int RefreshRate { get; } = CurrentRefreshRate;

    public static bool Enabled =>
        Platform.IsMacOS
        && App.Settings.Prop.MacVirtualDisplayEnabled
        && !(App.Settings.Prop.LaunchWithoutVoidstrap && !App.LaunchSettings.TestModeFlag.Active);

    public static int CurrentRefreshRate =>
        Math.Clamp(App.Settings.Prop.MacVirtualDisplayRefreshRate, App.MacVirtualDisplayMinRefreshRate, App.MacVirtualDisplayMaxRefreshRate);

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _started || !Platform.IsMacOS)
                return;
            _started = true;
            _ = StartAsync();
        }
    }

    public async Task<bool> WaitUntilReadyAsync(TimeSpan timeout, CancellationToken token)
    {
        try
        {
            return await _ready.Task.WaitAsync(timeout, token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            App.Logger.WriteWarning(LogIdent, "The virtual display was not ready in time, starting Roblox anyway");
            return false;
        }
    }

    public static void Prestart(MacVirtualDisplaySession session)
    {
        Interlocked.Exchange(ref _prestarted, session)?.Dispose();
    }

    public static MacVirtualDisplaySession? TakePrestarted()
    {
        MacVirtualDisplaySession? session = Interlocked.Exchange(ref _prestarted, null);
        if (session != null && session.RefreshRate != CurrentRefreshRate)
        {
            session.Dispose();
            return null;
        }
        return session;
    }

    private async Task StartAsync()
    {
        bool acquired = false;
        bool monitoring = false;
        try
        {
            await SessionSlot.WaitAsync(_cancellation.Token).ConfigureAwait(false);
            acquired = true;
            lock (_gate)
            {
                if (_disposed || _process != null || !Platform.IsMacOS)
                    return;
                string executable = Path.Combine(AppContext.BaseDirectory, "voidstrap-virtualdisplay");
                if (!File.Exists(executable))
                {
                    App.Logger.WriteWarning(LogIdent, "The virtual display helper is missing, reinstall the macOS package");
                    return;
                }
                ProcessStartInfo info = new(executable)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                info.ArgumentList.Add("--watch-stdin");
                info.ArgumentList.Add("--refresh-rate");
                info.ArgumentList.Add(RefreshRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _process = Process.Start(info);
                if (_process != null)
                {
                    _cancellation.CancelAfter(TimeSpan.FromSeconds(15));
                    monitoring = true;
                    _ = ObserveAsync(_process, _cancellation.Token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The virtual display could not start: " + ex.Message);
        }
        finally
        {
            if (acquired && !monitoring)
                SessionSlot.Release();
            if (!monitoring)
                _ready.TrySetResult(false);
        }
    }

    private async Task ReadOutputAsync(StreamReader reader, CancellationToken token, bool status)
    {
        while (!token.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line == null)
                return;
            if (status && line.StartsWith("{\"ready\":true,", StringComparison.Ordinal))
            {
                lock (_gate)
                {
                    if (!_disposed)
                        _cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
                }
                _ready.TrySetResult(true);
            }
            App.Logger.WriteLine(LogIdent, line);
        }
    }

    private async Task ObserveAsync(Process process, CancellationToken token)
    {
        try
        {
            await Task.WhenAll(
                    ReadOutputAsync(process.StandardOutput, token, true),
                    ReadOutputAsync(process.StandardError, token, false),
                    process.WaitForExitAsync(token)
                )
                .ConfigureAwait(false);
            if (process.ExitCode != 0)
                App.Logger.WriteLine(LogIdent, "The virtual display stopped with exit code " + process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    App.Logger.WriteWarning(LogIdent, "The virtual display timed out, closing its process");
                    if (OperatingSystem.IsMacOS())
                        _ = kill(process.Id, TerminateSignal);
                    using CancellationTokenSource grace = new(TimeSpan.FromSeconds(3));
                    try
                    {
                        await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        App.Logger.WriteWarning(LogIdent, "The virtual display ignored the stop request, forcing it to close");
                        process.Kill();
                        await process.WaitForExitAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LogIdent, "The virtual display process could not be closed: " + ex.Message);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The virtual display monitor stopped: " + ex.Message);
        }
        finally
        {
            _ready.TrySetResult(false);
            lock (_gate)
            {
                _process = null;
                process.Dispose();
                SessionSlot.Release();
                if (_disposed)
                    _cancellation.Dispose();
            }
        }
    }

    private const int TerminateSignal = 15;

    [System.Runtime.InteropServices.LibraryImport("libc", EntryPoint = "kill")]
    private static partial int kill(int pid, int signal);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _ready.TrySetResult(false);
            try
            {
                _process?.StandardInput.Close();
                if (_process is { HasExited: false } running && OperatingSystem.IsMacOS() && kill(running.Id, TerminateSignal) != 0)
                    App.Logger.WriteWarning(LogIdent, "The virtual display did not accept the stop signal");
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LogIdent, "The virtual display shutdown request failed: " + ex.Message);
            }
            if (_process != null)
                _cancellation.CancelAfter(TimeSpan.FromSeconds(10));
            if (_process == null)
            {
                _cancellation.Cancel();
                _cancellation.Dispose();
            }
        }
        GC.SuppressFinalize(this);
    }
}
