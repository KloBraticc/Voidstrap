using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Core;
using Voidstrap.Extensions;
using Voidstrap.Models.Persistable;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

internal sealed class LinuxRobloxResourceOptimizer : IDisposable
{
    private const string LogIdent = "LinuxResourceOptimizer";

    private const int PollIntervalMs = 2000;

    private const int TrimAfterUnfocusedMs = 60000;

    private const int DefaultWeight = 100;

    private const string NoMemoryLimit = "infinity";

    private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();

    private Task? _loopTask;

    private int _started;

    private bool _disposed;

    private LinuxSoberScope? _scope;

    private int? _appliedWeight;

    private int? _appliedIoWeight;

    private string? _appliedMemoryHigh;

    private string? _appliedCpus;

    private byte[]? _originalAffinity;

    private long _unfocusedSince;

    private bool _foregroundLimitExplained;

    private bool _trimmed;

    private bool _ioPriorityApplied;

    private string? _lastFailure;

    public static bool ShouldRun(AppSettings? settings)
    {
        return Platform.UsesLinuxHost
            && settings != null
            && LinuxSoberResources.IsSupported
            && (
                settings.TasxOptimization
                || RobloxProcessOptimizer.ShouldRun(settings)
                || MocktailPerformanceEngine.IsPowerBoostActiveForMocktail(settings)
            );
    }

