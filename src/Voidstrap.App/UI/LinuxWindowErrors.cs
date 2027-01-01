#if CROSSPLAT
using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;

namespace Voidstrap.UI;

// On Windows an error behind a click or a key press is logged and the app goes on. Here the desktop calls straight into
// the window without that safety net, so the same error closed the whole app. It goes the usual way from here instead.
internal static class LinuxWindowErrors
{
    private const string LogIdent = "LinuxWindowErrors";

    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly string[] Entrances = ["InputReceived", "WindowEventReceived", "DragDropReceived", "Closing"];

    private static readonly MethodInfo WrapMethod = typeof(LinuxWindowErrors).GetMethod(
        nameof(Wrap),
        BindingFlags.Static | BindingFlags.NonPublic
    )!;

    internal static void Contain(ProGpuWpfWindowHost host)
    {
        // The window connects to its host right after the host was created
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Send,
            new Action(() =>
            {
                foreach (string entrance in Entrances)
                {
                    try
                    {
                        FieldInfo? field = typeof(ProGpuWpfWindowHost).GetField(entrance, InstanceMembers);
                        if (field?.FieldType is { IsGenericType: true } type)
                            WrapMethod.MakeGenericMethod(type.GetGenericArguments()).Invoke(null, [host, field]);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(LogIdent, "Errors in " + entrance + " still close the app: " + ex.GetBaseException().Message);
                    }
                }
            })
        );
    }

    private static void Wrap<T>(ProGpuWpfWindowHost host, FieldInfo field)
    {
        if (field.GetValue(host) is not EventHandler<T> handler)
            return;
        field.SetValue(
            host,
            new EventHandler<T>(
                (sender, e) =>
                {
                    try
                    {
                        handler(sender, e);
                    }
                    catch (Exception ex)
                    {
                        HandOver(ex);
                    }
                }
            )
        );
    }

    private static void HandOver(Exception ex)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        if (dispatcher.HasShutdownStarted)
        {
            App.Logger.WriteException(LogIdent, ex);
            return;
        }
        _ = dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(ExceptionDispatchInfo.Capture(ex).Throw));
    }
}
#endif
