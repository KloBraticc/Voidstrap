using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Extensions;
using Voidstrap.Models.Persistable;

namespace Voidstrap.Utility;

internal sealed partial class TasxOptimizer : IDisposable
{
    private const string LogIdent = "TasxOptimizer";

    private const string TargetProcessName = "RobloxPlayerBeta";

    private const int TickIntervalMs = 500;

    private const int ScanEveryTicks = 4;

    private const bool MinimizedMemoryTrimming = true;

    private const int ProcessPowerThrottling = 4;

    private const int AccessDenied = 5;

    private const uint PowerThrottlingCurrentVersion = 1;

    private const uint ExecutionSpeed = 0x1;

    private readonly Dictionary<int, Instance> _instances = new Dictionary<int, Instance>();

    private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();

    private Task? _loopTask;

    private int _started;

    private bool _disposed;

    private sealed class Instance
    {
        public Instance(Process process)
        {
            Process = process;
        }

        public Process Process { get; }

        public ProcessPriorityClass OriginalPriority { get; set; } = ProcessPriorityClass.Normal;

        public bool? Focused { get; set; }

        public ProcessPriorityClass? AppliedPriority { get; set; }

        public string? PriorityError { get; set; }

        public bool WasEverFocused { get; set; }

        public bool TrimmedWhileMinimized { get; set; }

        public bool Hardened { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;

        public uint ControlMask;

        public uint StateMask;
    }

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyWorkingSet(IntPtr hProcess);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(
        IntPtr hProcess,
        int informationClass,
        ref PowerThrottlingState information,
        uint size
    );

    public static bool ShouldRun(AppSettings? settings)
    {
        return Platform.IsWindows && settings != null && settings.TasxOptimization;
    }

    public void Start()
    {
        if (_disposed || !Platform.IsWindows || Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }
        App.Logger.WriteLine(LogIdent, "TASX optimization started");
        _loopTask = Task.Run(() => RunAsync(_cancellationTokenSource.SafeToken()));
    }

    private async Task RunAsync(CancellationToken token)
    {
        int tick = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (tick % ScanEveryTicks == 0)
                {
                    Scan();
                }
                ApplyFocusState(tick % ScanEveryTicks == 0);
                tick++;
                await Task.Delay(TickIntervalMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "Optimizer loop failed: " + ex.Message);
        }
        finally
        {
            ReleaseAll();
        }
    }

    private void Scan()
    {
        try
        {
            foreach (Process process in Process.GetProcessesByName(TargetProcessName))
            {
                if (_instances.ContainsKey(process.Id) || HasExited(process))
                {
                    process.Dispose();
                    continue;
                }
                Track(process);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "Process scan failed: " + ex.Message);
        }

        List<int>? exited = null;
        foreach (KeyValuePair<int, Instance> pair in _instances)
        {
            if (HasExited(pair.Value.Process))
            {
                (exited ??= new List<int>()).Add(pair.Key);
            }
        }
        Forget(exited);
    }

    private void Forget(List<int>? processIds)
    {
        if (processIds == null)
        {
            return;
        }
        foreach (int processId in processIds)
        {
            if (_instances.Remove(processId, out Instance? instance))
            {
                Release(instance);
                App.Logger.WriteLine(LogIdent, "Roblox process " + processId + " exited");
            }
        }
    }

    private void Track(Process process)
    {
        Instance instance = new Instance(process);
        try
        {
            instance.OriginalPriority = process.PriorityClass;
        }
        catch (Exception ex)
        {
            instance.Hardened = IsAccessDenied(ex);
            if (!instance.Hardened)
            {
                App.Logger.WriteWarning(LogIdent, "Could not read the original state of process " + process.Id + ": " + ex.Message);
            }
        }
        _instances[process.Id] = instance;
        App.Logger.WriteLine(
            LogIdent,
            instance.Hardened
                ? "Roblox process " + process.Id + " is protected and does not accept tuning, watching it without changes"
                : "Now managing Roblox process " + process.Id
        );
    }

