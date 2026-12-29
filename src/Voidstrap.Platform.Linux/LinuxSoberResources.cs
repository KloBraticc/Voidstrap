using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Voidstrap.Platform.Linux;

public readonly record struct LinuxSoberScope(string Unit, string CgroupDirectory);

public static partial class LinuxSoberResources
{
	private const string SoberScopePrefix = "app-flatpak-org.vinegarhq.Sober";
	private const string MocktailScopePrefix = "app-flatpak-space.bigrat.mocktail";
	private const string CgroupRoot = "/sys/fs/cgroup";
	private const int CpuSetBytes = 128;
	private const int CommandTimeoutMilliseconds = 5000;

	private const long HostScopeCacheMilliseconds = 5000;

	private static readonly Lazy<string?> Systemctl = new(() => new Voidstrap.Core.SystemProcessService().FindExecutable("systemctl"));

	private static readonly Lazy<string?> FlatpakSpawn = new(() => new Voidstrap.Core.SystemProcessService().FindExecutable("flatpak-spawn"));

	private static readonly Lazy<bool> HostSupport = new(() => RunHost(["sh", "-c", "test -f /sys/fs/cgroup/cgroup.controllers && command -v systemctl >/dev/null && command -v taskset >/dev/null"], out _, 3000));

	private static readonly Lazy<bool> HostTaskset = new(() => RunHost(["sh", "-c", "command -v taskset >/dev/null"], out _, 3000));

	private static int[]? _startupCpus;

	private static readonly object HostScopeSync = new();

	private static LinuxSoberScope? _hostScope;

	private static long _hostScopeCheckedAt = long.MinValue;

	public static bool IsSupported => HostSystem.UsesLinuxHost
		&& (LinuxFlatpakHost.IsSandboxed
			? HostSupport.Value
			: File.Exists(Path.Combine(CgroupRoot, "cgroup.controllers")) && !string.IsNullOrWhiteSpace(Systemctl.Value));

	private static bool IsManagedScopeUnit(string unit) =>
		(unit.StartsWith(SoberScopePrefix, StringComparison.Ordinal) || unit.StartsWith(MocktailScopePrefix, StringComparison.Ordinal))
		&& unit.EndsWith(".scope", StringComparison.Ordinal);

	public static IReadOnlyList<int> GetAllManagedProcessIds()
	{
		HashSet<int> processIds = new(LinuxSoberProcessProbe.GetSandboxProcessIds());
		foreach (int mocktailPid in LinuxMocktailRuntimeProvider.GetMocktailProcessIds())
			processIds.Add(mocktailPid);
		return [.. processIds];
	}

	public static bool TryGetScope(out LinuxSoberScope scope)
	{
		if (LinuxFlatpakHost.IsSandboxed)
			return TryGetHostScope(out scope);

		scope = default;
		foreach (int processId in GetAllManagedProcessIds())
		{
			string? path = ReadUnifiedCgroupPath(processId);
			if (path is null)
				continue;
			string unit = Path.GetFileName(path);
			if (!IsManagedScopeUnit(unit))
				continue;
			scope = new LinuxSoberScope(unit, CgroupRoot + path);
			return Directory.Exists(scope.CgroupDirectory);
		}
		return false;
	}

	private static bool TryGetHostScope(out LinuxSoberScope scope)
	{
		lock (HostScopeSync)
		{
			long now = Environment.TickCount64;
			if (_hostScopeCheckedAt != long.MinValue && now - _hostScopeCheckedAt < HostScopeCacheMilliseconds)
			{
				scope = _hostScope ?? default;
				return _hostScope.HasValue;
			}

			_hostScopeCheckedAt = now;
			_hostScope = null;
			scope = default;
			if (!RunHost(["systemctl", "--user", "list-units", "--type=scope", "--state=running", "--plain", "--no-legend", "--no-pager", SoberScopePrefix + "*", MocktailScopePrefix + "*"], out string units))
				return false;

			foreach (string line in units.Split('\n'))
			{
				string unit = line.Trim().Split(' ', 2)[0];
				if (!IsManagedScopeUnit(unit))
					continue;
				if (!RunHost(["systemctl", "--user", "show", "--property=ControlGroup", "--value", unit], out string group))
					continue;
				group = group.Trim();
				if (!group.StartsWith('/'))
					continue;
				scope = new LinuxSoberScope(unit, CgroupRoot + group);
				_hostScope = scope;
				return true;
			}

			return false;
		}
	}

