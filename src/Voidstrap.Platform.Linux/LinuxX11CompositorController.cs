using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public enum LinuxX11CompositorMode
{
	Off = 0,
	PerWindowBypass = 1,
	DisableWhilePlaying = 2
}

public static partial class LinuxX11CompositorController
{
	private const string X11 = "libX11.so.6";
	private const nint CardinalPropertyType = 6;
	private const int ReplacePropertyMode = 0;
	private const int PollIntervalMs = 600;
	private const int CommandTimeoutMs = 3000;

	private static readonly string[] StandaloneCompositors = ["picom", "compton", "xcompmgr"];
	private static readonly string[] QdBusCandidates = ["qdbus6", "qdbus-qt5", "qdbus"];
	private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
	private static readonly object Gate = new();

	private sealed record RestoreRecord(
		string Kind,
		string? Command,
		string[]? Arguments,
		string? WorkingDirectory,
		string? PreviousValue);

	private static bool _sessionActive;
	private static RestoreRecord? _activeRestore;
	private static CancellationTokenSource? _watcherCts;
	private static readonly HashSet<nint> BypassedWindows = new();

	public static bool IsWaylandSession() =>
		string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
		|| !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

	public static bool HasX11Display() =>
		!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));

	public static void BeginSession(LinuxX11CompositorMode mode, Action<string>? log = null)
	{
		if (!HostSystem.UsesLinuxHost || mode == LinuxX11CompositorMode.Off)
			return;

		lock (Gate)
		{
			if (_sessionActive)
				return;
			_sessionActive = true;
			_activeRestore = null;
			BypassedWindows.Clear();
		}

		bool startPerWindowBypass = mode == LinuxX11CompositorMode.PerWindowBypass;

		if (mode == LinuxX11CompositorMode.DisableWhilePlaying)
		{
			if (IsWaylandSession())
			{
				log?.Invoke("Wayland session detected, falling back to per window compositor bypass for X11 Roblox windows");
				startPerWindowBypass = true;
			}
			else if (!HasX11Display())
			{
				log?.Invoke("No X11 display was detected, skipping compositor control");
				lock (Gate)
					_sessionActive = false;
				return;
			}
			else if (!LinuxWindowInterop.HasActiveX11Compositor)
			{
				log?.Invoke("No active X11 compositor was detected, nothing to disable");
			}
			else
			{
				RestoreRecord? restore = TryDisableActiveCompositor(log, out bool alsoBypassPerWindow);
				if (restore is not null)
				{
					lock (Gate)
						_activeRestore = restore;
					SaveRestoreRecord(restore, log);
					if (alsoBypassPerWindow)
						startPerWindowBypass = true;
				}
				else
				{
					log?.Invoke("Active X11 compositor does not support global suspend, falling back to per window bypass");
					startPerWindowBypass = true;
				}
			}
		}

		if (startPerWindowBypass)
		{
			if (!HasX11Display() || !LinuxWindowInterop.IsAvailable)
			{
				log?.Invoke("X11 window interop is unavailable for per window compositor bypass");
				return;
			}

			CancellationTokenSource cts = new();
			lock (Gate)
				_watcherCts = cts;
			log?.Invoke("Per window X11 compositor bypass enabled for Roblox windows");
			_ = Task.Run(() => RunPerWindowBypassLoopAsync(cts.Token, log));
		}
	}

	public static void EndSession(Action<string>? log = null)
	{
		CancellationTokenSource? cts;
		RestoreRecord? restore;
		nint[] windowsToClear;

		lock (Gate)
		{
			if (!_sessionActive && _activeRestore is null && _watcherCts is null)
				return;
			_sessionActive = false;
			cts = _watcherCts;
			_watcherCts = null;
			restore = _activeRestore;
			_activeRestore = null;
			windowsToClear = BypassedWindows.ToArray();
			BypassedWindows.Clear();
		}

		if (cts is not null)
		{
			try
			{
				cts.Cancel();
			}
			catch (ObjectDisposedException)
			{
			}
			cts.Dispose();
		}

		if (windowsToClear.Length > 0 && LinuxWindowInterop.IsAvailable)
		{
			foreach (nint window in windowsToClear)
				_ = TrySetBypassCompositor(window, -1);
		}

		if (restore is not null)
		{
			RestoreCompositor(restore, log);
			DeleteRestoreRecord();
		}
	}

	public static void RestoreInterruptedSession(Action<string>? log = null)
	{
		if (!HostSystem.UsesLinuxHost)
			return;

		string path = GetRestoreRecordPath();
		if (!File.Exists(path))
			return;

		if (LinuxMocktailRuntimeProvider.IsMocktailRunningNow()
			|| LinuxSoberProcessProbe.GetSandboxProcessIds().Count > 0)
			return;

		RestoreRecord? record = LoadRestoreRecord(path);
		if (record is not null)
		{
			log?.Invoke("Restoring X11 compositor from a previous interrupted session");
			RestoreCompositor(record, log);
		}
		DeleteRestoreRecord();
	}

	public static bool TrySetBypassCompositor(nint window, int value)
	{
		if (!HostSystem.UsesLinuxHost || window == 0 || !LinuxWindowInterop.IsAvailable)
			return false;

		nint display = 0;
		try
		{
			display = XOpenDisplay(0);
			if (display == 0)
				return false;

			nint atom = XInternAtom(display, "_NET_WM_BYPASS_COMPOSITOR", false);
			if (atom == 0)
				return false;

			if (value < 0)
			{
				_ = XDeleteProperty(display, window, atom);
			}
			else
			{
				nint[] data = [unchecked((nint)value)];
				_ = XChangeProperty(display, window, atom, CardinalPropertyType, 32, ReplacePropertyMode, data, 1);
			}

			_ = XFlush(display);
			return true;
		}
		catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
		{
			return false;
		}
		finally
		{
			if (display != 0)
			{
				try
				{
					_ = XCloseDisplay(display);
				}
				catch (Exception)
				{
				}
			}
		}
	}

	private static async Task RunPerWindowBypassLoopAsync(CancellationToken token, Action<string>? log)
	{
		try
		{
			while (!token.IsCancellationRequested)
			{
				ApplyPerWindowBypassOnce(log);
				await Task.Delay(PollIntervalMs, token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			log?.Invoke("Per window compositor bypass watcher stopped: " + ex.Message);
		}
	}

	private static void ApplyPerWindowBypassOnce(Action<string>? log)
	{
		IReadOnlyList<nint> windows = LinuxWindowInterop.FindRuntimeWindows();
		if (windows.Count == 0)
			return;

		foreach (nint window in windows)
		{
			bool alreadyApplied;
			lock (Gate)
				alreadyApplied = BypassedWindows.Contains(window);

			if (alreadyApplied)
				continue;

			if (TrySetBypassCompositor(window, 1))
			{
				lock (Gate)
					BypassedWindows.Add(window);
				log?.Invoke("Enabled per window X11 compositor bypass on Roblox window 0x" + window.ToString("x", CultureInfo.InvariantCulture));
			}
		}
	}

	private static RestoreRecord? TryDisableActiveCompositor(Action<string>? log, out bool alsoBypassPerWindow)
	{
		alsoBypassPerWindow = false;
		SystemProcessService processes = new();

		if (TrySuspendKWin(processes, out string? qdbusTool))
		{
			log?.Invoke("Suspended KWin X11 compositor while Roblox runs");
			return new RestoreRecord("kwin", qdbusTool, null, null, null);
		}

		if (TryToggleXfwm4(processes, enable: false, out bool wasXfwmEnabled) && wasXfwmEnabled)
		{
			log?.Invoke("Disabled Xfwm4 X11 compositor while Roblox runs");
			return new RestoreRecord("xfwm4", null, null, null, "true");
		}

		if (TryToggleMarco(processes, enable: false, out bool wasMarcoEnabled) && wasMarcoEnabled)
		{
			log?.Invoke("Disabled Marco X11 compositor while Roblox runs");
			return new RestoreRecord("marco", null, null, null, "true");
		}

		if (TryStopStandaloneCompositor(processes, out RestoreRecord? standaloneRecord, log))
			return standaloneRecord;

		if (TryToggleMuffinUnredirect(processes, enable: true, out bool wasUnredirectEnabled))
		{
			alsoBypassPerWindow = true;
			if (!wasUnredirectEnabled)
			{
				log?.Invoke("Enabled Cinnamon Muffin fullscreen unredirection and per window bypass while Roblox runs");
				return new RestoreRecord("muffin-unredirect", null, null, null, "false");
			}
			log?.Invoke("Cinnamon Muffin fullscreen unredirection is already enabled, applying per window bypass");
			return null;
		}

		return null;
	}

	private static void RestoreCompositor(RestoreRecord record, Action<string>? log)
	{
		SystemProcessService processes = new();
		try
		{
			switch (record.Kind)
			{
				case "kwin":
					if (TryResumeKWin(processes, record.Command))
						log?.Invoke("Resumed KWin X11 compositor after Roblox exited");
					else
						log?.Invoke("Could not resume KWin X11 compositor");
					break;

				case "xfwm4":
					if (RunHostSucceeded(processes, "xfconf-query", ["-c", "xfwm4", "-p", "/general/use_compositing", "-s", "true"]))
						log?.Invoke("Restored Xfwm4 X11 compositor after Roblox exited");
					else
						log?.Invoke("Could not restore Xfwm4 X11 compositor");
					break;

				case "marco":
					if (RunHostSucceeded(processes, "gsettings", ["set", "org.mate.Marco.general", "compositing-manager", "true"]))
						log?.Invoke("Restored Marco X11 compositor after Roblox exited");
					else
						log?.Invoke("Could not restore Marco X11 compositor");
					break;

				case "muffin-unredirect":
					string restoreValue = string.Equals(record.PreviousValue, "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
					if (RunHostSucceeded(processes, "gsettings", ["set", "org.cinnamon.muffin", "unredirect-fullscreen-windows", restoreValue]))
						log?.Invoke("Restored Cinnamon Muffin unredirect setting after Roblox exited");
					break;

				case "standalone":
					if (!string.IsNullOrWhiteSpace(record.Command))
						TryRespawnStandaloneCompositor(processes, record.Command, record.Arguments ?? [], record.WorkingDirectory, log);
					break;
			}
		}
		catch (Exception ex)
		{
			log?.Invoke("Could not restore X11 compositor: " + ex.Message);
		}
	}

	private static bool TrySuspendKWin(SystemProcessService processes, out string? qdbusTool)
	{
		qdbusTool = FindHostTool(processes, QdBusCandidates);
		if (qdbusTool is not null)
		{
			string? active = RunHostOutput(processes, qdbusTool, ["org.kde.KWin", "/Compositor", "active"]);
			if (string.Equals(active?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
				&& RunHostSucceeded(processes, qdbusTool, ["org.kde.KWin", "/Compositor", "suspend"]))
				return true;
		}

		if (HostCommandExists(processes, "dbus-send"))
		{
			string? reply = RunHostOutput(
				processes,
				"dbus-send",
				[
					"--session",
					"--print-reply",
					"--dest=org.kde.KWin",
					"/Compositor",
					"org.freedesktop.DBus.Properties.Get",
					"string:org.kde.kwin.Compositing",
					"string:active"
				]
			);
			if (reply is not null
				&& reply.Contains("boolean true", StringComparison.OrdinalIgnoreCase)
				&& RunHostSucceeded(
					processes,
					"dbus-send",
					["--session", "--type=method_call", "--dest=org.kde.KWin", "/Compositor", "org.kde.kwin.Compositing.suspend"]))
			{
				qdbusTool = "dbus-send";
				return true;
			}
		}

		qdbusTool = null;
		return false;
	}

	private static bool TryResumeKWin(SystemProcessService processes, string? preferredTool)
	{
		if (!string.IsNullOrWhiteSpace(preferredTool)
			&& !string.Equals(preferredTool, "dbus-send", StringComparison.Ordinal)
			&& RunHostSucceeded(processes, preferredTool, ["org.kde.KWin", "/Compositor", "resume"]))
			return true;

		string? tool = FindHostTool(processes, QdBusCandidates);
		if (tool is not null && RunHostSucceeded(processes, tool, ["org.kde.KWin", "/Compositor", "resume"]))
			return true;

		return HostCommandExists(processes, "dbus-send")
			&& RunHostSucceeded(
				processes,
				"dbus-send",
				["--session", "--type=method_call", "--dest=org.kde.KWin", "/Compositor", "org.kde.kwin.Compositing.resume"]);
	}

	private static bool TryToggleXfwm4(SystemProcessService processes, bool enable, out bool wasEnabled)
	{
		wasEnabled = false;
		if (!HostCommandExists(processes, "xfconf-query"))
			return false;

		string? current = RunHostOutput(processes, "xfconf-query", ["-c", "xfwm4", "-p", "/general/use_compositing"]);
		if (!string.Equals(current?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
			return false;

		wasEnabled = true;
		return RunHostSucceeded(processes, "xfconf-query", ["-c", "xfwm4", "-p", "/general/use_compositing", "-s", enable ? "true" : "false"]);
	}

	private static bool TryToggleMarco(SystemProcessService processes, bool enable, out bool wasEnabled)
	{
		wasEnabled = false;
		if (!HostCommandExists(processes, "gsettings"))
			return false;

		string? current = RunHostOutput(processes, "gsettings", ["get", "org.mate.Marco.general", "compositing-manager"]);
		if (!string.Equals(current?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
			return false;

		wasEnabled = true;
		return RunHostSucceeded(processes, "gsettings", ["set", "org.mate.Marco.general", "compositing-manager", enable ? "true" : "false"]);
	}

	private static bool TryToggleMuffinUnredirect(SystemProcessService processes, bool enable, out bool wasEnabled)
	{
		wasEnabled = false;
		if (!HostCommandExists(processes, "gsettings"))
			return false;

		string? current = RunHostOutput(processes, "gsettings", ["get", "org.cinnamon.muffin", "unredirect-fullscreen-windows"]);
		if (current is null)
			return false;

		string trimmed = current.Trim();
		if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
		{
			wasEnabled = true;
			return true;
		}
		if (!string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
			return false;

		return RunHostSucceeded(processes, "gsettings", ["set", "org.cinnamon.muffin", "unredirect-fullscreen-windows", enable ? "true" : "false"]);
	}

	private static bool TryStopStandaloneCompositor(SystemProcessService processes, out RestoreRecord? restore, Action<string>? log)
	{
		restore = null;
		(int Pid, string Name, string Executable, string[] Arguments, string? Cwd)? running = FindRunningStandaloneCompositor();
		if (running is null)
			return false;

		bool stopped = RunHostSucceeded(processes, "kill", ["-TERM", running.Value.Pid.ToString(CultureInfo.InvariantCulture)]);
		if (!stopped)
			return false;

		long deadline = Environment.TickCount64 + 1500;
		while (Environment.TickCount64 < deadline && ProcessExists(running.Value.Pid))
			Thread.Sleep(50);

		restore = new RestoreRecord("standalone", running.Value.Executable, running.Value.Arguments, running.Value.Cwd, running.Value.Name);
		log?.Invoke("Stopped standalone X11 compositor " + running.Value.Name + " while Roblox runs");
		return true;
	}

	private static void TryRespawnStandaloneCompositor(
		SystemProcessService processes,
		string executable,
		string[] arguments,
		string? workingDirectory,
		Action<string>? log)
	{
		if (FindRunningStandaloneCompositor() is not null)
		{
			log?.Invoke("Standalone X11 compositor is already running, skipping respawn");
			return;
		}

		if (!LinuxFlatpakHost.TryCreateHostCommand(processes, executable, arguments, out ProcessCommand command, captureOutput: false))
		{
			log?.Invoke("Could not locate standalone X11 compositor executable " + executable);
			return;
		}

		ProcessStartInfo startInfo = new()
		{
			FileName = command.FileName,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = false,
			RedirectStandardOutput = false,
			RedirectStandardError = false
		};
		if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
			startInfo.WorkingDirectory = workingDirectory;
		foreach (string arg in command.Arguments)
			startInfo.ArgumentList.Add(arg);

		using Process? launched = Process.Start(startInfo);
		if (launched is not null)
			log?.Invoke("Restarted standalone X11 compositor " + Path.GetFileName(executable) + " after Roblox exited");
		else
			log?.Invoke("Could not restart standalone X11 compositor " + Path.GetFileName(executable));
	}

	private static bool ProcessExists(int processId)
	{
		try
		{
			using Process process = Process.GetProcessById(processId);
			return !process.HasExited;
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
		{
			return false;
		}
	}

	private static (int Pid, string Name, string Executable, string[] Arguments, string? Cwd)? FindRunningStandaloneCompositor()
	{
		if (HostSystem.IsFreeBSD)
			return FindRunningStandaloneCompositorFreeBSD();
		string? currentUid = ReadCurrentUid();
		try
		{
			foreach (string procDir in Directory.EnumerateDirectories("/proc"))
			{
				string pidName = Path.GetFileName(procDir);
				if (!int.TryParse(pidName, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 1)
					continue;

				string commPath = Path.Combine(procDir, "comm");
				if (!File.Exists(commPath))
					continue;

				string comm = File.ReadAllText(commPath).Trim();
				string? matched = null;
				foreach (string candidate in StandaloneCompositors)
				{
					if (string.Equals(comm, candidate, StringComparison.OrdinalIgnoreCase))
					{
						matched = candidate;
						break;
					}
				}
				if (matched is null)
					continue;

				if (!string.IsNullOrEmpty(currentUid) && !ProcessMatchesUid(procDir, currentUid))
					continue;

				string cmdlinePath = Path.Combine(procDir, "cmdline");
				if (!File.Exists(cmdlinePath))
					continue;

				byte[] raw = File.ReadAllBytes(cmdlinePath);
				List<string> parts = ParseNullSeparatedArgs(raw);
				if (parts.Count == 0 || string.IsNullOrWhiteSpace(parts[0]))
					continue;

				string? cwd = null;
				try
				{
					cwd = new DirectoryInfo(Path.Combine(procDir, "cwd")).LinkTarget;
				}
				catch (Exception)
				{
				}

				return (pid, matched, parts[0], parts.Skip(1).ToArray(), cwd);
			}
		}
		catch (Exception)
		{
		}
		return null;
	}

	private static (int Pid, string Name, string Executable, string[] Arguments, string? Cwd)? FindRunningStandaloneCompositorFreeBSD()
	{
		try
		{
			foreach (int pid in Voidstrap.Core.UnixSystem.ProcessIds())
			{
				if (pid <= 1)
					continue;
				string? comm = Voidstrap.Core.UnixSystem.ProcessName(pid);
				string? matched = null;
				foreach (string candidate in StandaloneCompositors)
				{
					if (string.Equals(comm, candidate, StringComparison.OrdinalIgnoreCase))
					{
						matched = candidate;
						break;
					}
				}
				if (matched is null)
					continue;

				string? commandLine = Voidstrap.Core.UnixSystem.CommandLine(pid);
				if (string.IsNullOrWhiteSpace(commandLine))
					continue;
				string[] parts = commandLine.TrimEnd('\0').Split('\0');
				if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]))
					continue;

				string executable = Voidstrap.Core.UnixSystem.ExecutablePath(pid) ?? parts[0];
				return (pid, matched, executable, parts.Skip(1).ToArray(), null);
			}
		}
		catch (Exception)
		{
		}
		return null;
	}

	private static List<string> ParseNullSeparatedArgs(byte[] raw)
	{
		List<string> args = [];
		int start = 0;
		for (int i = 0; i < raw.Length; i++)
		{
			if (raw[i] != 0)
				continue;
			if (i > start)
				args.Add(System.Text.Encoding.UTF8.GetString(raw, start, i - start));
			start = i + 1;
		}
		if (start < raw.Length)
			args.Add(System.Text.Encoding.UTF8.GetString(raw, start, raw.Length - start));
		return args;
	}

	private static string? ReadCurrentUid()
	{
		try
		{
			return ReadProcessUid("/proc/self");
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static bool ProcessMatchesUid(string procDir, string expectedUid) =>
		string.Equals(ReadProcessUid(procDir), expectedUid, StringComparison.Ordinal);

	private static string? ReadProcessUid(string procDir)
	{
		string statusPath = Path.Combine(procDir, "status");
		if (!File.Exists(statusPath))
			return null;
		foreach (string line in File.ReadLines(statusPath))
		{
			if (!line.StartsWith("Uid:", StringComparison.Ordinal))
				continue;
			string[] tokens = line["Uid:".Length..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
			return tokens.Length > 0 ? tokens[0] : null;
		}
		return null;
	}

	private static string? FindHostTool(SystemProcessService processes, IReadOnlyList<string> candidates)
	{
		foreach (string candidate in candidates)
		{
			if (HostCommandExists(processes, candidate))
				return candidate;
		}
		return null;
	}

	private static bool HostCommandExists(SystemProcessService processes, string command) =>
		LinuxFlatpakHost.IsSandboxed
			? RunHostSucceeded(processes, "sh", ["-c", "command -v \"$1\" >/dev/null 2>&1", "sh", command])
			: processes.FindExecutable(command) is not null;

	internal static string? RunHostOutput(SystemProcessService processes, string fileName, IReadOnlyList<string> arguments)
	{
		if (!LinuxFlatpakHost.TryCreateHostCommand(processes, fileName, arguments, out ProcessCommand command))
			return null;
		using CancellationTokenSource timeout = new(CommandTimeoutMs);
		OperationResult<ProcessExecution> result = processes.ExecuteAsync(command, timeout.Token).GetAwaiter().GetResult();
		return result.Succeeded && result.Value is { ExitCode: 0 } ? result.Value.StandardOutput : null;
	}

	private static bool RunHostSucceeded(SystemProcessService processes, string fileName, IReadOnlyList<string> arguments)
	{
		if (!LinuxFlatpakHost.TryCreateHostCommand(processes, fileName, arguments, out ProcessCommand command))
			return false;
		using CancellationTokenSource timeout = new(CommandTimeoutMs);
		OperationResult<ProcessExecution> result = processes.ExecuteAsync(command, timeout.Token).GetAwaiter().GetResult();
		return result.Succeeded && result.Value is { ExitCode: 0 };
	}

	private static string GetRestoreRecordPath()
	{
		string home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } envHome && Path.IsPathFullyQualified(envHome)
			? envHome
			: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		string stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } envState && Path.IsPathFullyQualified(envState)
			? envState
			: Path.Combine(home, ".local", "state");
		return Path.Combine(stateHome, "voidstrap", "runtime", "x11-compositor-restore.json");
	}

	private static void SaveRestoreRecord(RestoreRecord record, Action<string>? log)
	{
		try
		{
			string path = GetRestoreRecordPath();
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions));
		}
		catch (Exception ex)
		{
			log?.Invoke("Could not save X11 compositor restore state: " + ex.Message);
		}
	}

	private static RestoreRecord? LoadRestoreRecord(string path)
	{
		try
		{
			return JsonSerializer.Deserialize<RestoreRecord>(File.ReadAllBytes(path));
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static void DeleteRestoreRecord()
	{
		try
		{
			string path = GetRestoreRecordPath();
			if (File.Exists(path))
				File.Delete(path);
		}
		catch (Exception)
		{
		}
	}

	[LibraryImport(X11)]
	private static partial nint XOpenDisplay(nint displayName);

	[LibraryImport(X11)]
	private static partial int XCloseDisplay(nint display);

	[LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint XInternAtom(nint display, string atomName, [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);

	[LibraryImport(X11)]
	private static partial int XChangeProperty(nint display, nint window, nint property, nint type, int format, int mode, nint[] data, int nelements);

	[LibraryImport(X11)]
	private static partial int XDeleteProperty(nint display, nint window, nint property);

	[LibraryImport(X11)]
	private static partial int XFlush(nint display);
}
