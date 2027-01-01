using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
#if CROSSPLAT
using ProGPU.Wpf.Interop;
using Voidstrap.UI.Elements.Overlay;
#endif

namespace Voidstrap.UI;

internal static class MacOSFileDialog
{
#if CROSSPLAT
	private static readonly TimeSpan PickerLifetime = TimeSpan.FromMinutes(10);
	private static readonly List<IDisposable> Registrations = [];
	private static bool _installed;
	private static bool _showing;

	public static void Install()
	{
		if (_installed || !Voidstrap.Utility.Platform.IsMacOS)
			return;

		_installed = true;
		PortableWpfServiceRegistry.FileDialogServiceRegistered += OnFileDialogServiceRegistered;
		if (PortableWpfServiceRegistry.TryGetFileDialogService(PortableWpfServiceKey.PresentationFramework, out IPortableFileDialogServiceRegistrar framework))
			Attach(framework);
		if (PortableWpfServiceRegistry.TryGetFileDialogService(PortableWpfServiceKey.WinForms, out IPortableFileDialogServiceRegistrar winForms))
			Attach(winForms);
	}

	private static void OnFileDialogServiceRegistered(IPortableFileDialogServiceRegistrar service) => Attach(service);

	private static void Attach(IPortableFileDialogServiceRegistrar service)
	{
		try
		{
			Registrations.Add(service.RegisterResult(Show));
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("MacOSFileDialog::Attach", "Could not register the file picker: " + ex.Message);
		}
	}

	private static PortableFileDialogResult? Show(PortableFileDialogRequest request)
	{
		if (_showing)
			return null;
		_showing = true;
		SessionDock? dock = SessionDock.ActiveInstance;
		bool suspended = false;
		try
		{
			suspended = SuspendDockForPicker(dock);
			return ShowCore(request);
		}
		finally
		{
			_showing = false;
			ResumeDockAfterPicker(dock, suspended);
		}
	}