    public void Start()
    {
        if (_disposed || Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }
        _loopTask = Task.Run(() => RunAsync(_cancellation.SafeToken()));
    }

    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                Apply();
                await Task.Delay(PollIntervalMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The Linux resource optimizer stopped: " + ex.Message);
        }
        finally
        {
            Restore();
        }
    }

    private void Apply()
    {
        AppSettings settings = App.Settings.Prop;
        bool mocktailPowerBoost = MocktailPerformanceEngine.IsPowerBoostActiveForMocktail(settings);
        LinuxSoberScope scope = _scope ?? default;
        if (!LinuxSoberResources.HasProcesses(scope) && !LinuxSoberResources.TryGetScope(out scope))
        {
            _scope = null;
            IReadOnlyList<int> directPids = LinuxMocktailRuntimeProvider.GetMocktailProcessIds();
            if (directPids.Count > 0)
            {
                ApplyCpuLimitForProcesses(settings, directPids);
                if (mocktailPowerBoost && !_ioPriorityApplied)
                {
                    if (LinuxSoberResources.TrySetBestEffortIoPriority(directPids, 0))
                    {
                        _ioPriorityApplied = true;
                        App.Logger.WriteLine(LogIdent, "Raised Mocktail I/O priority to best effort level 0");
                    }
                }
                return;
            }
            ResetApplied();
            return;
        }
        if (_scope != scope)
        {
            _scope = scope;
            ResetApplied();
        }

        bool focused = IsFocused();
        int weight = ResolveWeight(settings, focused, mocktailPowerBoost);
        int ioWeight = mocktailPowerBoost && focused ? 500 : DefaultWeight;
        string memoryHigh =
            settings.RobloxMemoryLimitEnabled && !focused ? RobloxMemoryLimit.Clamp(settings.RobloxMemoryLimitMb) + "M" : NoMemoryLimit;
        if (settings.RobloxMemoryLimitEnabled && focused && !_foregroundLimitExplained)
        {
            _foregroundLimitExplained = true;
            App.Logger.WriteLine(
                LogIdent,
                "The Roblox memory limit only applies while Roblox is in the background, a Linux memory cap makes the kernel stall the game when it gets close"
            );
        }
        List<string> assignments = new List<string>();
        if (_appliedWeight != weight)
        {
            assignments.Add("CPUWeight=" + weight);
        }
        if (_appliedIoWeight != ioWeight)
        {
            assignments.Add("IOWeight=" + ioWeight);
        }
        if (_appliedMemoryHigh != memoryHigh)
        {
            assignments.Add("MemoryHigh=" + memoryHigh);
        }
        if (assignments.Count > 0)
        {
            if (LinuxSoberResources.TrySetProperties(scope, assignments, out string error))
            {
                if (_appliedWeight != weight)
                {
                    App.Logger.WriteLine(
                        LogIdent,
                        "Roblox CPU share set to " + weight + (focused ? " while Roblox is focused" : " while Roblox is unfocused")
                    );
                }
                if (_appliedIoWeight != ioWeight && ioWeight != DefaultWeight)
                {
                    App.Logger.WriteLine(LogIdent, "Roblox I/O share boosted to " + ioWeight + " while focused");
                }
                if (_appliedMemoryHigh != memoryHigh)
                {
                    App.Logger.WriteLine(
                        LogIdent,
                        memoryHigh == NoMemoryLimit ? "Roblox memory limit removed" : "Roblox memory limit set to " + memoryHigh + "B"
                    );
                }
                _appliedWeight = weight;
                _appliedIoWeight = ioWeight;
                _appliedMemoryHigh = memoryHigh;
                _lastFailure = null;
            }
            else if (_lastFailure != error)
            {
                _lastFailure = error;
                App.Logger.WriteWarning(LogIdent, "Roblox resource controls could not be applied: " + error);
            }
        }
        IReadOnlyList<int> scopePids = LinuxSoberResources.GetProcessIds(scope);
        if (mocktailPowerBoost && !_ioPriorityApplied && scopePids.Count > 0)
        {
            if (LinuxSoberResources.TrySetBestEffortIoPriority(scopePids, 0))
            {
                _ioPriorityApplied = true;
                App.Logger.WriteLine(LogIdent, "Raised Mocktail I/O priority to best effort level 0");
            }
        }
        ApplyCpuLimitForProcesses(settings, scopePids);
        ApplyTrim(settings, focused, scope);
    }

    private void ApplyCpuLimitForProcesses(AppSettings settings, IReadOnlyList<int> processIds)
    {
        int? limit = RobloxProcessOptimizer.GetCpuLimit(settings.SelectedCpuPriority);
        if (limit.HasValue)
        {
            IReadOnlyList<int> cpus = CpuTopology.Select(limit.Value);
            if (_originalAffinity == null && processIds.Count > 0)
            {
                _originalAffinity = LinuxSoberResources.TryReadAffinity(processIds[0]);
            }
            int threads = LinuxSoberResources.ApplyAffinity(processIds, LinuxSoberResources.CreateAffinity(cpus));
            string applied = string.Join(", ", cpus);
            if (_appliedCpus != applied)
            {
                _appliedCpus = applied;
                App.Logger.WriteLine(
                    LogIdent,
                    "Roblox CPU limit set to "
                        + cpus.Count
                        + " logical processors, CPUs "
                        + applied
                        + ", across "
                        + threads
                        + " Roblox threads"
                );
            }
            return;
        }
        if (_appliedCpus != null)
        {
            RestoreAffinity(processIds);
            _appliedCpus = null;
            App.Logger.WriteLine(LogIdent, "Roblox CPU limit removed");
        }
    }

    private void ApplyTrim(AppSettings settings, bool focused, LinuxSoberScope scope)
    {
        if (!settings.MultiAccount || focused)
        {
            _unfocusedSince = 0;
            _trimmed = false;
            return;
        }
        long now = Environment.TickCount64;
        if (_unfocusedSince == 0)
        {
            _unfocusedSince = now;
            return;
        }
        if (_trimmed || now - _unfocusedSince < TrimAfterUnfocusedMs)
        {
            return;
        }
        _trimmed = true;
        long before = LinuxSoberResources.ReadMemoryCurrent(scope);
        LinuxSoberResources.TryReclaimMemory(scope, before / 4);
        long after = LinuxSoberResources.ReadMemoryCurrent(scope);
        App.Logger.WriteLine(LogIdent, "Released " + Math.Max(0, before - after) / 1048576 + " MB from Roblox after it stayed unfocused");
    }

    private void RestoreAffinity(IReadOnlyList<int> processIds)
    {
        LinuxSoberResources.ApplyAffinity(processIds, _originalAffinity ?? LinuxSoberResources.CreateAffinity(CpuTopology.OnlineCpus));
        _originalAffinity = null;
    }

    private void Restore()
    {
        if (!LinuxSoberResources.TryGetScope(out LinuxSoberScope scope) || _scope != scope)
        {
            if (_appliedCpus != null)
            {
                IReadOnlyList<int> directPids = LinuxMocktailRuntimeProvider.GetMocktailProcessIds();
                if (directPids.Count > 0)
                    RestoreAffinity(directPids);
            }
            ResetApplied();
            return;
        }
        List<string> assignments = new List<string>();
        if (_appliedWeight.HasValue && _appliedWeight != DefaultWeight)
        {
            assignments.Add("CPUWeight=" + DefaultWeight);
        }
        if (_appliedIoWeight.HasValue && _appliedIoWeight != DefaultWeight)
        {
            assignments.Add("IOWeight=" + DefaultWeight);
        }
        if (_appliedMemoryHigh != null && _appliedMemoryHigh != NoMemoryLimit)
        {
            assignments.Add("MemoryHigh=" + NoMemoryLimit);
        }
        if (assignments.Count > 0 && !LinuxSoberResources.TrySetProperties(scope, assignments, out string error))
        {
            App.Logger.WriteWarning(LogIdent, "Roblox resource controls could not be restored: " + error);
        }
        if (_appliedCpus != null)
        {
            RestoreAffinity(LinuxSoberResources.GetProcessIds(scope));
        }
        ResetApplied();
    }

    private void ResetApplied()
    {
        _appliedWeight = null;
        _appliedIoWeight = null;
        _appliedMemoryHigh = null;
        _appliedCpus = null;
        _originalAffinity = null;
        _unfocusedSince = 0;
        _trimmed = false;
        _ioPriorityApplied = false;
    }

    private static bool IsFocused()
    {
        LinuxWindowGeometry geometry = LinuxWindowInterop.FindRuntimeWindow();
        return !geometry.Valid || geometry.Focused;
    }

    private static int ResolveWeight(AppSettings settings, bool focused, bool mocktailPowerBoost)
    {
        if (mocktailPowerBoost && focused)
            return 500;
        return RobloxProcessOptimizer.ResolveRuntimePriority(settings, focused) switch
        {
            ProcessPriorityClass.Idle => 10,
            ProcessPriorityClass.BelowNormal => 50,
            ProcessPriorityClass.AboveNormal => 200,
            ProcessPriorityClass.High => 400,
            ProcessPriorityClass.RealTime => 400,
            _ => DefaultWeight,
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _cancellation.Cancel();
        try
        {
            _loopTask?.Wait(3000);
        }
        catch (AggregateException) { }
        _cancellation.Dispose();
        GC.SuppressFinalize(this);
    }
}