    private static bool IsAccessDenied(Exception ex)
    {
        return ex is System.ComponentModel.Win32Exception win32 && win32.NativeErrorCode == AccessDenied;
    }

    private void ApplyFocusState(bool refreshPriority)
    {
        uint foregroundProcessId = GetForegroundProcessId();
        List<int>? exited = null;
        foreach (KeyValuePair<int, Instance> pair in _instances)
        {
            Instance instance = pair.Value;
            if (HasExited(instance.Process))
            {
                (exited ??= new List<int>()).Add(pair.Key);
                continue;
            }
            bool focused =
                foregroundProcessId != 0 && (uint)pair.Key == foregroundProcessId
                || Voidstrap.Integrations.Overlays.RobloxWindowTracker.IsProcessForeground(pair.Key);
            if (focused)
            {
                instance.WasEverFocused = true;
            }
            if (RobloxProcessOptimizer.IsStillLaunching(instance.Process))
            {
                continue;
            }
            bool alive = true;
            if (
                instance.Focused != focused
                || (
                    refreshPriority && instance.AppliedPriority != RobloxProcessOptimizer.ResolveRuntimePriority(App.Settings.Prop, focused)
                )
            )
            {
                instance.Focused = focused;
                alive = Apply(instance, focused);
            }
            if (alive && refreshPriority && !instance.Hardened)
            {
                bool denied = false;
                ProcessPriorityClass priority = RobloxProcessOptimizer.ResolveRuntimePriority(App.Settings.Prop, focused);
                string? error = SetPriority(instance.Process, priority, ref denied);
                if (error != null && error != instance.PriorityError)
                    App.Logger.WriteWarning(LogIdent, error);
                instance.PriorityError = error;
                if (error == null)
                    instance.AppliedPriority = priority;
                instance.Hardened |= denied;
            }
            if (alive && MinimizedMemoryTrimming && instance.WasEverFocused)
            {
                alive = TrimWhenMinimized(instance, focused);
            }
            if (!alive)
            {
                (exited ??= new List<int>()).Add(pair.Key);
            }
        }
        Forget(exited);
    }

    private static bool Apply(Instance instance, bool focused)
    {
        Process process = instance.Process;
        if (instance.Hardened)
        {
            return true;
        }
        List<string> errors = new List<string>(3);
        bool denied = false;
        ProcessPriorityClass priority = RobloxProcessOptimizer.ResolveRuntimePriority(App.Settings.Prop, focused);
        string? priorityError = SetPriority(process, priority, ref denied);
        AddError(errors, priorityError);
        instance.PriorityError = priorityError;
        if (priorityError == null)
            instance.AppliedPriority = priority;
        AddError(errors, SetFullSpeed(process, keep: true, ref denied));
        if (!RobloxProcessOptimizer.SetMemoryPriority(process, low: !focused))
        {
            errors.Add("Memory priority change failed for process " + process.Id);
        }
        if (errors.Count > 0 && IsExiting(process))
        {
            return false;
        }
        if (denied)
        {
            instance.Hardened = true;
            App.Logger.WriteWarning(
                LogIdent,
                "Roblox process " + process.Id + " is protected and does not accept tuning, leaving it alone for this session"
            );
            return true;
        }
        foreach (string error in errors)
        {
            App.Logger.WriteWarning(LogIdent, error);
        }
        if (errors.Count == 0)
        {
            App.Logger.WriteLine(
                LogIdent,
                "Roblox process "
                    + process.Id
                    + (focused ? " is focused, full performance applied" : " lost focus, lower priority applied while keeping full speed")
            );
        }
        return true;
    }

    private static void AddError(List<string> errors, string? error)
    {
        if (error != null)
        {
            errors.Add(error);
        }
    }

