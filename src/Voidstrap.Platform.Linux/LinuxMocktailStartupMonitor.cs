using System.Diagnostics;
using System.Text;

namespace Voidstrap.Platform.Linux;

internal enum MocktailStartupState
{
	Started,
	Ended,
	Failed,
	RestartRequired,
	TimedOut
}

internal sealed record MocktailStartupResult(
	MocktailStartupState State,
	bool PayloadActive = false,
	bool LogSeen = false,
	string? Reason = null);

internal sealed class LinuxMocktailStartupMonitor
{
	private const string FatalPrefix = "[FATAL]";
	private const string ClosedEarlyReason = "Windowed runtime exited without";
	private const string PayloadActiveMarker = "[runtime] device profile=";
	private const string CleanExitMarker = "native runtime exit_status=0";
	private const int MaximumLogBytes = 1_048_576;
	private const int MaximumReasonLength = 300;
	private const int ExitConfirmations = 2;
	private static readonly string[] FirstFrameMarkers =
	[
		"first Roblox Vulkan frame presented",
		"first Roblox frame presented"
	];
	private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
	private static readonly TimeSpan UnloggedStartGrace = TimeSpan.FromSeconds(8);
	private static readonly TimeSpan UpdateNoticeDelay = TimeSpan.FromSeconds(8);
	private static readonly TimeSpan FirstFrameLimit = TimeSpan.FromSeconds(20);
	private static readonly TimeSpan UpdateLimit = TimeSpan.FromMinutes(15);

	private readonly string _latestLog;
	private readonly string? _previousSession;
	private readonly TimeSpan _updateLimit;

	public LinuxMocktailStartupMonitor(string logDirectory)
		: this(logDirectory, UpdateLimit)
	{
	}

	internal LinuxMocktailStartupMonitor(string logDirectory, TimeSpan updateLimit)
	{
		_updateLimit = updateLimit;
		_latestLog = Path.Combine(logDirectory, "latest.log");
		_previousSession = ResolveSession();
	}

	public async Task<MocktailStartupResult> WaitAsync(
		ProcessStartResult launcher,
		bool launcherMayDetach,
		Func<CancellationToken, Task<bool>> needsRestart,
		Action? updateStarted,
		CancellationToken cancellationToken)
	{
		Stopwatch elapsed = Stopwatch.StartNew();
		TimeSpan? activeSince = null;
		int exitedChecks = 0;
		bool updateReported = false;
		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();
			bool exited = HasExited(launcher, launcherMayDetach);
			string? log = ReadSessionLog();
			if (log is not null)
			{
				string? fatal = FindFatalReason(log);
				if (fatal is not null)
				{
					return fatal.StartsWith(ClosedEarlyReason, StringComparison.Ordinal)
						? new MocktailStartupResult(MocktailStartupState.Ended, activeSince is not null, true)
						: new MocktailStartupResult(MocktailStartupState.Failed, log.Contains(PayloadActiveMarker, StringComparison.Ordinal), true, fatal);
				}

				if (activeSince is null && log.Contains(PayloadActiveMarker, StringComparison.Ordinal))
				{
					activeSince = elapsed.Elapsed;
					if (await needsRestart(cancellationToken).ConfigureAwait(false))
						return new MocktailStartupResult(MocktailStartupState.RestartRequired, true, true);
				}

				if (FirstFrameMarkers.Any(marker => log.Contains(marker, StringComparison.Ordinal)))
					return new MocktailStartupResult(MocktailStartupState.Started, true, true);
			}

			exitedChecks = exited ? exitedChecks + 1 : 0;
			if (exitedChecks >= ExitConfirmations)
				return await DescribeExitAsync(launcher.Completion, log, activeSince is not null, cancellationToken).ConfigureAwait(false);
			if (!exited && activeSince is null && log is not null && elapsed.Elapsed >= _updateLimit)
				return new MocktailStartupResult(MocktailStartupState.TimedOut, false, true, FindLastStep(log));
			if (!exited
				&& ((log is null && elapsed.Elapsed >= UnloggedStartGrace)
					|| (activeSince is { } since && elapsed.Elapsed - since >= FirstFrameLimit)
					|| elapsed.Elapsed >= _updateLimit))
				return new MocktailStartupResult(MocktailStartupState.Started, activeSince is not null, log is not null);

			if (!updateReported && log is not null && activeSince is null && elapsed.Elapsed >= UpdateNoticeDelay)
			{
				updateReported = true;
				updateStarted?.Invoke();
			}

			await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
		}
	}

	private static async Task<MocktailStartupResult> DescribeExitAsync(
		Task<ProcessExecution>? completion,
		string? log,
		bool payloadActive,
		CancellationToken cancellationToken)
	{
		ProcessExecution? execution = null;
		if (completion is not null)
		{
			try
			{
				execution = await completion.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
			}
			catch (Exception) when (!cancellationToken.IsCancellationRequested)
			{
			}
		}

		bool closedDuringUpdate = completion is null && log is not null && !payloadActive;
		if (execution is { ExitCode: 0 }
			|| closedDuringUpdate
			|| log?.Contains(CleanExitMarker, StringComparison.Ordinal) == true)
			return new MocktailStartupResult(MocktailStartupState.Ended, payloadActive, log is not null);

		string? reason = execution is null ? null : FindFatalReason(execution.StandardError + "\n");
		if (reason is null && log is null)
			reason = LastLine(execution?.StandardError);
		return new MocktailStartupResult(MocktailStartupState.Failed, payloadActive, log is not null, reason);
	}

	private static bool HasExited(ProcessStartResult launcher, bool launcherMayDetach)
	{
		if (LinuxMocktailRuntimeProvider.IsProcessAlive(launcher.ProcessId))
			return false;
		return !launcherMayDetach || !LinuxMocktailRuntimeProvider.IsMocktailRunningNow();
	}

	private static string? FindFatalReason(string log)
	{
		int end = log.LastIndexOf('\n');
		if (end < 0)
			return null;
		foreach (string line in log[..end].Split('\n'))
		{
			string text = line.Trim();
			if (!text.StartsWith(FatalPrefix, StringComparison.Ordinal))
				continue;
			string reason = text[FatalPrefix.Length..].Trim();
			if (reason.Length > 0)
				return Shorten(reason);
		}
		return null;
	}

	internal static string? FindLastStep(string log)
	{
		string? line = log
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.LastOrDefault(static text => text.StartsWith('[') && !text.StartsWith("[diagnostic]", StringComparison.Ordinal));
		return line is null ? null : Shorten(line);
	}

	private static string? LastLine(string? output)
	{
		string? line = output?
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.LastOrDefault();
		return string.IsNullOrWhiteSpace(line) ? null : Shorten(line);
	}

	private static string Shorten(string reason) => reason.Length <= MaximumReasonLength ? reason : reason[..MaximumReasonLength];

	private string? ReadSessionLog()
	{
		try
		{
			string? session = ResolveSession();
			if (session is null || string.Equals(session, _previousSession, StringComparison.Ordinal))
				return null;
			using FileStream stream = new(_latestLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			byte[] buffer = new byte[(int)Math.Min(stream.Length, MaximumLogBytes)];
			int count = stream.ReadAtLeast(buffer, buffer.Length, false);
			return Encoding.UTF8.GetString(buffer, 0, count);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private string? ResolveSession()
	{
		try
		{
			FileInfo latest = new(_latestLog);
			if (latest.LinkTarget is { Length: > 0 } target)
				return target;
			return latest.Exists ? latest.CreationTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}
}
