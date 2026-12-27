using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

// Copies and pastes the way every other X11 program does it. The command line tools have to be installed first, and on
// desktops like GNOME they take the keyboard for a moment, which closed the search while something was pasted into it.
internal sealed partial class LinuxX11Clipboard
{
	private const string X11 = "libX11.so.6";
	private const int PropertyNotify = 28;
	private const int SelectionClear = 29;
	private const int SelectionRequest = 30;
	private const int SelectionNotify = 31;
	private const int PropertyWasDeleted = 1;
	private const int AtomType = 4;
	private const int StringType = 31;
	private const nint PropertyChangeMask = 1 << 22;
	private const int EventSize = 192;
	private const int AnswerMilliseconds = 1000;
	private const int LargestText = 32 * 1024 * 1024;
	private const int RequestOverhead = 256;

	private static readonly object Gate = new();
	private static LinuxX11Clipboard? _shared;
	private static bool _unavailable;

	private readonly ConcurrentQueue<Action> _requests = new();
	private readonly nint _display;
	private readonly nint _window;
	private readonly nint _clipboard;
	private readonly nint _transfer;
	private readonly nint _incremental;
	private readonly nint _targets;
	private readonly nint _multiple;
	private readonly nint _saveTargets;
	private readonly nint _pairs;
	private readonly nint _nothing;
	private readonly nint _utf8;
	private readonly nint _plainUtf8;
	private readonly nint _plain;
	private readonly nint _text;
	private readonly int[] _wake = [-1, -1];
	private readonly int _largestAnswer;
	private volatile string? _owned;

	public enum Answer
	{
		Unavailable,
		NothingCopied,
		Received,
	}

	public static bool IsAvailable => Shared() is not null;

	// The text this process copied, as long as nothing else was copied since
	public static string? OwnedText
	{
		get
		{
			lock (Gate)
				return _shared?._owned;
		}
	}

	public static bool TrySetText(string text) => Shared()?.Ask(clipboard => clipboard.Own(text), false) == true;

	public static Answer TryGetText(out string? text)
	{
		text = null;
		if (Shared() is not { } clipboard)
			return Answer.Unavailable;
		(Answer answer, text) = clipboard.Ask(static source => source.Fetch(), (Answer.Received, null));
		return answer;
	}

	private static LinuxX11Clipboard? Shared()
	{
		lock (Gate)
		{
			if (_shared is not null || _unavailable)
				return _shared;
			_unavailable = true;
			if (!HostSystem.UsesLinuxHost || !LinuxWindowInterop.IsAvailable || nint.Size != 8)
				return null;
			try
			{
				nint display = XOpenDisplay(0);
				if (display == 0)
					return null;
				_shared = new LinuxX11Clipboard(display);
				_unavailable = false;
			}
			catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
			{
			}
			return _shared;
		}
	}

	private LinuxX11Clipboard(nint display)
	{
		_display = display;
		_window = XCreateSimpleWindow(display, XDefaultRootWindow(display), -1, -1, 1, 1, 0, 0, 0);
		_clipboard = XInternAtom(display, "CLIPBOARD", false);
		_transfer = XInternAtom(display, "VOIDSTRAP_CLIPBOARD", false);
		_incremental = XInternAtom(display, "INCR", false);
		_targets = XInternAtom(display, "TARGETS", false);
		_multiple = XInternAtom(display, "MULTIPLE", false);
		_saveTargets = XInternAtom(display, "SAVE_TARGETS", false);
		_pairs = XInternAtom(display, "ATOM_PAIR", false);
		_nothing = XInternAtom(display, "NULL", false);
		_utf8 = XInternAtom(display, "UTF8_STRING", false);
		_plainUtf8 = XInternAtom(display, "text/plain;charset=utf-8", false);
		_plain = XInternAtom(display, "text/plain", false);
		_text = XInternAtom(display, "TEXT", false);
		long units = XExtendedMaxRequestSize(display);
		_largestAnswer = (int)Math.Min((units > 0 ? units : XMaxRequestSize(display)) * 4 - RequestOverhead, LargestText);
		_ = XSelectInput(display, _window, PropertyChangeMask);
		_ = XFlush(display);
		_ = Pipe(_wake, UnixSystem.OpenCloseOnExec | UnixSystem.OpenNonBlocking);
		new Thread(Run) { IsBackground = true, Name = "Voidstrap clipboard" }.Start();
	}

	// Only the thread of the clipboard talks to the X server, so a program that never answers cannot hold up a window for good
	private T Ask<T>(Func<LinuxX11Clipboard, T> question, T otherwise)
	{
		TaskCompletionSource<T> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_requests.Enqueue(() =>
		{
			try
			{
				answer.TrySetResult(question(this));
			}
			catch (Exception)
			{
				answer.TrySetResult(otherwise);
			}
		});
		_ = Write(_wake[1], [1], 1);
		return answer.Task.Wait(AnswerMilliseconds * 2) ? answer.Task.Result : otherwise;
	}

