using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
#if CROSSPLAT
using ProGPU.Wpf.Interop;
#endif

namespace Voidstrap.UI;

internal static class MacOSFileDialog
{
#if CROSSPLAT
	private static readonly TimeSpan PickerLifetime = TimeSpan.FromMinutes(10);
	private static readonly List<IDisposable> Registrations = [];
	private static bool _installed;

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
			App.Logger.WriteLine("MacOSFileDialog::Attach", "Could not register the file picker: " + ex.Message);
		}
	}

	private static PortableFileDialogResult? Show(PortableFileDialogRequest request)
	{
		try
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
			startInfo.ArgumentList.Add(BuildScript(request));
			using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("AppleScript could not start");
			Task<string> output = process.StandardOutput.ReadToEndAsync();
			Task<string> error = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit((int)PickerLifetime.TotalMilliseconds))
			{
				process.Kill(true);
				return null;
			}
			if (process.ExitCode != 0)
			{
				string detail = error.GetAwaiter().GetResult().Trim();
				if (detail.Length > 0 && !detail.Contains("(-128)", StringComparison.Ordinal))
					App.Logger.WriteLine("MacOSFileDialog::Show", "The file picker failed: " + detail);
				return null;
			}

			string result = output.GetAwaiter().GetResult();
			string[] paths = request.AllowMultipleSelection
				? result.Split('\u001e', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				: [result.TrimEnd('\r', '\n')];
			paths = paths.Where(path => path.Length > 0).ToArray();
			if (paths.Length == 0)
				return null;
			return request.AllowMultipleSelection ? new PortableFileDialogResult(paths) : new PortableFileDialogResult(paths[0]);
		}
		catch (Exception ex)
		{
			App.Logger.WriteLine("MacOSFileDialog::Show", "The file picker failed: " + ex.Message);
			return null;
		}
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
		if (request.AllowMultipleSelection)
			return "set selectedItems to choose file with prompt \"" + prompt + "\"" + location + " with multiple selections allowed\nset resultText to \"\"\nrepeat with selectedItem in selectedItems\nset resultText to resultText & (POSIX path of selectedItem) & (ASCII character 30)\nend repeat\nreturn resultText";
		return "set selectedItem to choose file with prompt \"" + prompt + "\"" + location + "\nreturn POSIX path of selectedItem";
	}

	private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
#else
	public static void Install() { }
#endif
}
