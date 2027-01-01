using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Voidstrap.UI.Elements.Bootstrapper;

namespace Voidstrap.UI;

internal static class LinuxLauncherTile
{
    private static readonly bool IsNiri = DetectNiri();

    internal static void Prepare(Window window)
    {
        const string LOG_IDENT = "LinuxLauncherTile::Prepare";
        if (!Applies(window))
            return;

        if (window is CustomDialog { Content: FrameworkElement content })
            content.Height = window.Height;
        else if (window is LinuxBootstrapperDialogBase { Content: Border { Child: Canvas canvas } })
            canvas.Height = window.Height;
        else if (window is FluentDialog fluent)
            fluent.BackgroundImage.Stretch = Stretch.UniformToFill;

        window.MinWidth = window.Width;
        window.MaxWidth = window.Width;
        window.MinHeight = window.Height;
        window.MaxHeight = double.PositiveInfinity;
        window.ResizeMode = ResizeMode.CanResize;
        App.Logger.WriteLine(LOG_IDENT, "niri pins fixed height windows above all others, the launcher opens as a normal column instead");
    }

#if CROSSPLAT
    internal static void ApplyLimitsBeforeShow(Window window, System.Windows.Media.ProGPU.ProGpuWpfWindowHost host)
    {
        const string LOG_IDENT = "LinuxLauncherTile::ApplyLimitsBeforeShow";
        if (!Applies(window))
            return;

        try
        {
            LinuxWindowReveal.InitializeHidden?.Invoke(host, null);
            LinuxWindowMode.ApplySizeLimits(window, host);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The launcher opens without a size limit: " + ex.Message);
        }
    }
#endif

    private static bool Applies(Window window)
    {
        return IsNiri && window is IBootstrapperDialog && double.IsFinite(window.Width) && double.IsFinite(window.Height);
    }

    private static bool DetectNiri()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return false;

        string desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty;
        return desktop.Split(':').Contains("niri", StringComparer.OrdinalIgnoreCase)
            || File.Exists(Environment.GetEnvironmentVariable("NIRI_SOCKET"));
    }
}
