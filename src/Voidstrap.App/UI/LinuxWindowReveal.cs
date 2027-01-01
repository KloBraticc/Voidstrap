using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static class LinuxWindowReveal
{
#if CROSSPLAT
	private static readonly TimeSpan RevealDeadline = TimeSpan.FromSeconds(8);
	private static readonly ConditionalWeakTable<Window, Pending> PendingWindows = new();

	internal static bool IsPending(Window window) => PendingWindows.TryGetValue(window, out _);

	internal static readonly MethodInfo? InitializeHidden = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetMethod(
		"InitializeHidden",
		BindingFlags.Instance | BindingFlags.NonPublic
	);

	private static readonly bool Disabled = Environment.GetEnvironmentVariable("VOIDSTRAP_WINDOW_REVEAL") == "0";

	private static bool _sessionDisabled;

	private static void DisableForSession(string reason)
	{
		if (_sessionDisabled)
			return;
		_sessionDisabled = true;
		App.Logger.WriteLine("LinuxWindowReveal", "Showing windows right away for the rest of this session: " + reason);
	}

	private static bool _overlayReported;

	private static bool PrepareOverlay(Window window, System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (InitializeHidden is null || !Voidstrap.Integrations.Overlays.LinuxOverlaySurface.IsOverlayWindow(window))
			return false;

		try
		{
			InitializeHidden.Invoke(host, null);
			nint handle = host.SilkWindow?.Native?.X11 is { } x11 ? (nint)x11.Window : 0;
			if (handle == 0 || !Voidstrap.Platform.Linux.LinuxWindowInterop.TryPrepareUnmappedOverlayWindow(handle))
				return true;
			if (window is Elements.Overlay.SessionPanelWindow panel)
				panel.PrepareEntrance(handle);
			if (!_overlayReported)
			{
				_overlayReported = true;
				App.Logger.WriteLine(
					"LinuxWindowReveal",
					"Overlay windows open unmanaged so they never take focus from the game, first one is " + window.Title
				);
			}
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxWindowReveal", "Could not prepare the overlay window " + window.Title + ": " + ex.Message);
		}
		return true;
	}

	private static void PrepareDialog(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (InitializeHidden is null)
			return;

		try
		{
			InitializeHidden.Invoke(host, null);
			nint handle = host.SilkWindow?.Native?.X11 is { } x11 ? (nint)x11.Window : 0;
			if (handle != 0)
				Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetDialogWindowType(handle);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxWindowReveal", "Could not mark the launch window as a dialog: " + ex.Message);
		}
	}

	private static void PrepareNonTaskbar(Window window, System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (InitializeHidden is null || window.ShowInTaskbar)
			return;

		try
		{
			InitializeHidden.Invoke(host, null);
			nint handle = host.SilkWindow?.Native?.X11 is { } x11 ? (nint)x11.Window : 0;
			if (handle != 0)
				Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetHiddenFromShell(handle);
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxWindowReveal", "Could not hide the taskbar entry for " + window.Title + ": " + ex.Message);
		}
	}

	// The windows on a Wayland desktop are X11 windows too, as long as the desktop offers X11
	private static bool OpensWaylandWindows() =>
		!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
		&& (
			string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))
			|| string.Equals(
				Environment.GetEnvironmentVariable("PROGPU_WPF_LINUX_WINDOWING"),
				"wayland",
				StringComparison.OrdinalIgnoreCase
			)
		);

	// App windows are only see-through for their round corners, menus and overlays decide themselves when they appear
	private static bool IsRoundedAppWindow(Window window) =>
		window is Elements.Base.WpfUiWindow { ShowInTaskbar: true } && !RoundedWindowChrome.IsOverlaySurface(window);

	internal static void Prepare(object window, System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		if (window is Window overlay && PrepareOverlay(overlay, host))
			return;

		if (window is Window nonTaskbar && !nonTaskbar.ShowInTaskbar)
			PrepareNonTaskbar(nonTaskbar, host);

		if (OpensWaylandWindows())
			return;

		bool dialog = window is IBootstrapperDialog;
		if (Voidstrap.Platform.Linux.LinuxSteamOS.Current.IsGameMode)
		{
			try
			{
				InitializeHidden?.Invoke(host, null);
				if (host.SilkWindow?.Native?.X11 is { } x11)
					Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetSteamGame((nint)x11.Window);
			}
			catch (Exception ex)
			{
				App.Logger.WriteWarning("LinuxWindowReveal", "Could not associate the window with Steam: " + ex.Message);
			}
			return;
		}
		if (
			Disabled
			|| _sessionDisabled
			|| Voidstrap.Utility.LinuxStartup.SafeMode
			|| InitializeHidden is null
			|| window is not Window wpf
			|| (wpf.AllowsTransparency && !IsRoundedAppWindow(wpf))
			|| wpf.WindowState == System.Windows.WindowState.Minimized
		)
		{
			if (dialog)
				PrepareDialog(host);
			return;
		}

		nint handle = 0;
		try
		{
			InitializeHidden.Invoke(host, null);
			handle = host.SilkWindow?.Native?.X11 is { } x11 ? (nint)x11.Window : 0;
			if (handle == 0)
				return;

			if (dialog)
				Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetDialogWindowType(handle);

			if (!wpf.AllowsTransparency)
				Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowBackground(handle, ResolveBackground());
			if (!Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowOpacity(handle, 0.0))
				return;

			new Pending(wpf, host, handle).Start();
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning("LinuxWindowReveal", "Could not prepare the window reveal: " + ex.Message);
			DisableForSession("preparing a window failed");
			if (handle != 0)
				Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowOpacity(handle, 1.0);
		}
	}

	internal static void PrepareMac(object window, System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		const string LOG_IDENT = "LinuxWindowReveal::PrepareMac";
		if (
			Disabled
			|| _sessionDisabled
			|| InitializeHidden is null
			|| window is not Elements.Base.WpfUiWindow { ShowInTaskbar: true } wpf
			|| RoundedWindowChrome.IsOverlaySurface(wpf)
			|| wpf.WindowState == System.Windows.WindowState.Minimized
		)
			return;

		nint handle = 0;
		try
		{
			InitializeHidden.Invoke(host, null);
			handle = host.SilkWindow?.Native?.Cocoa ?? 0;
			if (handle == 0)
				return;
			TrySetOpacity(handle, 0.0);
			new Pending(wpf, host, handle).Start();
		}
		catch (Exception ex)
		{
			App.Logger.WriteWarning(LOG_IDENT, "Could not prepare the window reveal: " + ex.GetBaseException().Message);
			DisableForSession("preparing a window failed");
			TrySetOpacity(handle, 1.0);
		}
	}

	private static bool TrySetOpacity(nint handle, double opacity)
	{
		if (!OperatingSystem.IsMacOS())
			return Voidstrap.Integrations.Overlays.LinuxGameOverlay.SetWindowOpacity(handle, opacity);
		Voidstrap.Platform.MacOS.MacOSOverlayWindow.SetOpacity(handle, opacity);
		return true;
	}

	private static uint ResolveBackground()
	{
		if (Application.Current?.TryFindResource("WindowBackgroundColorPrimary") is Color color)
			return (uint)((color.R << 16) | (color.G << 8) | color.B);
		return 0x1C1C1C;
	}

	private sealed class Pending
	{
		private readonly Window _window;
		private readonly System.Windows.Media.ProGPU.ProGpuWpfWindowHost _host;
		private readonly nint _handle;
		private DispatcherTimer? _deadline;
		private readonly System.Diagnostics.Stopwatch _elapsed = System.Diagnostics.Stopwatch.StartNew();
		private bool _done;
		private bool _revealQueued;

		internal Pending(Window window, System.Windows.Media.ProGPU.ProGpuWpfWindowHost host, nint handle)
		{
			_window = window;
			_host = host;
			_handle = handle;
		}

		internal void Start()
		{
			PendingWindows.Add(_window, this);
			CompositionTarget.Rendering += OnRendering;
			_window.Closed += OnClosed;
			_deadline = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher) { Interval = RevealDeadline };
			_deadline.Tick += OnDeadline;
			_deadline.Start();
		}

		private void OnRendering(object? sender, EventArgs e)
		{
			try
			{
				if (!_revealQueued && _host.PresentedFrameCount > 0)
				{
					_revealQueued = true;
					_ = _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RevealAfterFrame));
				}
			}
			catch (Exception ex)
			{
				DisableForSession("reading the frame count failed, " + ex.Message);
				Reveal("an error");
			}
		}

		private void OnDeadline(object? sender, EventArgs e)
		{
			if (_host.PresentedFrameCount > 0)
			{
				RevealAfterFrame();
				return;
			}
			DisableForSession("a window drew no frame in time");
			Reveal("the deadline");
		}

		private void RevealAfterFrame()
		{
			if (_done)
				return;
			if (!OperatingSystem.IsMacOS())
				LinuxGraphicsWarmup.Prepare(_host);
			Reveal("its first frame");
		}

		private void OnClosed(object? sender, EventArgs e)
		{
			Finish();
		}

		private void Reveal(string reason)
		{
			if (_done)
				return;
			try
			{
				Finish();
			}
			catch (Exception ex)
			{
				App.Logger.WriteWarning("LinuxWindowReveal", "Could not stop watching the window: " + ex.Message);
			}
			if (!TrySetOpacity(_handle, 1.0))
			{
				DisableForSession("the window could not be made visible");
				LinuxUiPerformance.FirstPresented(_window, _elapsed.ElapsedMilliseconds);
				return;
			}
			App.Logger.WriteLine(
				"LinuxWindowReveal",
				"Showed " + _window.GetType().Name + " after " + _elapsed.ElapsedMilliseconds + " ms on " + reason
			);
			LinuxUiPerformance.FirstPresented(_window, _elapsed.ElapsedMilliseconds);
		}

		private void Finish()
		{
			_done = true;
			PendingWindows.Remove(_window);
			CompositionTarget.Rendering -= OnRendering;
			_window.Closed -= OnClosed;
			if (_deadline is null)
				return;
			_deadline.Stop();
			_deadline.Tick -= OnDeadline;
			_deadline = null;
		}
	}
#else
    internal static bool IsPending(Window window) => false;
#endif
}
