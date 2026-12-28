using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace System.Windows
{
    internal sealed class Window
    {
        public nint Handle { get; init; }
        public bool IsVisible { get; set; } = true;
        public bool ShowInTaskbar => false;
        public bool Topmost => true;
    }

    internal sealed class Application
    {
        public static Application Current { get; } = new();
        public System.Windows.Threading.Dispatcher Dispatcher { get; } = new();
        public IReadOnlyList<Window> Windows { get; set; } = [];
    }
}

namespace System.Windows.Threading
{
    internal enum DispatcherPriority
    {
        Background,
    }

    internal sealed class Dispatcher
    {
        public bool HasShutdownStarted => false;

        public void BeginInvoke(Action action) => Task.Run(action);

        public void BeginInvoke(DispatcherPriority priority, Action action) => Task.Run(action);
    }
}

namespace Voidstrap
{
    internal static class App
    {
        public static class Logger
        {
            public static int Failures { get; private set; }

            public static void WriteLine(string source, string message)
            {
                if (message.Contains("could not", StringComparison.Ordinal))
                    Failures++;
                Console.Error.WriteLine(source + ": " + message);
            }
        }
    }
}

namespace Voidstrap.Utility
{
    internal static class Platform
    {
        public static bool UsesLinuxHost => true;
    }
}

namespace Voidstrap.UI
{
    internal static class PortableOverlay
    {
        public static bool IsDesktopSurface(System.Windows.Window window) => false;
    }

    internal static class LinuxWindowMode
    {
        public static nint ResolveExactNativeWindow(System.Windows.Window window) => window.Handle;
    }
}

namespace Voidstrap.Integrations.Overlays
{
    internal readonly record struct RobloxWindowRect(int Left, int Top, int Width, int Height, bool Valid);

    internal static class RobloxWindowTracker
    {
        public static RobloxWindowRect Current { get; set; }
    }

    internal static class LinuxOverlaySurface
    {
        public static bool IsOverlayWindow(System.Windows.Window window) => true;
    }
}
