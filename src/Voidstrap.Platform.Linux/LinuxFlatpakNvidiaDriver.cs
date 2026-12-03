using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Platform;

namespace Voidstrap.Platform.Linux;

public static partial class LinuxFlatpakNvidiaDriver
{
	private const string DriverPrefix = "org.freedesktop.Platform.GL.nvidia-";
	private const string DriverBranch = "1.4";
	private const string RemoteName = "flathub";
	private const string RemoteUrl = "https://dl.flathub.org/repo/flathub.flatpakrepo";
	private const string SysModuleVersionPath = "/sys/module/nvidia/version";
	private const string ProcDriverVersionPath = "/proc/driver/nvidia/version";
	private static readonly TimeSpan InfoTimeout = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan RemoteTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);
	private static readonly long TransientFailureCooldownMs = 10_000;
	private static readonly object StateGate = new();
	private static readonly HashSet<string> UnavailableRefs = new(StringComparer.Ordinal);
	private static readonly Dictionary<string, long> RecentFailureTicks = new(StringComparer.Ordinal);
	private static readonly SemaphoreSlim InstallGate = new(1, 1);

	private static string FlatpakArchitecture => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";

	public static string? DetectHostDriverVersion()
	{
		if (!OperatingSystem.IsLinux())
			return null;

		string? overrideDrivers = Environment.GetEnvironmentVariable("FLATPAK_GL_DRIVERS");
		if (!string.IsNullOrWhiteSpace(overrideDrivers))
		{
			string[] configured = overrideDrivers.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			string? explicitNvidia = configured.FirstOrDefault(static entry => entry.StartsWith("nvidia-", StringComparison.OrdinalIgnoreCase));
			if (explicitNvidia is null)
				return null;

			string normalized = explicitNvidia["nvidia-".Length..].Replace('-', '.');
			if (DriverVersionPattern().IsMatch(normalized))
				return normalized;
		}

		string? sysVersion = TryReadSysModuleVersion();
		if (sysVersion is not null)
			return sysVersion;

		return TryReadProcDriverVersion();
	}

	public static string GetExtensionId(string driverVersion)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(driverVersion);
		return DriverPrefix + driverVersion.Trim().Replace('.', '-');
	}

	public static string GetRuntimeReference(string driverVersion)
	{
		return "runtime/" + GetExtensionId(driverVersion) + "/" + FlatpakArchitecture + "/" + DriverBranch;
	}

	public static bool IsExtensionInstalledFast(string driverVersion)
	{
		if (!OperatingSystem.IsLinux() || LinuxFlatpakHost.IsSandboxed || string.IsNullOrWhiteSpace(driverVersion))
			return false;

		try
		{
			string extensionId = GetExtensionId(driverVersion);
			string arch = FlatpakArchitecture;
			string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			string userRoot = Environment.GetEnvironmentVariable("FLATPAK_USER_DIR") is { Length: > 0 } customUser
				? customUser
				: Path.Combine(home, ".local", "share", "flatpak");
			string systemRoot = Environment.GetEnvironmentVariable("FLATPAK_SYSTEM_DIR") is { Length: > 0 } customSystem
				? customSystem
				: Path.Combine("/var", "lib", "flatpak");

			return Directory.Exists(Path.Combine(userRoot, "runtime", extensionId, arch, DriverBranch, "active", "files"))
				|| Directory.Exists(Path.Combine(systemRoot, "runtime", extensionId, arch, DriverBranch, "active", "files"));
		}
		catch (Exception)
		{
			return false;
		}
	}

	public static string? DescribeMissingDriverHint()
	{
		string? version = DetectHostDriverVersion();
		if (version is null)
			return null;
		if (!LinuxFlatpakHost.IsSandboxed && IsExtensionInstalledFast(version))
			return null;
		return " Flatpak is missing the NVIDIA " + version + " graphics driver extension. Run flatpak update in a terminal and try again.";
	}

	public static async Task<bool> EnsureInstalledAsync(
		IProcessService processes,
		Action<string>? report = null,
		Action<string>? log = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(processes);
		cancellationToken.ThrowIfCancellationRequested();
		if (!OperatingSystem.IsLinux())
			return true;

		string? version = DetectHostDriverVersion();
		if (version is null)
			return true;

		if (!LinuxFlatpakHost.IsSandboxed && IsExtensionInstalledFast(version))
			return true;

		string reference = GetRuntimeReference(version);
		if (ShouldSkipAttempt(reference))
			return false;

		await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (await IsExtensionInstalledAsync(processes, version, cancellationToken).ConfigureAwait(false))
				return true;

			if (ShouldSkipAttempt(reference))
				return false;

			if (!LinuxFlatpakHost.TryCreateCommand(processes, [], out ProcessCommand probeCommand))
				return false;

			string flatpak = LinuxFlatpakHost.IsSandboxed ? "flatpak" : probeCommand.FileName;
			report?.Invoke("Installing Flatpak NVIDIA graphics driver " + version);
			log?.Invoke("Host NVIDIA driver " + version + " is missing Flatpak extension " + reference + ", installing from Flathub");

			if (TryCreateLocalizedFlatpakCommand(processes, flatpak, ["remote-add", "--if-not-exists", "--user", RemoteName, RemoteUrl], out ProcessCommand remoteCommand))
			{
				using CancellationTokenSource remoteTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				remoteTimeout.CancelAfter(RemoteTimeout);
				try
				{
					await processes.ExecuteAsync(remoteCommand, remoteTimeout.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
				{
				}
				cancellationToken.ThrowIfCancellationRequested();
			}

			if (!TryCreateLocalizedFlatpakCommand(processes, flatpak, ["install", "--user", "--assumeyes", "--noninteractive", "--or-update", RemoteName, reference], out ProcessCommand installCommand))
				return false;

			OperationResult<ProcessExecution> installResult;
			using (CancellationTokenSource installTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
			{
				installTimeout.CancelAfter(InstallTimeout);
				try
				{
					installResult = await processes.ExecuteAsync(installCommand, installTimeout.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
				{
					RecordTransientFailure(reference);
					log?.Invoke("Flatpak NVIDIA graphics driver " + version + " installation timed out");
					return false;
				}
			}

			cancellationToken.ThrowIfCancellationRequested();
			if (installResult.Failure?.Code == "OperationCanceled")
			{
				RecordTransientFailure(reference);
				log?.Invoke("Flatpak NVIDIA graphics driver " + version + " installation timed out");
				return false;
			}

			if ((installResult.Succeeded && installResult.Value?.ExitCode == 0)
				|| await IsExtensionInstalledAsync(processes, version, cancellationToken).ConfigureAwait(false))
			{
				ClearFailureState(reference);
				log?.Invoke("Flatpak NVIDIA graphics driver " + version + " installed");
				return true;
			}

			string output = CombineOutput(installResult);
			if (IsUnavailableOnRemote(output))
			{
				RecordUnavailable(reference);
				log?.Invoke("Flatpak NVIDIA graphics driver " + version + " is not available on Flathub yet: " + LastLine(output));
			}
			else
			{
				RecordTransientFailure(reference);
				log?.Invoke("Flatpak NVIDIA graphics driver " + version + " could not be installed: " + LastLine(output));
			}

			return false;
		}
		finally
		{
			InstallGate.Release();
		}
	}

	private static async Task<bool> IsExtensionInstalledAsync(IProcessService processes, string driverVersion, CancellationToken cancellationToken)
	{
		if (!LinuxFlatpakHost.IsSandboxed && IsExtensionInstalledFast(driverVersion))
			return true;

		string reference = GetRuntimeReference(driverVersion);
		if (!LinuxFlatpakHost.TryCreateCommand(processes, ["info", reference], out ProcessCommand infoCommand))
			return false;

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(InfoTimeout);
		try
		{
			OperationResult<ProcessExecution> result = await processes.ExecuteAsync(infoCommand, timeout.Token).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			return result.Succeeded && result.Value is { ExitCode: 0 };
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return false;
		}
	}

	private static bool TryCreateLocalizedFlatpakCommand(
		IProcessService processes,
		string flatpak,
		IReadOnlyList<string> flatpakArguments,
		out ProcessCommand command)
	{
		List<string> wrapped = ["LC_ALL=C", flatpak];
		wrapped.AddRange(flatpakArguments);
		if (LinuxFlatpakHost.TryCreateHostCommand(processes, "env", wrapped, out command))
			return true;

		return LinuxFlatpakHost.TryCreateCommand(processes, flatpakArguments, out command);
	}

	private static string? TryReadSysModuleVersion()
	{
		try
		{
			if (!File.Exists(SysModuleVersionPath))
				return null;

			string text = File.ReadAllText(SysModuleVersionPath).Trim();
			return DriverVersionPattern().IsMatch(text) ? text : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static string? TryReadProcDriverVersion()
	{
		try
		{
			if (!File.Exists(ProcDriverVersionPath))
				return null;

			foreach (string line in File.ReadLines(ProcDriverVersionPath))
			{
				if (!line.StartsWith("NVRM version:", StringComparison.OrdinalIgnoreCase))
					continue;

				string remainder = line["NVRM version:".Length..];
				foreach (string token in remainder.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					if (DriverVersionPattern().IsMatch(token))
						return token;
				}
			}

			return null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static bool ShouldSkipAttempt(string reference)
	{
		long now = Environment.TickCount64;
		lock (StateGate)
		{
			if (UnavailableRefs.Contains(reference))
				return true;

			if (RecentFailureTicks.TryGetValue(reference, out long failedAt))
			{
				if (now - failedAt < TransientFailureCooldownMs)
					return true;
				RecentFailureTicks.Remove(reference);
			}

			return false;
		}
	}

	private static void RecordUnavailable(string reference)
	{
		lock (StateGate)
		{
			UnavailableRefs.Add(reference);
			RecentFailureTicks.Remove(reference);
		}
	}

	private static void RecordTransientFailure(string reference)
	{
		lock (StateGate)
		{
			RecentFailureTicks[reference] = Environment.TickCount64;
		}
	}

	private static void ClearFailureState(string reference)
	{
		lock (StateGate)
		{
			UnavailableRefs.Remove(reference);
			RecentFailureTicks.Remove(reference);
		}
	}

	private static string CombineOutput(OperationResult<ProcessExecution> result)
	{
		if (result.Value is not null)
		{
			if (!string.IsNullOrWhiteSpace(result.Value.StandardError))
				return result.Value.StandardError;
			if (!string.IsNullOrWhiteSpace(result.Value.StandardOutput))
				return result.Value.StandardOutput;
		}

		return result.Failure?.Message ?? string.Empty;
	}

	private static bool IsUnavailableOnRemote(string detail)
	{
		return detail.Contains("Nothing matches", StringComparison.OrdinalIgnoreCase)
			|| detail.Contains("No remote refs found", StringComparison.OrdinalIgnoreCase);
	}

	private static string LastLine(string text)
	{
		string[] lines = (text ?? string.Empty)
			.Replace("\r", string.Empty, StringComparison.Ordinal)
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		return lines.Length == 0 ? "no details" : lines[^1];
	}

	[GeneratedRegex(@"^\d+\.\d+(?:\.\d+){0,2}$", RegexOptions.CultureInvariant)]
	private static partial Regex DriverVersionPattern();
}
