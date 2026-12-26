using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static class LinuxWindowUpdatePump
{
    internal static void Attach(Window window)
    {
#if CROSSPLAT
		if (Volatile.Read(ref _shuttingDown) != 0 || (!Voidstrap.Utility.Platform.UsesLinuxHost && !OperatingSystem.IsMacOS()) || Pumps.TryGetValue(window, out _))
			return;

		Pump pump = new(window);
		Pumps.Add(window, pump);
		lock (ActiveSync)
			ActivePumps.Add(pump);
#endif
    }

    internal static void Show(Window window)
    {
#if CROSSPLAT
		if (!Voidstrap.Utility.Platform.UsesLinuxHost || FlushingField is not { } flushing || ActivationProperty is not { } activationOf)
		{
			window.Show();
			return;
		}
		object? held = null;
		void Hold(object? sender, EventArgs e)
		{
			if (held is null && activationOf.GetValue(window) is { } activation && flushing.GetValue(activation) is false)
			{
				flushing.SetValue(activation, true);
				held = activation;
			}
		}
		Hold(null, EventArgs.Empty);
		window.SourceInitialized += Hold;
		try
		{
			window.Show();
		}
		finally
		{
			window.SourceInitialized -= Hold;
			if (held != null)
				flushing.SetValue(held, false);
		}
#else
        window.Show();
#endif
    }

    internal static void StopAllForShutdown()
    {
#if CROSSPLAT
		Volatile.Write(ref _shuttingDown, 1);
		Dispatcher? dispatcher = Application.Current?.Dispatcher;
		if (dispatcher is null || dispatcher.CheckAccess())
		{
			StopAllOnDispatcher();
			return;
		}
		if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
		{
			try
			{
				_ = dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(StopAllOnDispatcher));
			}
			catch (Exception)
			{
			}
		}
#endif
    }

