using System.Diagnostics;
using System.IO;
using System.Text;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public static class LinuxClipboard
{
	private sealed record ClipboardBackend(
		string CopyCommand,
		string[] CopyArguments,
		string PasteCommand,
		string[] PasteArguments);

	private static readonly ClipboardBackend WlClipboard = new(
		"wl-copy",
		[],
		"wl-paste",
		["--no-newline"]);

	private static readonly ClipboardBackend XClip = new(
		"xclip",
		["-selection", "clipboard"],
		"xclip",
		["-selection", "clipboard", "-out"]);

	private static readonly ClipboardBackend XSel = new(
		"xsel",
		["--clipboard", "--input"],
		"xsel",
		["--clipboard", "--output"]);

	// The tools need no window on these Wayland desktops, and what they copied stays when Voidstrap closes
	private static readonly string[] ToolDesktops = ["KDE", "sway", "Hyprland", "wlroots", "river", "labwc", "Wayfire", "niri", "LXQt"];

	private static readonly SystemProcessService Processes = new();
	private static readonly object Gate = new();
	private static readonly SemaphoreSlim WriteGate = new(1, 1);
	private static ClipboardBackend? _activeBackend;
	private static string _cachedText = string.Empty;
	private static bool _hasCachedText;
	private static long _writeSequence;

	public static event Action? Changed;

	public static bool IsAvailable => HostSystem.UsesLinuxHost;

	public static bool TracksChanges => false;

	public static bool QueueSetText(string? text)
	{
		if (!HostSystem.UsesLinuxHost)
			return false;

		string value = text ?? string.Empty;
		long sequence = Interlocked.Increment(ref _writeSequence);
		CacheText(value);
		RaiseChanged();

		_ = Task.Run(async () =>
		{
			await WriteGate.WaitAsync().ConfigureAwait(false);
			try
			{
				if (Volatile.Read(ref _writeSequence) != sequence)
					return;
				SetTextCore(value);
			}
			finally
			{
				WriteGate.Release();
			}
		});

		return true;
	}

	public static bool SetText(string? text)
	{
		if (!HostSystem.UsesLinuxHost)
			return false;

		string value = text ?? string.Empty;
		if (SetTextCore(value))
		{
			CacheText(value);
			RaiseChanged();
			return true;
		}

		return false;
	}

	// The copied text belongs to this process, so on most desktops it would be gone after closing
	public static void KeepAfterExit()
	{
		if (!HostSystem.UsesLinuxHost || LinuxX11Clipboard.OwnedText is not { Length: > 0 } text || (IsWaylandSession() && IsDesktop("GNOME")))
			return;
		foreach (ClipboardBackend backend in GetCandidates())
		{
			if (TrySetText(backend, text))
				return;
		}
	}

	private static bool SetTextCore(string value)
	{
		bool toolsFirst = PrefersTools();
		if (!toolsFirst && LinuxX11Clipboard.TrySetText(value))
			return true;

		if (_activeBackend is not null && TrySetText(_activeBackend, value))
			return true;

		_activeBackend = null;
		foreach (ClipboardBackend backend in GetCandidates())
		{
			if (TrySetText(backend, value))
			{
				_activeBackend = backend;
				return true;
			}
		}

		return toolsFirst && LinuxX11Clipboard.TrySetText(value);
	}

	public static string? GetText()
	{
		if (!HostSystem.UsesLinuxHost)
			return null;

		bool toolsFirst = PrefersTools();
		if (!toolsFirst && TryGetX11Text(out string? copied))
			return copied;

		if (_activeBackend is not null && TryGetText(_activeBackend, out string? current))
		{
			if (current is not null)
			{
				lock (Gate)
				{
					_cachedText = current;
					_hasCachedText = true;
				}
				return current;
			}
		}

		_activeBackend = null;
		foreach (ClipboardBackend backend in GetCandidates())
		{
			if (TryGetText(backend, out string? text))
			{
				_activeBackend = backend;
				if (text is not null)
				{
					lock (Gate)
					{
						_cachedText = text;
						_hasCachedText = true;
					}
					return text;
				}
			}
		}

		if (toolsFirst && TryGetX11Text(out copied))
			return copied;

		lock (Gate)
		{
			return _hasCachedText ? _cachedText : null;
		}
	}

	private static bool TryGetX11Text(out string? text)
	{
		LinuxX11Clipboard.Answer answer = LinuxX11Clipboard.TryGetText(out text);
		if (answer == LinuxX11Clipboard.Answer.Unavailable)
			return false;
		// Some Wayland desktops only show their clipboard to X11 while an X11 window is in front
		if (answer == LinuxX11Clipboard.Answer.NothingCopied && IsWaylandSession() && !IsDesktop("GNOME"))
			return false;
		if (text is not null)
			CacheText(text);
		return true;
	}

	private static bool PrefersTools() => IsWaylandSession() && Array.Exists(ToolDesktops, IsDesktop);

	private static bool IsDesktop(string name) =>
		(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Contains(name, StringComparison.OrdinalIgnoreCase);

	private static void RaiseChanged()
	{
		Action? handlers = Changed;
		if (handlers is null)
			return;

		foreach (Delegate handler in handlers.GetInvocationList())
		{
			try
			{
				((Action)handler)();
			}
			catch (Exception)
			{
			}
		}
	}

	private static void CacheText(string value)
	{
		lock (Gate)
		{
			_cachedText = value;
			_hasCachedText = true;
		}
	}

	private static IReadOnlyList<ClipboardBackend> GetCandidates()
	{
		return IsWaylandSession()
			? [WlClipboard, XClip, XSel]
			: [XClip, XSel, WlClipboard];
	}

	private static bool IsWaylandSession()
	{
		return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
			|| string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);
	}

	private static bool TrySetText(ClipboardBackend backend, string text)
	{
		if (!TryCreateCommand(backend.CopyCommand, backend.CopyArguments, out ProcessCommand command, captureOutput: false))
			return false;

		try
		{
			ProcessStartInfo startInfo = new()
			{
				FileName = command.FileName,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = false,
				RedirectStandardError = false,
				StandardInputEncoding = new UTF8Encoding(false)
			};

			foreach (string argument in command.Arguments)
				startInfo.ArgumentList.Add(argument);

			using Process process = new() { StartInfo = startInfo };
			if (!process.Start())
				return false;

			process.StandardInput.Write(text);
			process.StandardInput.Flush();
			process.StandardInput.Close();

			if (!process.WaitForExit(1000))
			{
				try
				{
					process.Kill(true);
				}
				catch (Exception)
				{
				}
				return false;
			}

			return process.ExitCode == 0;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool TryGetText(ClipboardBackend backend, out string? text)
	{
		text = null;
		if (!TryCreateCommand(backend.PasteCommand, backend.PasteArguments, out ProcessCommand command))
			return false;

		try
		{
			ProcessStartInfo startInfo = new()
			{
				FileName = command.FileName,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = new UTF8Encoding(false),
				StandardErrorEncoding = new UTF8Encoding(false)
			};

			foreach (string argument in command.Arguments)
				startInfo.ArgumentList.Add(argument);

			using Process process = new() { StartInfo = startInfo };
			if (!process.Start())
				return false;

			Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
			Task<string> errorTask = process.StandardError.ReadToEndAsync();

			if (!process.WaitForExit(1000))
			{
				try
				{
					process.Kill(true);
				}
				catch (Exception)
				{
				}
				return false;
			}

			_ = errorTask.Wait(250);

			if (process.ExitCode is 126 or 127)
				return false;

			if (process.ExitCode == 0)
			{
				text = outputTask.Wait(250) ? outputTask.Result : string.Empty;
				return true;
			}

			text = string.Empty;
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool TryCreateCommand(string name, IReadOnlyList<string> arguments, out ProcessCommand command, bool captureOutput = true)
	{
		if (!LinuxFlatpakHost.IsSandboxed && Processes.FindExecutable(name) is null)
		{
			string profileBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", name);
			if (Processes.FindExecutable(profileBin) is not null)
				name = profileBin;
		}

		return LinuxFlatpakHost.TryCreateHostCommand(Processes, name, arguments, out command, captureOutput);
	}
}
