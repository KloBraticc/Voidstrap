using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Voidstrap.Platform.Linux;
using Voidstrap.Platform.MacOS;
using Expression = System.Linq.Expressions.Expression;

namespace Voidstrap.UI;

internal static class PortableDropdowns
{
    private static readonly ConditionalWeakTable<ComboBox, object> NativePopups = new();

    internal static bool HasNativePopup(ComboBox owner) => NativePopups.TryGetValue(owner, out _);

    internal static void Install()
    {
        if (!Voidstrap.Utility.Platform.UsesPortableUi)
            return;

        Type? bridge = Type.GetType("System.Windows.Media.ProGPU.WpfPortablePopupBridge, ProGPU.Wpf", false);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        PropertyInfo? factory = bridge?.GetProperty("NativePopupHostFactory", flags);
        if (factory?.GetValue(null) is not Delegate original || factory.PropertyType.GetMethod("Invoke") is not { } invoke)
            throw new InvalidOperationException("Portable popup integration is unavailable");

        FieldInfo? screenBounds = typeof(Popup).GetField("PortableScreenBounds", flags);
        screenBounds?.SetValue(null, (Func<Popup, Rect>)GetScreenBounds);

        ParameterExpression[] arguments =
        [
            ..invoke.GetParameters().Select(parameter => Expression.Parameter(parameter.ParameterType, parameter.Name))
        ];
        ParameterExpression source = arguments[1];
        ParameterExpression target = Expression.Variable(typeof(ComboBox), "target");
        ParameterExpression host = Expression.Variable(invoke.ReturnType, "host");
        Expression native = screenBounds == null
            ? Expression.Default(invoke.ReturnType)
            : Expression.Condition(
                Expression.Call(typeof(PortableDropdowns), nameof(CanUseNativePopup), null, target),
                Expression.Invoke(Expression.Constant(original, factory.PropertyType), arguments),
                Expression.Default(invoke.ReturnType));

        Expression body = Expression.Block(
            [target, host],
            Expression.Assign(target, Expression.TypeAs(Expression.Property(arguments[2], "PlacementTarget"), typeof(ComboBox))),
            Expression.Assign(host, native),
            Expression.Call(typeof(PortableDropdowns), nameof(TrackPopup), null, target, Expression.Convert(host, typeof(object))),
            Expression.Call(typeof(LinuxPointerHitTest), nameof(LinuxPointerHitTest.ReleasePopupSource), null, Expression.Convert(source, typeof(object))),
            Expression.Call(typeof(PortablePopupAnimations), nameof(PortablePopupAnimations.TrackPopupSource), null, Expression.Convert(source, typeof(object))),
            host);
        factory.SetValue(null, Expression.Lambda(factory.PropertyType, body, arguments).Compile());
    }

    private static bool CanUseNativePopup(ComboBox? box)
    {
#if CROSSPLAT
        return box is not null
            && box.Template?.FindName("Popup", box) is Popup popup
            && Wpf.Ui.Controls.ComboBoxDropDown.GetIsEnabled(popup)
            && System.Windows.Media.ProGPU.ProGpuWpfDiagnostics.TryGetWindowingCapabilities(Window.GetWindow(box), out var capabilities)
            && capabilities.SupportsNativePopupWindows;
#else
        return false;
#endif
    }

    private static void TrackPopup(ComboBox? box, object? host)
    {
        LinuxSharedGpuDevice.AttachPopupImageContext(host);
        if (box is null)
            return;
        NativePopups.Remove(box);
        if (host is null)
            return;
        NativePopups.Add(box, host);
        if (box.Template?.FindName("Popup", box) is not Popup popup)
            return;
        LinuxOverlayCutout.Attach(popup, host);
        if (OperatingSystem.IsMacOS())
        {
            popup.Opened -= OnNativePopupOpened;
            popup.Opened += OnNativePopupOpened;
        }
    }

    private static void OnNativePopupOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { PlacementTarget: ComboBox box } && NativePopups.TryGetValue(box, out object? host))
            MacOSWindow.ClearBackground(LinuxSharedGpuDevice.NativePopupCocoaWindow(host));
    }

    private static Rect GetScreenBounds(Popup popup)
    {
        if (popup.PlacementTarget is not ComboBox box || !box.IsLoaded || !HasNativePopup(box)
            || PresentationSource.FromVisual(box)?.CompositionTarget is not { } target)
            return Rect.Empty;

        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            Point anchor;
            try
            {
                anchor = box.PointToScreen(new Point(box.ActualWidth / 2, box.ActualHeight / 2));
            }
            catch (InvalidOperationException)
            {
                return Rect.Empty;
            }
            if (LinuxWindowInterop.TryGetMonitorWorkAreaAt((int)anchor.X, (int)anchor.Y,
                    out int left, out int top, out int width, out int height)
                && width > 0 && height > 0)
            {
                Matrix fromDevice = target.TransformFromDevice;
                return new Rect(fromDevice.Transform(new Point(left, top)), fromDevice.Transform(new Point(left + width, top + height)));
            }

            return ScreenMetrics.WorkArea;
        }

        if (OperatingSystem.IsMacOS() && Window.GetWindow(box) is { } owner)
        {
            nint handle = MacWindowMode.ResolveNativeWindow(owner);
            if (handle != 0)
            {
                var workArea = MacOSWindow.GetWorkArea(handle);
                double screenHeight = MacOSWindow.PrimaryScreenHeight();
                if (workArea.Width > 0 && workArea.Height > 0 && screenHeight > 0)
                    return new Rect(workArea.X, screenHeight - workArea.Y - workArea.Height, workArea.Width, workArea.Height);
            }
        }

        return Rect.Empty;
    }
}