	private static PortableFileDialogResult? ShowCore(PortableFileDialogRequest request)
	{
		const string LOG_IDENT = "MacOSFileDialog::Show";
		try
		{
			using Process process = StartPicker(BuildScript(request));
			Task<string> output = process.StandardOutput.ReadToEndAsync();
			Task<string> error = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit((int)PickerLifetime.TotalMilliseconds))
			{
				process.Kill(true);
				DrainReads(output, error);
				return null;
			}
			if (process.ExitCode != 0)
			{
				string detail = error.GetAwaiter().GetResult().Trim();
				if (detail.Length > 0 && !detail.Contains("(-128)", StringComparison.Ordinal))
					App.Logger.WriteWarning(LOG_IDENT, "The file picker failed: " + detail);
				return null;
			}

			string[] paths = ReadPaths(output.GetAwaiter().GetResult(), request.AllowMultipleSelection);
			if (paths.Length == 0)
				return null;
			if (string.Equals(request.Kind, "SaveFile", StringComparison.Ordinal))
				paths[0] = EnsureSaveExtension(paths[0], request);
			return request.AllowMultipleSelection ? new PortableFileDialogResult(paths) : new PortableFileDialogResult(paths[0]);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning(LOG_IDENT, "The file picker failed: " + ex.Message);
			return null;
		}
	}

	public static async Task<string[]?> PickOpenFilesAsync(string title, string filter, bool allowMultiple)
	{
		const string LOG_IDENT = "MacOSFileDialog::PickOpenFilesAsync";
		if (_showing || !OperatingSystem.IsMacOS())
			return null;
		_showing = true;
		SessionDock? dock = SessionDock.ActiveInstance;
		bool suspended = false;
		try
		{
			suspended = SuspendDockForPicker(dock);
			using Process process = StartPicker(BuildOpenScript(title, filter, null, allowMultiple));
			Task<string> output = process.StandardOutput.ReadToEndAsync();
			Task<string> error = process.StandardError.ReadToEndAsync();
			using CancellationTokenSource timeout = new(PickerLifetime);
			try
			{
				await process.WaitForExitAsync(timeout.Token);
			}
			catch (OperationCanceledException)
			{
				process.Kill(true);
				await DrainReadsAsync(output, error);
				return null;
			}
			if (process.ExitCode != 0)
			{
				string detail = (await error).Trim();
				if (detail.Length > 0 && !detail.Contains("(-128)", StringComparison.Ordinal))
					App.Logger.WriteWarning(LOG_IDENT, "The file picker failed: " + detail);
				return null;
			}
			string[] paths = ReadPaths(await output, allowMultiple);
			return paths.Length == 0 ? null : paths;
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning(LOG_IDENT, "The file picker failed: " + ex.Message);
			return null;
		}
		finally
		{
			_showing = false;
			ResumeDockAfterPicker(dock, suspended);
		}
	}

	private static bool SuspendDockForPicker(SessionDock? dock)
	{
		const string LOG_IDENT = "MacOSFileDialog::SuspendDockForPicker";
		if (dock == null)
			return false;
		try
		{
			return dock.SuspendForPicker();
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning(LOG_IDENT, "The session overlay could not be hidden for the file picker: " + ex.Message);
			return false;
		}
	}

	private static void ResumeDockAfterPicker(SessionDock? dock, bool suspended)
	{
		const string LOG_IDENT = "MacOSFileDialog::ResumeDockAfterPicker";
		if (!suspended || dock == null)
			return;
		try
		{
			dock.ResumeAfterPicker();
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning(LOG_IDENT, "The session overlay could not be restored after the file picker: " + ex.Message);
		}
	}

	private static Process StartPicker(string script)
	{
		string executable = new Voidstrap.Core.SystemProcessService().FindExecutable("osascript")
			?? throw new FileNotFoundException("AppleScript is unavailable");
		ProcessStartInfo startInfo = new()
		{
			FileName = executable,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		startInfo.ArgumentList.Add("-e");
		startInfo.ArgumentList.Add(script);
		return Process.Start(startInfo) ?? throw new InvalidOperationException("AppleScript could not start");
	}

	private static string[] ReadPaths(string result, bool allowMultiple)
	{
		string[] paths = allowMultiple
			? result.Split('\u001e', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			: [result.TrimEnd('\r', '\n')];
		return paths.Where(path => path.Length > 0).ToArray();
	}

	private static void DrainReads(Task output, Task error)
	{
		try
		{
			Task.WaitAll([output, error], 1000);
		}
		catch (Exception) { }
	}

	private static async Task DrainReadsAsync(Task output, Task error)
	{
		try
		{
			await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(1));
		}
		catch (Exception) { }
	}

	private static string BuildScript(PortableFileDialogRequest request)
	{
		string prompt = Escape(string.IsNullOrWhiteSpace(request.Title) ? "Voidstrap" : request.Title);
		string directory = string.IsNullOrWhiteSpace(request.InitialDirectory) ? request.DefaultDirectory : request.InitialDirectory;
		string location = Directory.Exists(directory) ? " default location POSIX file \"" + Escape(Path.GetFullPath(directory)) + "\"" : string.Empty;
		if (string.Equals(request.Kind, "OpenFolder", StringComparison.Ordinal))
			return "set selectedItem to choose folder with prompt \"" + prompt + "\"" + location + "\nreturn POSIX path of selectedItem";
		if (string.Equals(request.Kind, "SaveFile", StringComparison.Ordinal))
		{
			string name = Escape(Path.GetFileName(request.SuggestedItemName ?? string.Empty));
			string defaultName = name.Length > 0 ? " default name \"" + name + "\"" : string.Empty;
			return "set selectedItem to choose file name with prompt \"" + prompt + "\"" + defaultName + location + "\nreturn POSIX path of selectedItem";
		}
		return BuildOpenScript(request.Title, request.Filter, directory, request.AllowMultipleSelection);
	}

	private static string BuildOpenScript(string? title, string? filter, string? directory, bool allowMultiple)
	{
		string prompt = Escape(string.IsNullOrWhiteSpace(title) ? "Voidstrap" : title);
		string location = !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory)
			? " default location POSIX file \"" + Escape(Path.GetFullPath(directory)) + "\""
			: string.Empty;
		string typesClause = BuildTypesClause(filter);
		if (allowMultiple)
			return "set selectedItems to choose file with prompt \"" + prompt + "\"" + typesClause + location + " with multiple selections allowed\nset resultText to \"\"\nrepeat with selectedItem in selectedItems\nset resultText to resultText & (POSIX path of selectedItem) & (ASCII character 30)\nend repeat\nreturn resultText";
		return "set selectedItem to choose file with prompt \"" + prompt + "\"" + typesClause + location + "\nreturn POSIX path of selectedItem";
	}

	private static string BuildTypesClause(string? filter)
	{
		if (string.IsNullOrWhiteSpace(filter))
			return string.Empty;
		List<string> extensions = [];
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		string[] parts = filter.Split('|');
		for (int i = 0; i + 1 < parts.Length; i += 2)
		{
			foreach (string rawPattern in parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (rawPattern is "*" or "*.*")
					return string.Empty;
				if (rawPattern.StartsWith("*.", StringComparison.Ordinal))
				{
					string ext = rawPattern[2..].Trim();
					if (ext.Length > 0 && !ext.Contains('*') && !ext.Contains('?') && seen.Add(ext))
						extensions.Add("\"" + Escape(ext) + "\"");
				}
			}
		}
		return extensions.Count > 0 ? " of type {" + string.Join(", ", extensions) + "}" : string.Empty;
	}

	private static string EnsureSaveExtension(string path, PortableFileDialogRequest request)
	{
		if (!string.IsNullOrEmpty(Path.GetExtension(path)))
			return path;
		string ext = (request.DefaultExtension ?? string.Empty).Trim().TrimStart('.');
		if (ext.Length == 0 && !string.IsNullOrWhiteSpace(request.Filter))
		{
			string[] parts = request.Filter.Split('|');
			int pairIndex = Math.Max(0, request.FilterIndex - 1);
			int patternIndex = pairIndex * 2 + 1;
			if (patternIndex >= parts.Length)
				patternIndex = 1;
			if (patternIndex < parts.Length)
			{
				foreach (string rawPattern in parts[patternIndex].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					if (rawPattern.StartsWith("*.", StringComparison.Ordinal))
					{
						string candidate = rawPattern[2..].Trim();
						if (candidate.Length > 0 && !candidate.Contains('*') && !candidate.Contains('?'))
						{
							ext = candidate;
							break;
						}
					}
				}
			}
		}
		return ext.Length > 0 ? path + "." + ext : path;
	}

	private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
#else
	public static void Install() { }

	public static Task<string[]?> PickOpenFilesAsync(string title, string filter, bool allowMultiple)
	{
		Microsoft.Win32.OpenFileDialog dialog = new()
		{
			Title = title,
			Filter = filter,
			Multiselect = allowMultiple,
		};
		string[]? result = dialog.ShowDialog() == true ? dialog.FileNames : null;
		return Task.FromResult(result);
	}
#endif
}