#if CROSSPLAT
	private static readonly ConditionalWeakTable<Window, Pump> Pumps = new();

	private static readonly ConditionalWeakTable<object, object> GuardedActivations = new();

	private static readonly object ActiveSync = new();

	private static readonly HashSet<Pump> ActivePumps = [];

	private static int _shuttingDown;

	private static void StopAllOnDispatcher()
	{
		Pump[] snapshot;
		lock (ActiveSync)
		{
			snapshot = [.. ActivePumps];
			ActivePumps.Clear();
		}
		foreach (Pump pump in snapshot)
			pump.StopForShutdown();
	}

	private static readonly EventInfo? UpdateTickEvent = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetEvent(
		"UpdateTick",
		BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
	);

	private static readonly MethodInfo? AddUpdateTick = UpdateTickEvent?.GetAddMethod(true);

	private static readonly MethodInfo? RemoveUpdateTick = UpdateTickEvent?.GetRemoveMethod(true);

	private static readonly TimeSpan FallbackInterval = TimeSpan.FromMilliseconds(16);

	private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(16);

	private static readonly TimeSpan IdlePanelInterval = TimeSpan.FromMilliseconds(48);

	private static readonly TimeSpan PassiveInterval = TimeSpan.FromMilliseconds(250);

	private static readonly EventInfo? RenderWakeupEvent = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetEvent(
		"RenderWakeupRequested",
		BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
	);

	private static readonly MethodInfo? AddRenderWakeup = RenderWakeupEvent?.GetAddMethod(true);

	private static readonly MethodInfo? RemoveRenderWakeup = RenderWakeupEvent?.GetRemoveMethod(true);

	private static readonly PropertyInfo? ActivationProperty = typeof(Window).GetProperty(
		"PortableWindowActivation",
		BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
	);

	private static readonly MethodInfo? IdleFlushMethod = typeof(System.Windows.Media.ProGPU.WpfPortableWindowActivation).GetMethod(
		"OnHostRenderWakeupRequested",
		BindingFlags.Instance | BindingFlags.NonPublic
	);

	private static readonly FieldInfo? FlushingField = typeof(System.Windows.Media.ProGPU.WpfPortableWindowActivation).GetField(
		"_isFlushingWpfDispatcher",
		BindingFlags.Instance | BindingFlags.NonPublic
	);

	private static readonly FieldInfo? NativeLoopRunningField = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetField(
		"_isNativeLoopRunning",
		BindingFlags.Instance | BindingFlags.NonPublic
	);

	private static readonly MethodInfo? DisposeDeferredNativeWindow = typeof(System.Windows.Media.ProGPU.ProGpuWpfWindowHost).GetMethod(
		"DisposeDeferredNativeWindowIfNeeded",
		BindingFlags.Instance | BindingFlags.NonPublic
	);

	private static bool RunsNativeLoop(System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
	{
		return NativeLoopRunningField is null || NativeLoopRunningField.GetValue(host) is true;
	}

	private sealed class Pump
	{
		private readonly Window _window;
		private readonly List<System.Windows.Media.ProGPU.ProGpuWpfWindowHost> _owners = [];
		private readonly EventHandler _ownerTick;
		private System.Windows.Media.ProGPU.ProGpuWpfWindowHost? _host;
		private DispatcherTimer? _fallback;
		private static bool _updating;
		private static bool _updateQueued;
		private static readonly HashSet<Pump> Pending = [];
		private long _lastOwnerTick;
		private bool _stopped;
		private Delegate? _renderWakeup;
		private System.Windows.Media.ProGPU.ProGpuWpfWindowHost? _wakeupHost;
		private int _wakeups;
		private int _wakeupQueued;
		private bool _wakeupsLogged;
		private bool _fallbackLogged;

		internal Pump(Window window)
		{
			_window = window;
			_ownerTick = OnOwnerUpdateTick;
			window.Loaded += OnLoaded;
			window.IsVisibleChanged += OnVisibleChanged;
			window.Activated += OnActivated;
			window.PreviewMouseDown += OnPreviewMouseDown;
			window.Closing += OnClosing;
			window.Closed += OnClosed;
		}

		private void OnClosing(object? sender, CancelEventArgs e)
		{
			if (!e.Cancel)
				Unsubscribe();
		}

		internal void StopForShutdown()
		{
			_stopped = true;
			Unsubscribe();
		}

		private void OnLoaded(object sender, RoutedEventArgs e) => Subscribe();

		private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
		{
			if (e.NewValue is true)
				Subscribe();
			else
				Unsubscribe();
		}

		private void OnActivated(object? sender, EventArgs e)
		{
			Subscribe();
		}

		private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
		{
			Subscribe();
		}

		private static bool IsShuttingDown => Volatile.Read(ref _shuttingDown) != 0;

		private void Subscribe()
		{
			if (IsShuttingDown || _stopped || !_window.IsVisible || _window.Dispatcher.HasShutdownStarted || _window.Dispatcher.HasShutdownFinished)
				return;

			try
			{
				if (
					_host is null
					&& (!System.Windows.Media.ProGPU.ProGpuWpfDiagnostics.TryGetWindowHost(_window, out _host) || _host is null)
				)
					return;

				SubscribeRenderWakeup();
				GuardIdleFlush(_window);

				if (AddUpdateTick is null || RemoveUpdateTick is null)
				{
					StartFallback();
					return;
				}

				if (_updating)
				{
					StartFallback();
					return;
				}

				Application? application = Application.Current;
				if (application is null)
					return;

				for (int index = _owners.Count - 1; index >= 0; index--)
				{
					if (RunsNativeLoop(_owners[index]))
						continue;
					RemoveUpdateTick.Invoke(_owners[index], [_ownerTick]);
					_owners.RemoveAt(index);
				}

				if (NativeLoopRunningField is not null && RunsNativeLoop(_host))
					return;

				StartFallback();

				foreach (Window other in application.Windows)
				{
					if (
						ReferenceEquals(other, _window)
						|| !System.Windows.Media.ProGPU.ProGpuWpfDiagnostics.TryGetWindowHost(
							other,
							out System.Windows.Media.ProGPU.ProGpuWpfWindowHost? owner
						)
						|| owner is null
						|| ReferenceEquals(owner, _host)
						|| _owners.Contains(owner)
						|| !RunsNativeLoop(owner)
					)
						continue;

					AddUpdateTick.Invoke(owner, [_ownerTick]);
					_owners.Add(owner);
				}
			}
			catch (Exception ex)
			{
				Stop("the window hosts could not be read, " + ex.Message);
			}
		}

		private bool IsIdlePanel =>
			_renderWakeup != null
			&& Voidstrap.Utility.Platform.UsesLinuxHost
			&& _window is Elements.Overlay.SessionPanelWindow
			&& !_window.IsActive
			&& !_window.IsMouseOver
			&& !_window.IsMouseCaptureWithin
			&& !_window.IsKeyboardFocusWithin;

		private TimeSpan CurrentInterval =>
			_renderWakeup != null && PortableOverlay.IsPassive(_window) ? PassiveInterval
			: IsIdlePanel ? IdlePanelInterval
			: FallbackInterval;

		private void SubscribeRenderWakeup()
		{
			if (
				_renderWakeup != null
				|| _host is null
				|| AddRenderWakeup is null
				|| RenderWakeupEvent?.EventHandlerType is not { } handlerType
			)
				return;
			try
			{
				MethodInfo invoke = handlerType.GetMethod("Invoke")!;
				System.Linq.Expressions.ParameterExpression[] parameters =
				[
					.. Array.ConvertAll(
						invoke.GetParameters(),
						parameter => System.Linq.Expressions.Expression.Parameter(parameter.ParameterType, parameter.Name)
					),
				];
				System.Linq.Expressions.MethodCallExpression call = System.Linq.Expressions.Expression.Call(
					System.Linq.Expressions.Expression.Constant(this),
					typeof(Pump).GetMethod(nameof(OnRenderWakeup), BindingFlags.Instance | BindingFlags.NonPublic)!
				);
				Delegate handler = System.Linq.Expressions.Expression.Lambda(handlerType, call, parameters).Compile();
				AddRenderWakeup.Invoke(_host, [handler]);
				_renderWakeup = handler;
				_wakeupHost = _host;
			}
			catch (Exception ex)
			{
				_renderWakeup = null;
				App.Logger?.WriteLine(
					"LinuxWindowUpdatePump",
					_window.GetType().Name + " keeps the steady pump because render wakeups are unavailable, " + ex.Message
				);
			}
		}

		private void UnsubscribeRenderWakeup()
		{
			if (_renderWakeup is null || _wakeupHost is null)
				return;
			try
			{
				RemoveRenderWakeup?.Invoke(_wakeupHost, [_renderWakeup]);
			}
			catch (Exception) { }
			_renderWakeup = null;
			_wakeupHost = null;
		}

		private void OnRenderWakeup()
		{
			if (_window.Dispatcher.CheckAccess())
			{
				OnRenderWakeupOnDispatcher();
				return;
			}
			if (!_window.Dispatcher.HasShutdownStarted && Interlocked.Exchange(ref _wakeupQueued, 1) == 0)
				_window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FlushRenderWakeup));
		}

		private void FlushRenderWakeup()
		{
			Interlocked.Exchange(ref _wakeupQueued, 0);
			OnRenderWakeupOnDispatcher();
		}

		private void OnRenderWakeupOnDispatcher()
		{
			if (IsShuttingDown || _stopped || !_window.IsVisible)
				return;
			_wakeups++;
			QueueUpdate();
		}

		private void StartFallback()
		{
			if (IsShuttingDown || _stopped)
				return;
			if (_fallback is not null)
			{
				TimeSpan interval = CurrentInterval;
				if (_fallback.Interval != interval)
					_fallback.Interval = interval;
				if (!_fallback.IsEnabled)
					_fallback.Start();
				return;
			}

			_fallback = new DispatcherTimer(DispatcherPriority.Input, _window.Dispatcher) { Interval = CurrentInterval };
			_fallback.Tick += OnFallbackTick;
			_fallback.Start();
			if (!_fallbackLogged)
			{
				_fallbackLogged = true;
				App.Logger?.WriteLine(
					"LinuxWindowUpdatePump",
					_window.GetType().Name + " uses a fallback pump while no native owner loop is running"
				);
			}
		}

		private void OnFallbackTick(object? sender, EventArgs e)
		{
			if (IsShuttingDown || _stopped || !_window.IsVisible || _window.Dispatcher.HasShutdownStarted || _window.Dispatcher.HasShutdownFinished)
			{
				_fallback?.Stop();
				return;
			}

			TimeSpan interval = CurrentInterval;
			if (_fallback is not null && _fallback.Interval != interval)
				_fallback.Interval = interval;
			if (!_wakeupsLogged && _wakeups >= 20 && interval == PassiveInterval)
			{
				_wakeupsLogged = true;
				App.Logger?.WriteLine(
					"LinuxWindowUpdatePump",
					_window.GetType().Name + " is passive and redraws on render requests, " + _wakeups + " so far"
				);
			}

			if (HasRecentOwnerTick())
				return;

			QueueUpdate();
		}

		private bool HasRecentOwnerTick() =>
			_lastOwnerTick != 0 && Stopwatch.GetElapsedTime(_lastOwnerTick) < (IsIdlePanel ? IdlePanelInterval : ActiveInterval) && _owners.Exists(RunsNativeLoop);

		private void OnOwnerUpdateTick(object? sender, EventArgs e)
		{
			if (_lastOwnerTick != 0 && IsIdlePanel && Stopwatch.GetElapsedTime(_lastOwnerTick) < IdlePanelInterval)
				return;
			_lastOwnerTick = Stopwatch.GetTimestamp();
			QueueUpdate();
		}

		private void QueueUpdate()
		{
			if (
				IsShuttingDown
				|| _stopped
				|| _host is null
				|| !_window.IsVisible
				|| RunsNativeLoop(_host)
				|| _window.Dispatcher.HasShutdownStarted
				|| _window.Dispatcher.HasShutdownFinished
			)
				return;
			Pending.Add(this);
			ScheduleUpdates();
		}

		private static void ScheduleUpdates()
		{
			if (IsShuttingDown || _updating || _updateQueued || Pending.Count == 0)
				return;
			foreach (Pump pump in Pending)
			{
				if (pump._window.Dispatcher.HasShutdownStarted || pump._window.Dispatcher.HasShutdownFinished)
					continue;
				_updateQueued = true;
				pump._window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FlushUpdates));
				break;
			}
		}

		private static void FlushUpdates()
		{
			_updateQueued = false;
			if (IsShuttingDown || _updating)
				return;
			Pump[] batch = [.. Pending];
			Pending.Clear();
			GuardIdleFlushes();
			_updating = true;
			try
			{
				foreach (Pump pump in batch)
				{
					if (IsShuttingDown)
						break;
					Pending.Remove(pump);
					pump.Update();
				}
			}
			finally
			{
				_updating = false;
				if (!IsShuttingDown)
					ScheduleUpdates();
				else
					Pending.Clear();
			}
		}

		private static void GuardIdleFlushes()
		{
			if (Application.Current is not { } application)
				return;
			foreach (Window window in application.Windows)
				GuardIdleFlush(window);
		}

		private static void GuardIdleFlush(Window window)
		{
			if (
				IdleFlushMethod is null
				|| AddRenderWakeup is null
				|| RemoveRenderWakeup is null
				|| !Voidstrap.Utility.Platform.UsesLinuxHost
				|| ActivationProperty?.GetValue(window) is not System.Windows.Media.ProGPU.WpfPortableWindowActivation activation
				|| GuardedActivations.TryGetValue(activation, out _)
			)
				return;
			try
			{
				if (!System.Windows.Media.ProGPU.ProGpuWpfDiagnostics.TryGetWindowHost(window, out System.Windows.Media.ProGPU.ProGpuWpfWindowHost? host) || host is null)
					return;
				EventHandler flush = IdleFlushMethod.CreateDelegate<EventHandler>(activation);
				EventHandler guarded = (sender, e) =>
				{
					if (!_updating && RunsNativeLoop(host))
						flush(sender, e);
				};
				GuardedActivations.Add(activation, activation);
				RemoveRenderWakeup.Invoke(host, [flush]);
				AddRenderWakeup.Invoke(host, [guarded]);
			}
			catch (Exception ex)
			{
				App.Logger?.WriteLine(
					"LinuxWindowUpdatePump",
					window.GetType().Name + " still waits for idle work on every render request, " + ex.Message
				);
			}
		}

		private void Update()
		{
			if (
				IsShuttingDown
				|| _stopped
				|| _host is null
				|| !_window.IsVisible
				|| RunsNativeLoop(_host)
				|| _window.Dispatcher.HasShutdownStarted
				|| _window.Dispatcher.HasShutdownFinished
				|| Application.Current is null
			)
				return;
			if (!LinuxSharedGpuDevice.CanHostRender(_host))
			{
				if (!LinuxSharedGpuDevice.TryRecoverHost(_host))
					Stop("the graphics target is unavailable");
				return;
			}
			bool ownsFrame = false;
			try
			{
				if (_host.SilkWindow is { } nativeWindow)
					nativeWindow.IsEventDriven = false;
				NativeLoopRunningField?.SetValue(_host, true);
				ownsFrame = NativeLoopRunningField is not null;
				_host.DoEvents();
			}
			catch (Exception ex)
			{
				Stop("the window update failed, " + ex.Message);
			}
			finally
			{
				try
				{
					if (ownsFrame)
					{
						NativeLoopRunningField!.SetValue(_host, false);
						DisposeDeferredNativeWindow?.Invoke(_host, null);
					}
				}
				catch (Exception ex)
				{
					Stop("the native frame could not finish, " + ex.Message);
				}
			}
		}

		private void Stop(string reason)
		{
			if (_stopped)
				return;

			_stopped = true;
			Unsubscribe();
			App.Logger?.WriteLine("LinuxWindowUpdatePump", "Stopped pumping " + _window.GetType().Name + " because " + reason);
		}

		private void Unsubscribe()
		{
			UnsubscribeRenderWakeup();
			Pending.Remove(this);
			_lastOwnerTick = 0;
			foreach (System.Windows.Media.ProGPU.ProGpuWpfWindowHost owner in _owners)
			{
				try
				{
					RemoveUpdateTick?.Invoke(owner, [_ownerTick]);
				}
				catch (Exception) { }
			}

			_owners.Clear();

			if (_fallback is not null)
			{
				_fallback.Stop();
				_fallback.Tick -= OnFallbackTick;
				_fallback = null;
			}
		}

		private void OnClosed(object? sender, EventArgs e)
		{
			_stopped = true;
			Unsubscribe();
			lock (ActiveSync)
				ActivePumps.Remove(this);
			_window.Loaded -= OnLoaded;
			_window.IsVisibleChanged -= OnVisibleChanged;
			_window.Activated -= OnActivated;
			_window.PreviewMouseDown -= OnPreviewMouseDown;
			_window.Closing -= OnClosing;
			_window.Closed -= OnClosed;
			Pumps.Remove(_window);
		}
	}
#endif
}
