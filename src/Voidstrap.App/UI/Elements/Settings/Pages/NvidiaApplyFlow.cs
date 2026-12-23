using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Voidstrap.Integrations.Nvidia;
using Voidstrap.Platform;
using Voidstrap.Platform.Linux;

namespace Voidstrap.UI.Elements.Settings.Pages;

internal static class NvidiaApplyFlow
{
    private static bool _running;

    public static Task ApplyAsync(object? button, IEnumerable<NvidiaEditorEntry> entries) =>
        RunAsync(button, async () =>
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                await ApplyLinuxAsync();
            else
                Show(await NvidiaProfileManager.ApplyAsync(entries));
        });

    public static async Task<bool> ResetAsync(object? button)
    {
        bool cleared = false;
        if (Frontend.ShowMessageBox(Strings.Nvidia_ResetDescription, MessageBoxImage.Exclamation, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return false;

        await RunAsync(button, async () =>
        {
            NvidiaApplyResult result = await NvidiaProfileManager.ResetAsync();
            if (result.Ok)
                NvidiaNip.Save(NvidiaNip.DefaultPath, []);
            cleared = result.Ok;
            Show(result);
        });
        return cleared;
    }

    public static bool TryChooseNip(out string path)
    {
        OpenFileDialog dialog = new() { Title = Strings.Ui_Pages_ChooseNIPFile, Filter = "NVIDIA Profile (*.nip)|*.nip" };
        bool chosen = dialog.ShowDialog() == true;
        path = dialog.FileName;
        return chosen;
    }

    private static async Task RunAsync(object? button, Func<Task> action)
    {
        const string LOG_IDENT = "NvidiaApplyFlow::RunAsync";
        if (_running)
            return;

        _running = true;
        if (button is Control control)
            control.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            if (button is Control finished)
                finished.IsEnabled = true;
        }
    }

    private static void Show(NvidiaApplyResult result) =>
        Frontend.ShowMessageBox(result.Message, result.Ok ? MessageBoxImage.Asterisk : MessageBoxImage.Exclamation);

    private static async Task ApplyLinuxAsync()
    {
        if (LinuxNvidiaSettings.OverlayConfiguration(LinuxNvidiaSettings.Read().Overlay) is null || await EnsureMangoHudAsync())
            Frontend.ShowMessageBox("The NVIDIA settings were saved. They apply the next time Roblox starts.", MessageBoxImage.Asterisk);
    }

    private static async Task<bool> EnsureMangoHudAsync()
    {
        string layer = LinuxEffectLayers.MangoHudLayerId;
        IPlatformHost? host = Voidstrap.Utility.Platform.RuntimeHost;
        bool mocktail = LinuxRuntimeChoice.PlayerUsesMocktail;
        if (mocktail && host is not LinuxPlatformHost { MocktailRuntime.UsesFlatpak: true })
        {
            if (!await Task.Run(() => LinuxEffectLayers.IsHostVulkanLayerInstalled(layer)))
                Frontend.ShowMessageBox(
                    "The benchmark overlay needs MangoHud installed on your system when using a native Mocktail build.",
                    MessageBoxImage.Exclamation
                );
            return true;
        }

        string? flatpakAppId = mocktail ? LinuxMocktailRuntimeProvider.ApplicationId : null;
        if (await Task.Run(() => LinuxEffectLayers.IsInstalled(layer, flatpakAppId)))
            return true;
        if (host is null)
        {
            Frontend.ShowMessageBox(
                "The benchmark overlay needs the MangoHud Vulkan layer, which could not be installed from here.",
                MessageBoxImage.Exclamation
            );
            return false;
        }
        if (
            Frontend.ShowMessageBox(
                "The benchmark overlay needs the MangoHud Vulkan layer. Install it now?",
                MessageBoxImage.Question,
                MessageBoxButton.YesNo
            ) != MessageBoxResult.Yes
        )
            return true;

        OperationResult installed = await LinuxEffectLayers.InstallAsync(host.Processes, layer, flatpakAppId);
        if (!installed.Succeeded)
            Frontend.ShowMessageBox(
                "The MangoHud layer could not be installed.\n\n" + (installed.Failure?.Message ?? "The installation did not complete"),
                MessageBoxImage.Exclamation
            );
        return installed.Succeeded;
    }
}
