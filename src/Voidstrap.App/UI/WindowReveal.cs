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
    private const int DwmwaCloak = 13;

    private static readonly TimeSpan LongestHide = TimeSpan.FromSeconds(1);

    private static readonly ConditionalWeakTable<Window, PendingWindow?> SeenWindows = new();

    private static readonly Type? RenderContextType = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");

    private static readonly MethodInfo? FindRenderContext = RenderContextType?.GetMethod(
        "From",
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
        [typeof(Dispatcher)]
    );

    private static readonly MethodInfo? CompleteRender = RenderContextType?.GetMethod(
        "CompleteRender",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
        Type.EmptyTypes
    );

    private static bool _installed;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmFlush();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    internal static void Install()
    {
        const string LOG_IDENT = "WindowReveal::Install";
        if (_installed || !Voidstrap.Utility.Platform.IsWindows)
            return;
        _installed = true;
        if (FindRenderContext == null || CompleteRender == null)
        {
            App.Logger.WriteLine(LOG_IDENT, "This .NET version cannot report the first frame, windows open without waiting for it");
            return;
        }
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnWindowSized));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
    }

    private static void OnWindowSized(object sender, SizeChangedEventArgs e)
    {
        if (sender is Window window && !SeenWindows.TryGetValue(window, out _))
            SeenWindows.Add(window, Hide(window));
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window && SeenWindows.TryGetValue(window, out PendingWindow? pending) && pending != null)
            window.Dispatcher.BeginInvoke(DispatcherPriority.Render, pending.RevealAfterFrame);
    }

    private static PendingWindow? Hide(Window window)
    {
        if (window.IsLoaded || window.AllowsTransparency || window.WindowState == System.Windows.WindowState.Minimized)
            return null;
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || IsWindowVisible(handle))
            return null;
        int cloaked = 1;
        return DwmSetWindowAttribute(handle, DwmwaCloak, ref cloaked, sizeof(int)) == 0 ? new PendingWindow(window, handle) : null;
    }

    private sealed class PendingWindow
    {
        private readonly string _name;

        private readonly IntPtr _handle;

        private readonly long _started = Stopwatch.GetTimestamp();

        private readonly Timer _deadline;

        private int _revealed;

        internal PendingWindow(Window window, IntPtr handle)
        {
            _name = window.GetType().Name;
            _handle = handle;
            _deadline = new Timer(OnDeadline, null, LongestHide, Timeout.InfiniteTimeSpan);
        }

        internal void RevealAfterFrame()
        {
            const string LOG_IDENT = "WindowReveal::RevealAfterFrame";
            if (Volatile.Read(ref _revealed) != 0)
                return;
            try
            {
                CompleteRender!.Invoke(FindRenderContext!.Invoke(null, [Dispatcher.CurrentDispatcher]), null);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Could not wait for the first frame of " + _name + ": " + ex.GetBaseException().Message);
            }
            new Thread(RevealAfterComposition) { IsBackground = true, Name = "Window reveal" }.Start();
        }

        private void RevealAfterComposition()
        {
            _ = DwmFlush();
            Reveal("its first frame");
        }

        private void OnDeadline(object? state) => Reveal("the time limit");

        private void Reveal(string reason)
        {
            const string LOG_IDENT = "WindowReveal::Reveal";
            if (Interlocked.Exchange(ref _revealed, 1) != 0)
                return;
            int cloaked = 0;
            _ = DwmSetWindowAttribute(_handle, DwmwaCloak, ref cloaked, sizeof(int));
            _deadline.Dispose();
            App.Logger.WriteLine(LOG_IDENT, $"Showed {_name} after {Stopwatch.GetElapsedTime(_started).TotalMilliseconds:F0} ms on {reason}");
        }
    }
}
