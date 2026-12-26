using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Platform;

namespace Voidstrap.Core;

public sealed class SystemProcessService : IProcessService
{
	private const int MaxCapturedCharacters = 4 * 1024 * 1024;

	private const long MaxOutputFileTail = 64 * 1024;
	private static bool ContinueOnCapturedContext => !HostSystem.UsesLinuxHost;

	public string? FindExecutable(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}

		if (Path.IsPathRooted(name))
		{
			return IsExecutableFile(name) ? name : null;
		}

		string? pathValue = Environment.GetEnvironmentVariable("PATH");
		if (string.IsNullOrWhiteSpace(pathValue))
		{
			return null;
		}

		IEnumerable<string> candidates = GetCandidateNames(name);
		foreach (string directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			foreach (string candidate in candidates)
			{
				try
				{
					string executable = Path.Combine(directory, candidate);
					if (IsExecutableFile(executable))
					{
						return executable;
					}
				}
				catch (Exception)
				{
				}
			}
		}

		return null;
	}

	private static bool IsExecutableFile(string path)
	{
		if (!File.Exists(path))
		{
			return false;
		}

		if (OperatingSystem.IsWindows())
		{
			return true;
		}

		try
		{
			const UnixFileMode executeBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
			if (HostSystem.UsesLinuxHost)
			{
				if (!UnixSystem.TryGetFileStatus(Path.GetFullPath(path), true, out uint fileMode, out _) || !UnixSystem.IsRegularFile(fileMode))
					return false;
				return (fileMode & (uint)executeBits) != 0;
			}
			UnixFileMode mode = File.GetUnixFileMode(path);
			return (mode & executeBits) != 0;
		}
		catch (Exception)
		{
			return false;
		}
	}

	public async Task<OperationResult<ProcessExecution>> ExecuteAsync(ProcessCommand command, CancellationToken cancellationToken = default)
	{
		Process? process = null;
		Task<string> standardOutputTask = Task.FromResult(string.Empty);
		Task<string> standardErrorTask = Task.FromResult(string.Empty);
		try
		{
			process = CreateProcess(command);
			if (!process.Start())
			{
				return OperationResult<ProcessExecution>.Fail("ProcessDidNotStart", "The requested process did not start");
			}

			standardOutputTask = command.CaptureOutput
				? ReadBoundedAsync(process.StandardOutput, cancellationToken)
				: Task.FromResult(string.Empty);
			standardErrorTask = command.CaptureOutput
				? ReadBoundedAsync(process.StandardError, cancellationToken)
				: Task.FromResult(string.Empty);

			if (command.StandardInput is not null)
			{
				await process.StandardInput.WriteAsync(command.StandardInput.AsMemory(), cancellationToken).ConfigureAwait(ContinueOnCapturedContext);
				await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(ContinueOnCapturedContext);
				process.StandardInput.Close();
			}

			await process.WaitForExitAsync(cancellationToken).ConfigureAwait(ContinueOnCapturedContext);
			string standardOutput = await standardOutputTask.ConfigureAwait(ContinueOnCapturedContext);
			string standardError = await standardErrorTask.ConfigureAwait(ContinueOnCapturedContext);

			return OperationResult<ProcessExecution>.Success(new ProcessExecution(process.ExitCode, standardOutput, standardError));
		}
		catch (OperationCanceledException)
		{
			await TryTerminateAsync(process, standardOutputTask, standardErrorTask).ConfigureAwait(ContinueOnCapturedContext);
			return OperationResult<ProcessExecution>.Fail("OperationCanceled", "The requested process was canceled");
		}
		catch (Exception exception)
		{
			await TryTerminateAsync(process, standardOutputTask, standardErrorTask).ConfigureAwait(ContinueOnCapturedContext);
			return OperationResult<ProcessExecution>.Fail("ProcessExecutionFailed", exception.Message);
		}
		finally
		{
			process?.Dispose();
		}
	}

	private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken token)
	{
		StringBuilder output = new StringBuilder();
		char[] buffer = new char[8192];
		bool exceeded = false;
		while (true)
		{
			int read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(ContinueOnCapturedContext);
			if (read == 0)
				break;
			int remaining = MaxCapturedCharacters - output.Length;
			if (remaining > 0)
				output.Append(buffer, 0, Math.Min(read, remaining));
			if (read > remaining)
				exceeded = true;
		}
		if (exceeded)
			throw new InvalidDataException("Process output exceeded the capture limit");
		return output.ToString();
	}

	public Task<OperationResult<ProcessStartResult>> StartAsync(ProcessCommand command, CancellationToken cancellationToken = default)
	{
		Process? process = null;
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			string? outputFile = command.OutputFile is not null && IsProgram(command.FileName) ? command.OutputFile : null;
			process = CreateProcess(outputFile is null ? command : WriteOutputToFile(command, outputFile));
			if (!process.Start())
			{
				process.Dispose();
				return Task.FromResult(OperationResult<ProcessStartResult>.Fail("ProcessDidNotStart", "The requested process did not start"));
			}

			int processId = process.Id;
			if (outputFile is not null)
			{
				Task<ProcessExecution> finished = ObserveOutputFileAsync(process, outputFile);
				process = null;
				return Task.FromResult(OperationResult<ProcessStartResult>.Success(new ProcessStartResult(processId, finished)));
			}
			if (!command.CaptureOutput)
			{
				process.Dispose();
				return Task.FromResult(OperationResult<ProcessStartResult>.Success(new ProcessStartResult(processId)));
			}

			Task<ProcessExecution> completion = ObserveStartedProcessAsync(process);
			process = null;
			return Task.FromResult(OperationResult<ProcessStartResult>.Success(new ProcessStartResult(processId, completion)));
		}
		catch (OperationCanceledException)
		{
			return Task.FromResult(OperationResult<ProcessStartResult>.Fail("OperationCanceled", "The requested process was canceled"));
		}
		catch (Exception exception)
		{
			return Task.FromResult(OperationResult<ProcessStartResult>.Fail("ProcessStartFailed", exception.Message));
		}
		finally
		{
			process?.Dispose();
		}
	}

	// A pipe breaks when Voidstrap ends, and most programs end with it. A file lets them carry on.
	private static ProcessCommand WriteOutputToFile(ProcessCommand command, string file)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		return command with
		{
			FileName = "/bin/sh",
			Arguments = ["-c", "output=$1; shift; exec \"$@\" > \"$output\" 2> \"$output.errors\"", "sh", file, command.FileName, .. command.Arguments],
			CaptureOutput = false
		};
	}

	// A shell runs every file the system refuses as a script, and a broken download must never be read as commands.
	private static bool IsProgram(string path)
	{
		if (!path.Contains('/'))
			return true;
		try
		{
			using FileStream stream = File.OpenRead(path);
			Span<byte> start = stackalloc byte[64];
			int read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
			if (start[..read].StartsWith("#!"u8))
				return true;
			if (read < start.Length || !start.StartsWith("\x7FELF"u8))
				return false;
			long headers = BitConverter.ToInt64(start[32..]) + (long)BitConverter.ToUInt16(start[54..]) * BitConverter.ToUInt16(start[56..]);
			return headers > start.Length && headers <= stream.Length;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	private static async Task<ProcessExecution> ObserveOutputFileAsync(Process process, string file)
	{
		try
		{
			await process.WaitForExitAsync().ConfigureAwait(ContinueOnCapturedContext);
			return new ProcessExecution(process.ExitCode, ReadEnd(file), ReadEnd(file + ".errors"));
		}
		finally
		{
			process.Dispose();
		}
	}

	private static string ReadEnd(string file)
	{
		try
		{
			using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			stream.Seek(-Math.Min(stream.Length, MaxOutputFileTail), SeekOrigin.End);
			using StreamReader reader = new(stream);
			return reader.ReadToEnd();
		}
		catch (Exception)
		{
			return string.Empty;
		}
	}

	private static async Task<ProcessExecution> ObserveStartedProcessAsync(Process process)
	{
		try
		{
			Task<string> standardOutput = ReadBoundedAsync(process.StandardOutput, CancellationToken.None);
			Task<string> standardError = ReadBoundedAsync(process.StandardError, CancellationToken.None);
			await process.WaitForExitAsync().ConfigureAwait(ContinueOnCapturedContext);
			string output = await standardOutput.ConfigureAwait(ContinueOnCapturedContext);
			string error = await standardError.ConfigureAwait(ContinueOnCapturedContext);
			return new ProcessExecution(process.ExitCode, output, error);
		}
		finally
		{
			process.Dispose();
		}
	}

	private static Process CreateProcess(ProcessCommand command)
	{
		ProcessStartInfo startInfo = new ProcessStartInfo
		{
			FileName = command.FileName,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = command.StandardInput is not null,
			RedirectStandardOutput = command.CaptureOutput,
			RedirectStandardError = command.CaptureOutput
		};

		if (!string.IsNullOrWhiteSpace(command.WorkingDirectory))
		{
			startInfo.WorkingDirectory = command.WorkingDirectory;
		}

		if (command.Environment is not null)
		{
			foreach (KeyValuePair<string, string> variable in command.Environment)
			{
				startInfo.Environment[variable.Key] = variable.Value;
			}
		}

		foreach (string argument in command.Arguments)
		{
			startInfo.ArgumentList.Add(argument);
		}

		return new Process
		{
			StartInfo = startInfo,
			EnableRaisingEvents = false
		};
	}

	private static IEnumerable<string> GetCandidateNames(string name)
	{
		yield return name;

		if (!OperatingSystem.IsWindows() || Path.HasExtension(name))
		{
			yield break;
		}

		string extensions = Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM";
		foreach (string extension in extensions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			yield return name + extension;
		}
	}

	private static void Observe(Task task)
	{
		if (task.IsCompletedSuccessfully)
		{
			return;
		}

		_ = task.ContinueWith(
			static completed => _ = completed.Exception,
			CancellationToken.None,
			TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}

	private static async Task TryTerminateAsync(Process? process, Task<string> standardOutputTask, Task<string> standardErrorTask)
	{
		if (process is null)
		{
			return;
		}

		try
		{
			if (!process.HasExited)
			{
				process.Kill(true);
			}
			await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ContinueOnCapturedContext);
		}
		catch
		{
		}

		Observe(standardOutputTask);
		Observe(standardErrorTask);

		try
		{
			await Task.WhenAll(standardOutputTask, standardErrorTask).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ContinueOnCapturedContext);
		}
		catch
		{
		}
	}
}
