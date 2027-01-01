using System.Reflection;
using System.Windows;
#if CROSSPLAT
using System.Windows.Media.ProGPU;
#endif
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static class LinuxIdleLoop
{
    internal static void Attach(Window window)
    {
#if CROSSPLAT
        const string LOG_IDENT = "LinuxIdleLoop::Attach";
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;

        if (
            UpdateTickEvent is null
            || LoopRunningField is null
            || TimerPumpField is null
            || PendingOperationMethod is null
            || TimerDueFoundField is null
            || TimerDueField is null
            || ActivationProperty?.GetValue(window) is not WpfPortableWindowActivation activation
            || !ProGpuWpfDiagnostics.TryGetWindowHost(window, out ProGpuWpfWindowHost? host)
            || host is null
        )
        {
            App.Logger.WriteWarning(LOG_IDENT, "The window loop cannot sleep between events with this renderer");
            return;
        }

        new Loop(window, activation, host).Start();
        App.Logger.WriteLine(LOG_IDENT, "The session loop sleeps until there is work");
#endif
    }

#if CROSSPLAT
    private const int LoopInterval = 16;

    private const int LongestSleep = 1000;

    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly EventInfo? UpdateTickEvent = typeof(ProGpuWpfWindowHost).GetEvent("UpdateTick", InstanceMembers);

    private static readonly FieldInfo? LoopRunningField = typeof(ProGpuWpfWindowHost).GetField("_isNativeLoopRunning", InstanceMembers);

    private static readonly PropertyInfo? ActivationProperty = typeof(Window).GetProperty("PortableWindowActivation", InstanceMembers);

    private static readonly FieldInfo? TimerPumpField = typeof(WpfPortableWindowActivation).GetField("_dispatcherTimerPump", InstanceMembers);

    private static readonly MethodInfo? PendingOperationMethod = typeof(Dispatcher).GetMethod("HasPendingManagedOperation", InstanceMembers);

    private static readonly FieldInfo? TimerDueFoundField = typeof(Dispatcher).GetField("_dueTimeFound", InstanceMembers);

    private static readonly FieldInfo? TimerDueField = typeof(Dispatcher).GetField("_dueTimeInTicks", InstanceMembers);

    private sealed class Loop
    {
        private readonly Window _window;

        private readonly WpfPortableWindowActivation _activation;

        private readonly ProGpuWpfWindowHost _host;

        private readonly Dispatcher _dispatcher;

        private readonly Func<bool> _hasPendingOperation;

        private readonly EventHandler _updateTick;

        private bool _closed;

        private int _wakeRequested;

        internal Loop(Window window, WpfPortableWindowActivation activation, ProGpuWpfWindowHost host)
        {
            _window = window;
            _activation = activation;
            _host = host;
            _dispatcher = window.Dispatcher;
            _hasPendingOperation = PendingOperationMethod!.CreateDelegate<Func<bool>>(_dispatcher);
            _updateTick = OnUpdateTick;
        }

        internal void Start()
        {
            UpdateTickEvent!.GetAddMethod(true)!.Invoke(_host, [_updateTick]);
            _dispatcher.Hooks.OperationPosted += OnOperationPosted;
            _dispatcher.Hooks.OperationPriorityChanged += OnOperationPosted;
            _window.Closed += OnClosed;
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _closed = true;
            _window.Closed -= OnClosed;
            _dispatcher.Hooks.OperationPosted -= OnOperationPosted;
            _dispatcher.Hooks.OperationPriorityChanged -= OnOperationPosted;
            UpdateTickEvent!.GetRemoveMethod(true)!.Invoke(_host, [_updateTick]);
        }

        private void OnOperationPosted(object? sender, DispatcherHookEventArgs e)
        {
            if (!_dispatcher.CheckAccess() && Interlocked.Exchange(ref _wakeRequested, 1) == 0)
                ProGpuWpfDiagnostics.TryWakeNativeLoop(_host);
        }

        private void OnUpdateTick(object? sender, EventArgs e)
        {
            if (_closed || _dispatcher.HasShutdownStarted || LoopRunningField!.GetValue(_host) is not true)
                return;

            if (TimerPumpField!.GetValue(_activation) is IDisposable pump)
            {
                pump.Dispose();
                TimerPumpField.SetValue(_activation, null);
                _host.SilkWindow!.IsEventDriven = false;
            }

            Interlocked.Exchange(ref _wakeRequested, 0);
            if (_hasPendingOperation())
                return;

            int sleep = LongestSleep;
            if (TimerDueFoundField!.GetValue(_dispatcher) is true)
                sleep = Math.Min(sleep, (int)TimerDueField!.GetValue(_dispatcher)! - Environment.TickCount);
            sleep -= LoopInterval;
            if (sleep > 0)
                Silk.NET.GLFW.GlfwProvider.GLFW.Value.WaitEventsTimeout(sleep / 1000.0);
        }
    }
#endif
}
