using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static partial class WindowReveal
{
    private const int WmShowWindow = 0x0018;

    private const int WmWindowPosChanging = 0x0046;

    private const int SwpShowWindow = 0x0040;

    private const int SwShowNoActivate = 8;

    private const BindingFlags AnyMethod = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly int WindowPosFlagsOffset = (2 * IntPtr.Size) + (4 * sizeof(int));

    private static readonly ConditionalWeakTable<Window, OpeningWindow?> SeenWindows = new();

    private static readonly ConditionalWeakTable<Window, SkipRevealMarker> SkippedWindows = new();

    private static readonly ConditionalWeakTable<Window, FirstPageMarker> WindowsWithFirstPage = new();

    private static readonly TimeSpan FirstPageLimit = TimeSpan.FromSeconds(1);

    private static readonly Type? RenderContextType = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");

    private static readonly MethodInfo? FindRenderContext = RenderContextType?.GetMethod("From", AnyMethod, [typeof(Dispatcher)]);

    private static readonly MethodInfo? RenderNow = RenderContextType?.GetMethod("Resize", AnyMethod, [typeof(HwndTarget)]);

    private static readonly MethodInfo? CompleteRender = RenderContextType?.GetMethod("CompleteRender", AnyMethod, Type.EmptyTypes);

    private static bool _installed;

    private sealed class SkipRevealMarker { }

    private sealed class FirstPageMarker { }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(IntPtr hwnd, int command);

    internal static void Install()
    {
        const string LOG_IDENT = "WindowReveal::Install";
        if (_installed || !Voidstrap.Utility.Platform.IsWindows)
            return;
        _installed = true;
        if (FindRenderContext == null || RenderNow == null || CompleteRender == null)
        {
            App.Logger.WriteLine(LOG_IDENT, "This .NET version cannot draw a window before it is shown, windows may open blank for a moment");
            return;
        }
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnWindowSized));
    }

    internal static void Skip(Window window) => SkippedWindows.GetValue(window, _ => new SkipRevealMarker());

    internal static void IncludeFirstPage(Window window) => WindowsWithFirstPage.GetValue(window, _ => new FirstPageMarker());

    private static void OnWindowSized(object sender, SizeChangedEventArgs e)
    {
        if (sender is Window window && !SeenWindows.TryGetValue(window, out _))
            SeenWindows.Add(window, Watch(window));
    }

    private static OpeningWindow? Watch(Window window)
    {
        if (SkippedWindows.TryGetValue(window, out _))
            return null;
        if (window.IsLoaded || window.AllowsTransparency || window.WindowState == System.Windows.WindowState.Minimized)
            return null;
        if (PresentationSource.FromVisual(window) is not HwndSource source || IsWindowVisible(source.Handle))
            return null;
        OpeningWindow opening = new(source, window.GetType().Name, WindowsWithFirstPage.TryGetValue(window, out _));
        source.AddHook(opening.OnMessage);
        return opening;
    }

    private sealed class OpeningWindow(HwndSource source, string name, bool includesFirstPage)
    {
        private readonly long _started = Stopwatch.GetTimestamp();

        private bool _drawing;

        private bool _drawnHidden;

        internal IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const string LOG_IDENT = "WindowReveal::OnMessage";
            if (_drawing)
                return IntPtr.Zero;
            if (IsWindowVisible(hwnd))
            {
                source.RemoveHook(OnMessage);
                if (_drawnHidden)
                {
                    Draw(hwnd);
                    App.Logger.WriteLine(LOG_IDENT, $"Opened {name} already drawn after {Stopwatch.GetElapsedTime(_started).TotalMilliseconds:F0} ms");
                }
            }
            else if (!_drawnHidden && IsBeingShown(message, wParam, lParam))
            {
                _drawnHidden = true;
                if (includesFirstPage)
                {
                    if (source.RootVisual is Window { IsLoaded: false })
                        Draw(hwnd);
                    AttachFirstPage(hwnd);
                }
                Draw(hwnd);
            }
            return IntPtr.Zero;
        }

        private static bool IsBeingShown(int message, IntPtr wParam, IntPtr lParam) =>
            message == WmShowWindow
                ? wParam != IntPtr.Zero
                : message == WmWindowPosChanging && (Marshal.ReadInt32(lParam, WindowPosFlagsOffset) & SwpShowWindow) != 0;

        private void AttachFirstPage(IntPtr hwnd)
        {
            _drawing = true;
            using Timer limit = new(_ => ShowWindowAsync(hwnd, SwShowNoActivate), null, FirstPageLimit, Timeout.InfiniteTimeSpan);
            try
            {
                source.Dispatcher.Invoke(DispatcherPriority.Normal, FirstPageLimit, new Action(static () => { }));
            }
            finally
            {
                _drawing = false;
            }
        }

        private void Draw(IntPtr hwnd)
        {
            _drawing = true;
            try
            {
                SendMessage(hwnd, WmShowWindow, 1, IntPtr.Zero);
                if (source.CompositionTarget is not { } target)
                    return;
                object? context = Call(FindRenderContext!, null, source.Dispatcher);
                Call(RenderNow!, context, target);
                Call(CompleteRender!, context);
            }
            finally
            {
                _drawing = false;
            }
        }

        private static object? Call(MethodInfo method, object? instance, params object[] arguments) =>
            method.Invoke(instance, BindingFlags.DoNotWrapExceptions, null, arguments, null);
    }
}