    private static bool TrimWhenMinimized(Instance instance, bool focused)
    {
        if (focused || !RobloxProcessOptimizer.IsMinimized(instance.Process))
        {
            instance.TrimmedWhileMinimized = false;
            return true;
        }
        if (instance.TrimmedWhileMinimized || instance.Hardened)
        {
            return true;
        }
        instance.TrimmedWhileMinimized = true;
        try
        {
            if (EmptyWorkingSet(instance.Process.Handle))
            {
                instance.Process.Refresh();
                App.Logger.WriteLine(
                    LogIdent,
                    "Trimmed minimized Roblox process " + instance.Process.Id + " to " + instance.Process.WorkingSet64 / 1048576 + " MB"
                );
                return true;
            }
            int code = Marshal.GetLastWin32Error();
            if (IsExiting(instance.Process))
            {
                return false;
            }
            App.Logger.WriteWarning(LogIdent, "Memory trim failed for process " + instance.Process.Id + " with code " + code);
        }
        catch (Exception ex)
        {
            if (IsExiting(instance.Process))
            {
                return false;
            }
            App.Logger.WriteWarning(LogIdent, "Memory trim failed for process " + instance.Process.Id + ": " + ex.Message);
        }
        return true;
    }

    private static string? SetPriority(Process process, ProcessPriorityClass priority, ref bool denied)
    {
        try
        {
            process.Refresh();
            if (process.PriorityClass != priority)
            {
                process.PriorityClass = priority;
                process.Refresh();
                if (process.PriorityClass != priority)
                    throw new InvalidOperationException("Windows did not retain the requested Roblox priority");
            }
            return null;
        }
        catch (Exception ex)
        {
            denied |= IsAccessDenied(ex);
            return "Priority change failed for process " + process.Id + ": " + ex.Message;
        }
    }

    private static string? SetFullSpeed(Process process, bool keep, ref bool denied)
    {
        PowerThrottlingState state = new PowerThrottlingState
        {
            Version = PowerThrottlingCurrentVersion,
            ControlMask = keep ? ExecutionSpeed : 0u,
            StateMask = 0u,
        };
        try
        {
            if (!SetProcessInformation(process.Handle, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>()))
            {
                int code = Marshal.GetLastWin32Error();
                denied |= code == AccessDenied;
                return "Power throttling change failed for process " + process.Id + " with code " + code;
            }
            return null;
        }
        catch (Exception ex)
        {
            denied |= IsAccessDenied(ex);
            return "Power throttling change failed for process " + process.Id + ": " + ex.Message;
        }
    }

    private static uint GetForegroundProcessId()
    {
        try
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero)
            {
                return 0u;
            }
            GetWindowThreadProcessId(window, out uint processId);
            return processId;
        }
        catch
        {
            return 0u;
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static bool IsExiting(Process process)
    {
        try
        {
            return process.WaitForExit(250);
        }
        catch
        {
            return true;
        }
    }

    private static void Release(Instance instance)
    {
        Process process = instance.Process;
        if (!HasExited(process) && !instance.Hardened)
        {
            List<string> errors = new List<string>(3);
            bool denied = false;
            AddError(errors, SetFullSpeed(process, keep: false, ref denied));
            AddError(errors, SetPriority(process, instance.OriginalPriority, ref denied));
            RobloxProcessOptimizer.SetMemoryPriority(process, low: false);
            if (errors.Count > 0 && !denied && !IsExiting(process))
            {
                foreach (string error in errors)
                {
                    App.Logger.WriteWarning(LogIdent, error);
                }
            }
        }
        process.Dispose();
    }

    private void ReleaseAll()
    {
        foreach (Instance instance in _instances.Values)
        {
            Release(instance);
        }
        _instances.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _cancellationTokenSource.Cancel();
        try
        {
            _loopTask?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "Shutdown failed: " + ex.Message);
        }
        _loopTask = null;
        _cancellationTokenSource.Dispose();
        App.Logger.WriteLine(LogIdent, "TASX optimization stopped");
        GC.SuppressFinalize(this);
    }
}
