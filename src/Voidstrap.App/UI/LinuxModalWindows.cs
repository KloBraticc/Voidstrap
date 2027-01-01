#if CROSSPLAT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Platform;
using System.Windows.Threading;

namespace Voidstrap.UI;

// The window library knows nothing about dialogs. They slipped behind the window they came from, which still took every
// click but drew nothing until the dialog was gone, so Voidstrap looked frozen. This ties the two together.
internal static class LinuxModalWindows
{
    private const string LogIdent = "LinuxModalWindows";

    private const double WaitSeconds = 0.016;

    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo? InputField = typeof(ProGpuWpfWindowHost).GetField("InputReceived", InstanceMembers);

    private static readonly FieldInfo? ShownAsDialogField = typeof(Window).GetField("_showingAsDialog", InstanceMembers);

    private static readonly ConditionalWeakTable<ProGpuWpfWindowHost, Gate> Gates = new();

    private static readonly List<Wait> Waits = [];

    internal static void Prepare(object window, ProGpuWpfWindowHost host)
    {
        if (window is not Window dialog)
            return;
        try
        {
            bool modal = IsShownAsDialog(dialog);
            bool overlay = RoundedWindowChrome.IsOverlaySurface(dialog);
            if (!overlay)
                StayInFront(dialog, host, dialog.Owner ?? (modal ? Newest()?.Window : null));
            if (modal)
                Begin(new Wait(dialog, host), locksOthers: !overlay);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "Could not tie " + dialog.GetType().Name + " to its window: " + ex.GetBaseException().Message);
        }
    }

    // The loop of a window stands still while a dialog or another program that belongs to it is open
    internal static bool IsWaiting(ProGpuWpfWindowHost host) => Newest() is { } newest && !ReferenceEquals(newest.Host, host);

    // Runs the work next to the window, which would not answer the desktop otherwise until the work is done
    internal static T? RunWhileOpen<T>(Func<T?> work)
    {
        Task<T?> task = Task.Run(work);
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        Wait wait = new(null, null);
        Begin(wait, locksOthers: true);
        try
        {
            while (!task.IsCompleted)
            {
                if (dispatcher.HasShutdownStarted)
                    return default;
                Silk.NET.GLFW.GlfwProvider.GLFW.Value.WaitEventsTimeout(WaitSeconds);
                Dispatcher.PushFrame(new DispatcherFrame());
            }
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteWarning(LogIdent, "The windows stand still until the other program is done: " + ex.Message);
        }
        finally
        {
            End(wait);
        }
        return task.GetAwaiter().GetResult();
    }

    private static bool IsShownAsDialog(Window window) => ShownAsDialogField?.GetValue(window) is true;

    private static void StayInFront(Window dialog, ProGpuWpfWindowHost host, Window? owner)
    {
        if (owner is null || ReferenceEquals(owner, dialog) || RoundedWindowChrome.IsOverlaySurface(owner))
            return;
        nint behind = LinuxWindowMode.ResolveExactNativeWindow(owner);
        if (behind == 0)
            return;
        if (host.SilkWindow?.Native?.X11 is { } x11 && x11.Window != 0)
        {
            Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetTransientFor((nint)x11.Window, behind);
            return;
        }
        EventHandler? shown = null;
        shown = (_, _) =>
        {
            dialog.ContentRendered -= shown;
            nint window = LinuxWindowMode.ResolveExactNativeWindow(dialog);
            if (window != 0)
                Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetTransientFor(window, behind);
        };
        dialog.ContentRendered += shown;
    }

    private static void Begin(Wait wait, bool locksOthers)
    {
        Waits.Add(wait);
        if (wait.Window is { } dialog)
        {
            dialog.Closed += wait.OnClosed;
            dialog.IsVisibleChanged += wait.OnVisibleChanged;
        }
        wait.PumpWasUpdating = LinuxWindowUpdatePump.LeaveUpdate();
        if (locksOthers && Application.Current is { } application)
        {
            foreach (Window window in application.Windows)
            {
                if (
                    !ReferenceEquals(window, wait.Window)
                    && window.IsVisible
                    && !RoundedWindowChrome.IsOverlaySurface(window)
                    && ProGpuWpfDiagnostics.TryGetWindowHost(window, out ProGpuWpfWindowHost? host)
                    && host is not null
                    && GateFor(host) is { } gate
                )
                {
                    gate.Waits.Add(wait);
                    wait.Gates.Add(gate);
                }
            }
        }
        LinuxWindowUpdatePump.RefreshAll();
    }

    private static void End(Wait wait)
    {
        if (wait.Over)
            return;
        wait.Over = true;
        foreach (Gate gate in wait.Gates)
            gate.Waits.Remove(wait);
        wait.Gates.Clear();
        if (wait.Window is { } dialog)
        {
            dialog.Closed -= wait.OnClosed;
            dialog.IsVisibleChanged -= wait.OnVisibleChanged;
        }
        while (Waits.Count > 0 && !Waits[^1].IsOpen)
        {
            if (Waits[^1].Over)
                LinuxWindowUpdatePump.ReturnToUpdate(Waits[^1].PumpWasUpdating);
            Waits.RemoveAt(Waits.Count - 1);
        }
        LinuxWindowUpdatePump.RefreshAll();
    }

    private static Wait? Newest()
    {
        for (int index = Waits.Count - 1; index >= 0; index--)
        {
            if (Waits[index].IsOpen)
                return Waits[index];
        }
        return null;
    }

    private static Gate? GateFor(ProGpuWpfWindowHost host)
    {
        if (Gates.TryGetValue(host, out Gate? gate))
            return gate;
        if (InputField?.GetValue(host) is not EventHandler<WpfInputEventArgs> input)
            return null;
        gate = new Gate(input);
        InputField.SetValue(host, new EventHandler<WpfInputEventArgs>(gate.OnInput));
        Gates.Add(host, gate);
        return gate;
    }

    private sealed class Wait(Window? window, ProGpuWpfWindowHost? host)
    {
        internal Window? Window => window;

        internal ProGpuWpfWindowHost? Host => host;

        internal List<Gate> Gates { get; } = [];

        internal bool PumpWasUpdating { get; set; }

        internal bool Over { get; set; }

        // A dialog that failed to open must never keep the windows behind it locked
        internal bool IsOpen => !Over && (window is null || IsShownAsDialog(window));

        internal void OnClosed(object? sender, EventArgs e) => End(this);

        internal void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false)
                End(this);
        }

        internal void ComeForward()
        {
            if (window is { IsVisible: true } dialog)
                _ = dialog.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => dialog.Activate()));
        }
    }

    private sealed class Gate(EventHandler<WpfInputEventArgs> input)
    {
        internal List<Wait> Waits { get; } = [];

        internal void OnInput(object? sender, WpfInputEventArgs e)
        {
            if (Waits.Count > 0)
                Waits.RemoveAll(static wait => !wait.IsOpen);
            // Keys and buttons that were held when the dialog opened still have to be let go
            if (Waits.Count == 0 || e.Kind == WpfInputEventKind.KeyUp || (e.Kind == WpfInputEventKind.MouseUp && IsButtonHeld()))
                input(sender, e);
            else if (e.Kind == WpfInputEventKind.MouseDown)
                Waits[^1].ComeForward();
        }

        private static bool IsButtonHeld() =>
            Mouse.LeftButton == MouseButtonState.Pressed
            || Mouse.RightButton == MouseButtonState.Pressed
            || Mouse.MiddleButton == MouseButtonState.Pressed;
    }
}
#endif