	private void Run()
	{
		nint buffer = Marshal.AllocHGlobal(EventSize);
		try
		{
			while (true)
			{
				while (_requests.TryDequeue(out Action? request))
					request();
				if (!TakeEvent(buffer))
					Sleep(-1);
			}
		}
		catch (Exception)
		{
			lock (Gate)
			{
				_owned = null;
				_shared = null;
			}
		}
		finally
		{
			Marshal.FreeHGlobal(buffer);
		}
	}

	private void Sleep(int milliseconds)
	{
		if (_wake[0] < 0 && milliseconds < 0)
			milliseconds = 50;
		PollDescriptor[] sources = [new() { File = XConnectionNumber(_display), Events = 1 }, new() { File = _wake[0], Events = 1 }];
		if (Poll(sources, (nuint)sources.Length, milliseconds) > 0 && sources[1].Returned != 0)
			_ = Read(_wake[0], new byte[64], 64);
	}

	private bool TakeEvent(nint buffer)
	{
		if (XPending(_display) == 0)
			return false;
		_ = XNextEvent(_display, buffer);
		switch (Marshal.ReadInt32(buffer))
		{
			case SelectionRequest:
				Reply(Marshal.ReadIntPtr(buffer, 40), Marshal.ReadIntPtr(buffer, 48), Marshal.ReadIntPtr(buffer, 56), Marshal.ReadIntPtr(buffer, 64), Marshal.ReadIntPtr(buffer, 72));
				break;
			case SelectionClear when Marshal.ReadIntPtr(buffer, 40) == _clipboard && XGetSelectionOwner(_display, _clipboard) != _window:
				_owned = null;
				break;
		}
		return true;
	}

	private bool Own(string text)
	{
		_owned = text;
		_ = XSetSelectionOwner(_display, _clipboard, _window, 0);
		bool owned = XGetSelectionOwner(_display, _clipboard) == _window;
		if (!owned)
			_owned = null;
		return owned;
	}

	private void Reply(nint requestor, nint selection, nint target, nint property, nint time)
	{
		if (property == 0)
			property = target;
		bool given = selection == _clipboard && Give(requestor, target, property);
		SelectionEvent answer = new()
		{
			Type = SelectionNotify,
			Sent = 1,
			Display = _display,
			Requestor = requestor,
			Selection = selection,
			Target = target,
			Property = given ? property : 0,
			Time = time,
		};
		_ = XSendEvent(_display, requestor, false, 0, ref answer);
		_ = XFlush(_display);
	}

	private bool Give(nint requestor, nint target, nint property)
	{
		if (_owned is not { } text)
			return false;
		if (target == _targets)
		{
			nint[] offered = [_targets, _multiple, _saveTargets, _utf8, _plainUtf8, _text, StringType, _plain];
			_ = XChangeAtoms(_display, requestor, property, AtomType, 32, 0, offered, offered.Length);
			return true;
		}
		if (target == _saveTargets)
		{
			_ = XChangeAtoms(_display, requestor, property, _nothing, 32, 0, [0], 0);
			return true;
		}
		if (target == _multiple)
			return GiveSeveral(requestor, property);
		Encoding? encoding =
			target == StringType ? Encoding.Latin1
			: target == _utf8 || target == _plainUtf8 || target == _plain || target == _text ? Encoding.UTF8
			: null;
		if (encoding is null || encoding.GetByteCount(text) > _largestAnswer)
			return false;
		byte[] content = encoding.GetBytes(text);
		_ = XChangeBytes(_display, requestor, property, target == _text ? _utf8 : target, 8, 0, content, content.Length);
		return true;
	}

	private bool GiveSeveral(nint requestor, nint property)
	{
		if (XGetWindowProperty(_display, requestor, property, 0, 512, false, _pairs, out _, out int format, out ulong count, out _, out nint data) != 0 || data == 0)
			return false;
		nint[] pairs = new nint[format == 32 ? (int)count / 2 * 2 : 0];
		Marshal.Copy(data, pairs, 0, pairs.Length);
		_ = XFree(data);
		if (pairs.Length == 0)
			return false;
		for (int i = 0; i < pairs.Length; i += 2)
		{
			if (pairs[i] == _multiple || pairs[i + 1] == 0 || !Give(requestor, pairs[i], pairs[i + 1]))
				pairs[i + 1] = 0;
		}
		_ = XChangeAtoms(_display, requestor, property, _pairs, 32, 0, pairs, pairs.Length);
		return true;
	}

	private (Answer Answer, string? Text) Fetch()
	{
		if (_owned is { } own)
			return (Answer.Received, own);
		if (XGetSelectionOwner(_display, _clipboard) == 0)
			return (Answer.NothingCopied, null);
		nint buffer = Marshal.AllocHGlobal(EventSize);
		try
		{
			foreach (nint target in new nint[] { _utf8, _plainUtf8, StringType })
			{
				_ = XDeleteProperty(_display, _window, _transfer);
				_ = XConvertSelection(_display, _clipboard, target, _transfer, _window, 0);
				_ = XFlush(_display);
				if (!WaitFor(buffer, SelectionNotify, target))
					break;
				if (Marshal.ReadIntPtr(buffer, 56) == 0)
					continue;
				byte[] content = TakeTransfer(out nint type);
				if (type == _incremental)
					content = TakeParts(buffer);
				return (Answer.Received, (target == StringType ? Encoding.Latin1 : Encoding.UTF8).GetString(content));
			}
			return (Answer.Received, null);
		}
		finally
		{
			Marshal.FreeHGlobal(buffer);
		}
	}

