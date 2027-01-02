using System.ComponentModel;

namespace Voidstrap;

public static class Program
{
    private static int _sdkNetResolveTried;
    private static int _winrtRuntimeResolveTried;

    private static System.Reflection.Assembly? TryLoadFromBaseDirectory(string fileName)
    {
        string path = System.IO.Path.Combine(AppContext.BaseDirectory, fileName);
        return System.IO.File.Exists(path)
            ? System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(path)
            : null;
    }

    private static System.Reflection.Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
    {
        if (args.Name.StartsWith("Microsoft.Windows.SDK.NET,", StringComparison.OrdinalIgnoreCase))
        {
            if (System.Threading.Interlocked.Exchange(ref _sdkNetResolveTried, 1) == 1)
                return null;
            try
            {
                return TryLoadFromBaseDirectory("Microsoft.Windows.SDK.NET.dll");
            }
            catch
            {
                return null;
            }
        }
        if (args.Name.StartsWith("WinRT.Runtime,", StringComparison.OrdinalIgnoreCase))
        {
            if (System.Threading.Interlocked.Exchange(ref _winrtRuntimeResolveTried, 1) == 1)
                return null;
            try
            {
                return TryLoadFromBaseDirectory("WinRT.Runtime.dll");
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    [STAThread]
    public static void Main()
    {
        string[] cmdLineArgs = Environment.GetCommandLineArgs();
        Utility.JitProfile.Start(cmdLineArgs);
#if CROSSPLAT
        if (Utility.Platform.IsMacOS && Voidstrap.Platform.MacOS.MacOSInputAccess.TryList(cmdLineArgs, out int inputAccess))
        {
            Environment.Exit(inputAccess);
            return;
        }
#endif
        Utility.DotNetRuntimeSelection.LaunchPreferred(cmdLineArgs);
        Voidstrap.Core.UnixSystem.UseSystemOpenSsl();
        AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        if (Voidstrap.Integrations.Mcp.McpStdioServer.IsRequested(cmdLineArgs))
        {
            Environment.Exit(Voidstrap.Integrations.Mcp.McpStdioServer.Run());
            return;
        }
        if (Cli.TryRunMcpShortcut(cmdLineArgs, out int mcpExitCode))
        {
            Environment.Exit(mcpExitCode);
            return;
        }

#if CROSSPLAT
        if (Utility.Platform.UsesLinuxHost)
        {
            Silk.NET.Windowing.Glfw.GlfwWindowing.Use();
            Silk.NET.Input.Glfw.GlfwInput.RegisterPlatform();
            Silk.NET.Input.InputWindowExtensions.ShouldLoadFirstPartyPlatforms(false);
        }
#endif

        long startupStart = Stopwatch.GetTimestamp();
        Utility.TouchInput.SelectStack();
        App.NoteMainEntered(cmdLineArgs);
        App app;
        try
        {
            app = new App();
            app.InitializeComponent();
            App.NoteAppBuilt();
        }
        catch (Exception ex)
        {
            try
            {
                App.Logger.WriteException("Program::Main", "The app could not be created", ex);
                App.Logger.Flush();
            }
            catch
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Voidstrap.startup.crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                        + " App construction: "
                        + ex.GetType().Name
                        + " - "
                        + ex.Message
                        + Environment.NewLine
                        + ex.StackTrace
                        + Environment.NewLine
                );
            }
            throw;
        }
        int exitCode = 0;
        try
        {
            exitCode = app.Run();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1400 && app.Dispatcher.HasShutdownStarted)
        {
            App.Logger.WriteWarning("Program::Main", "Ignored a stale window handle during shutdown");
            App.Logger.Flush();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("Program::Main", "The app stopped because of an unhandled error", ex);
            App.Logger.Flush();
            throw;
        }
        App.Logger.WriteLine(
            "Program::Main",
            "App shut down, total elapsed " + (int)Stopwatch.GetElapsedTime(startupStart).TotalMilliseconds + " ms"
        );
        App.Logger.Flush();
        Environment.Exit(exitCode);
    }
}