	private static bool RunHost(IReadOnlyList<string> arguments, out string output, int timeoutMilliseconds = CommandTimeoutMilliseconds)
	{
		output = "";
		string? spawn = FlatpakSpawn.Value;
		if (string.IsNullOrWhiteSpace(spawn))
			return false;

		ProcessStartInfo startInfo = new(spawn)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		startInfo.ArgumentList.Add("--host");
		startInfo.ArgumentList.Add("--directory=/");
		foreach (string argument in arguments)
			startInfo.ArgumentList.Add(argument);

		try
		{
			using Process? process = Process.Start(startInfo);
			if (process is null)
				return false;
			Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
			Task<string> standardError = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit(timeoutMilliseconds))
			{
				try
				{
					process.Kill();
				}
				catch (InvalidOperationException)
				{
				}
				output = "the host command did not answer in time";
				return false;
			}
			if (process.ExitCode == 0)
			{
				output = standardOutput.Wait(1000) ? standardOutput.Result : "";
				return true;
			}
			output = standardError.Wait(1000) ? standardError.Result.Trim() : "";
			return false;
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
		{
			output = ex.Message;
			return false;
		}
	}

	public static bool HasProcesses(LinuxSoberScope scope)
	{
		if (LinuxFlatpakHost.IsSandboxed || string.IsNullOrWhiteSpace(scope.CgroupDirectory))
			return false;
		try
		{
			return File.ReadLines(Path.Combine(scope.CgroupDirectory, "cgroup.procs")).Any();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	public static IReadOnlyList<int> GetProcessIds(LinuxSoberScope scope)
	{
		if (!LinuxFlatpakHost.IsSandboxed)
		{
			if (!string.IsNullOrWhiteSpace(scope.CgroupDirectory))
			{
				try
				{
					string procsFile = Path.Combine(scope.CgroupDirectory, "cgroup.procs");
					if (File.Exists(procsFile))
					{
						List<int> scoped = [];
						foreach (string line in File.ReadLines(procsFile))
						{
							if (int.TryParse(line.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
								scoped.Add(pid);
						}
						if (scoped.Count > 0)
							return scoped;
					}
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}
			return GetAllManagedProcessIds();
		}

		List<int> processIds = [];
		if (RunHost(["cat", Path.Combine(scope.CgroupDirectory, "cgroup.procs")], out string output))
		{
			foreach (string line in output.Split('\n'))
			{
				if (int.TryParse(line.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int processId))
					processIds.Add(processId);
			}
		}
		return processIds;
	}

	public static bool TrySetBestEffortIoPriority(IReadOnlyList<int> processIds, int priority = 0)
	{
		if (!HostSystem.UsesLinuxHost || processIds.Count == 0)
			return false;
		int clamped = Math.Clamp(priority, 0, 7);
		bool applied = false;
		foreach (int pid in processIds)
		{
			if (pid <= 0)
				continue;
			string[] args = ["-c", "2", "-n", clamped.ToString(CultureInfo.InvariantCulture), "-p", pid.ToString(CultureInfo.InvariantCulture)];
			if (LinuxFlatpakHost.IsSandboxed)
			{
				if (RunHost(["ionice", .. args], out _, 1500))
					applied = true;
			}
			else
			{
				try
				{
					string? ionice = new Voidstrap.Core.SystemProcessService().FindExecutable("ionice");
					if (string.IsNullOrWhiteSpace(ionice))
						return false;
					ProcessStartInfo startInfo = new(ionice)
					{
						UseShellExecute = false,
						CreateNoWindow = true,
						RedirectStandardOutput = true,
						RedirectStandardError = true
					};
					foreach (string arg in args)
						startInfo.ArgumentList.Add(arg);
					using Process? process = Process.Start(startInfo);
					if (process is not null && process.WaitForExit(1500) && process.ExitCode == 0)
						applied = true;
				}
				catch (Exception)
				{
				}
			}
		}
		return applied;
	}

	private static string FormatMask(byte[] mask)
	{
		StringBuilder builder = new();
		for (int index = mask.Length - 1; index >= 0; index--)
			builder.Append(mask[index].ToString("x2", CultureInfo.InvariantCulture));
		string hex = builder.ToString().TrimStart('0');
		return hex.Length == 0 ? "0" : hex;
	}

	private static byte[]? ParseMask(string hex)
	{
		hex = hex.Replace(",", "", StringComparison.Ordinal).Trim();
		if (hex.Length == 0 || hex.Length > CpuSetBytes * 2)
			return null;
		if (hex.Length % 2 == 1)
			hex = "0" + hex;
		byte[] mask = new byte[CpuSetBytes];
		for (int index = 0; index < hex.Length / 2; index++)
		{
			if (!byte.TryParse(hex.AsSpan(hex.Length - (index + 1) * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
				return null;
			mask[index] = value;
		}
		return mask;
	}

	public static bool TrySetProperties(LinuxSoberScope scope, IReadOnlyList<string> assignments, out string error)
	{
		error = "";
		if (LinuxFlatpakHost.IsSandboxed)
		{
			if (assignments.Count == 0)
			{
				error = "no properties were requested";
				return false;
			}
			List<string> hostArguments = ["systemctl", "--user", "set-property", "--runtime", scope.Unit, .. assignments];
			if (RunHost(hostArguments, out string output))
				return true;
			error = output.Length == 0 ? "systemctl failed on the host" : output;
			return false;
		}

		string? systemctl = Systemctl.Value;
		if (string.IsNullOrWhiteSpace(systemctl) || assignments.Count == 0)
		{
			error = "systemctl is unavailable";
			return false;
		}

		ProcessStartInfo startInfo = new(systemctl)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		startInfo.ArgumentList.Add("--user");
		startInfo.ArgumentList.Add("set-property");
		startInfo.ArgumentList.Add("--runtime");
		startInfo.ArgumentList.Add(scope.Unit);
		foreach (string assignment in assignments)
			startInfo.ArgumentList.Add(assignment);

		try
		{
			using Process? process = Process.Start(startInfo);
			if (process is null)
			{
				error = "systemctl could not start";
				return false;
			}
			Task<string> errorText = process.StandardError.ReadToEndAsync();
			_ = process.StandardOutput.ReadToEndAsync();
			if (!process.WaitForExit(CommandTimeoutMilliseconds))
			{
				try
				{
					process.Kill();
				}
				catch (InvalidOperationException)
				{
				}
				error = "systemctl did not answer in time";
				return false;
			}
			if (process.ExitCode == 0)
				return true;
			error = errorText.Wait(1000) ? errorText.Result.Trim() : "systemctl failed";
			return false;
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
		{
			error = ex.Message;
			return false;
		}
	}

	public static byte[]? TryReadAffinity(int processId)
	{
		if (LinuxFlatpakHost.IsSandboxed)
		{
			if (!RunHost(["taskset", "-p", processId.ToString(CultureInfo.InvariantCulture)], out string output))
				return null;
			int separator = output.LastIndexOf(':');
			return separator < 0 ? null : ParseMask(output[(separator + 1)..]);
		}

		byte[] mask = new byte[CpuSetBytes];
		return sched_getaffinity(processId, (nuint)mask.Length, mask) == 0 ? mask : null;
	}

	public static byte[] CreateAffinity(IEnumerable<int> cpus)
	{
		byte[] mask = new byte[CpuSetBytes];
		foreach (int cpu in cpus)
		{
			if (cpu >= 0 && cpu < CpuSetBytes * 8)
				mask[cpu / 8] |= (byte)(1 << (cpu % 8));
		}
		return mask;
	}

	public static void CaptureStartupAffinity()
	{
		int[] cpus = ReadOwnAffinity();
		if (cpus.Length > 0)
			Interlocked.CompareExchange(ref _startupCpus, cpus, null);
	}

	public static bool TryGetLaunchCpuList(out string cpuList)
	{
		cpuList = "";
		if (!HostSystem.UsesLinuxHost)
			return false;
		CaptureStartupAffinity();
		int[]? startup = _startupCpus;
		if (startup is null || LinuxFlatpakHost.IsSandboxed && !HostTaskset.Value)
			return false;
		cpuList = string.Join(',', startup);
		return true;
	}

	private static int[] ReadOwnAffinity()
	{
		byte[] mask = new byte[CpuSetBytes];
		if (sched_getaffinity(0, (nuint)mask.Length, mask) != 0)
			return [];
		return Enumerable.Range(0, CpuSetBytes * 8).Where(cpu => (mask[cpu / 8] & (1 << (cpu % 8))) != 0).ToArray();
	}

	public static int ApplyAffinity(IReadOnlyList<int> processIds, byte[] mask)
	{
		if (LinuxFlatpakHost.IsSandboxed)
		{
			if (processIds.Count == 0)
				return 0;
			List<string> hostArguments = ["sh", "-c", "m=$1; shift; n=0; for p in \"$@\"; do if taskset -a -p \"$m\" \"$p\" >/dev/null 2>&1; then n=$((n + $(ls /proc/$p/task | wc -l))); fi; done; echo $n", "sh", FormatMask(mask)];
			foreach (int processId in processIds)
				hostArguments.Add(processId.ToString(CultureInfo.InvariantCulture));
			return RunHost(hostArguments, out string output)
				&& int.TryParse(output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int threads)
				? threads
				: 0;
		}

		int applied = 0;
		foreach (int processId in processIds)
		{
			IEnumerable<string> threads;
			try
			{
				threads = Directory.EnumerateDirectories("/proc/" + processId.ToString(CultureInfo.InvariantCulture) + "/task");
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				continue;
			}

			foreach (string thread in threads)
			{
				if (int.TryParse(Path.GetFileName(thread), NumberStyles.None, CultureInfo.InvariantCulture, out int threadId)
					&& sched_setaffinity(threadId, (nuint)mask.Length, mask) == 0)
					applied++;
			}
		}
		return applied;
	}

	public static long ReadMemoryCurrent(LinuxSoberScope scope)
	{
		if (LinuxFlatpakHost.IsSandboxed)
		{
			return RunHost(["cat", Path.Combine(scope.CgroupDirectory, "memory.current")], out string output)
				&& long.TryParse(output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long hostBytes)
				? hostBytes
				: 0;
		}

		try
		{
			return long.TryParse(File.ReadAllText(Path.Combine(scope.CgroupDirectory, "memory.current")).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long bytes)
				? bytes
				: 0;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return 0;
		}
	}

	public static bool TryReclaimMemory(LinuxSoberScope scope, long bytes)
	{
		if (bytes <= 0)
			return false;
		if (LinuxFlatpakHost.IsSandboxed)
			return RunHost(["sh", "-c", "printf '%s' \"$1\" > \"$2\"", "sh", bytes.ToString(CultureInfo.InvariantCulture), Path.Combine(scope.CgroupDirectory, "memory.reclaim")], out _);
		try
		{
			File.WriteAllText(Path.Combine(scope.CgroupDirectory, "memory.reclaim"), bytes.ToString(CultureInfo.InvariantCulture));
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	private static string? ReadUnifiedCgroupPath(int processId)
	{
		try
		{
			foreach (string line in File.ReadLines("/proc/" + processId.ToString(CultureInfo.InvariantCulture) + "/cgroup"))
			{
				if (line.StartsWith("0::", StringComparison.Ordinal))
					return line[3..].Trim();
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}
		return null;
	}

	[LibraryImport("libc", SetLastError = true)]
	private static partial int sched_setaffinity(int pid, nuint cpusetsize, byte[] mask);

	[LibraryImport("libc", SetLastError = true)]
	private static partial int sched_getaffinity(int pid, nuint cpusetsize, byte[] mask);
}