	private bool WaitFor(nint buffer, int type, nint target = 0)
	{
		long deadline = Environment.TickCount64 + AnswerMilliseconds;
		while (true)
		{
			while (TakeEvent(buffer))
			{
				if (Marshal.ReadInt32(buffer) != type)
					continue;
				bool expected =
					type == SelectionNotify
						? Marshal.ReadIntPtr(buffer, 48) == target
						: Marshal.ReadIntPtr(buffer, 40) == _transfer && Marshal.ReadInt32(buffer, 56) != PropertyWasDeleted;
				if (expected)
					return true;
			}
			int left = (int)(deadline - Environment.TickCount64);
			if (left <= 0)
				return false;
			Sleep(left);
		}
	}

	private byte[] TakeParts(nint buffer)
	{
		using MemoryStream content = new();
		while (content.Length < LargestText && WaitFor(buffer, PropertyNotify))
		{
			byte[] part = TakeTransfer(out _);
			if (part.Length == 0)
				break;
			content.Write(part);
		}
		return content.ToArray();
	}

	private byte[] TakeTransfer(out nint type)
	{
		if (XGetWindowProperty(_display, _window, _transfer, 0, LargestText / 4, true, 0, out type, out int format, out ulong count, out _, out nint data) != 0 || data == 0)
			return [];
		byte[] content = new byte[format == 8 ? (int)count : 0];
		Marshal.Copy(data, content, 0, content.Length);
		_ = XFree(data);
		return content;
	}

	[StructLayout(LayoutKind.Sequential, Size = EventSize)]
	private struct SelectionEvent
	{
		public int Type;
		public nuint Serial;
		public int Sent;
		public nint Display;
		public nint Requestor;
		public nint Selection;
		public nint Target;
		public nint Property;
		public nint Time;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct PollDescriptor
	{
		public int File;
		public short Events;
		public short Returned;
	}

	[LibraryImport(X11)]
	private static partial nint XOpenDisplay(nint name);

	[LibraryImport(X11)]
	private static partial nint XDefaultRootWindow(nint display);

	[LibraryImport(X11)]
	private static partial nint XCreateSimpleWindow(nint display, nint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);

	[LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint XInternAtom(nint display, string name, [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);

	[LibraryImport(X11)]
	private static partial int XSelectInput(nint display, nint window, nint mask);

	[LibraryImport(X11)]
	private static partial int XConnectionNumber(nint display);

	[LibraryImport(X11)]
	private static partial nint XExtendedMaxRequestSize(nint display);

	[LibraryImport(X11)]
	private static partial nint XMaxRequestSize(nint display);

	[LibraryImport(X11)]
	private static partial int XPending(nint display);

	[LibraryImport(X11)]
	private static partial int XNextEvent(nint display, nint buffer);

	[LibraryImport(X11)]
	private static partial int XFlush(nint display);

	[LibraryImport(X11)]
	private static partial int XSetSelectionOwner(nint display, nint selection, nint owner, nint time);

	[LibraryImport(X11)]
	private static partial nint XGetSelectionOwner(nint display, nint selection);

	[LibraryImport(X11)]
	private static partial int XConvertSelection(nint display, nint selection, nint target, nint property, nint requestor, nint time);

	[LibraryImport(X11)]
	private static partial int XSendEvent(nint display, nint window, [MarshalAs(UnmanagedType.Bool)] bool propagate, nint mask, ref SelectionEvent message);

	[LibraryImport(X11)]
	private static partial int XDeleteProperty(nint display, nint window, nint property);

	[LibraryImport(X11, EntryPoint = "XChangeProperty")]
	private static partial int XChangeAtoms(nint display, nint window, nint property, nint type, int format, int mode, [In] nint[] data, int count);

	[LibraryImport(X11, EntryPoint = "XChangeProperty")]
	private static partial int XChangeBytes(nint display, nint window, nint property, nint type, int format, int mode, [In] byte[] data, int count);

	[LibraryImport(X11)]
	private static partial int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, [MarshalAs(UnmanagedType.Bool)] bool delete, nint requested, out nint type, out int format, out ulong count, out ulong remaining, out nint data);

	[LibraryImport(X11)]
	private static partial int XFree(nint data);

	[LibraryImport("libc", EntryPoint = "pipe2")]
	private static partial int Pipe([Out] int[] ends, int flags);

	[LibraryImport("libc", EntryPoint = "poll")]
	private static partial int Poll([In, Out] PollDescriptor[] sources, nuint count, int timeout);

	[LibraryImport("libc", EntryPoint = "read")]
	private static partial nint Read(int file, [Out] byte[] buffer, nuint count);

	[LibraryImport("libc", EntryPoint = "write")]
	private static partial nint Write(int file, [In] byte[] buffer, nuint count);
}
