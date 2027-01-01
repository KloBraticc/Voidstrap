using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations;

internal static class InGameResolution
{
    private sealed record AppliedMode(string? Device, DisplayMode Original, int Width, int Height);

    private static readonly object Gate = new();

    private static AppliedMode? _applied;

    internal static void OnGameJoined(long placeId, long universeId)
    {
        const string LOG_IDENT = "InGameResolution::OnGameJoined";
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        lock (Gate)
        {
            AppSettings settings = ReadSettings();
            if (settings.InGameResolution is not { Width: > 0, Height: > 0 } wanted || !Matches(settings, placeId, universeId))
            {
                Restore();
                return;
            }
            if (_applied is { } active)
            {
                if (active.Width == wanted.Width && active.Height == wanted.Height)
                    return;
                Restore();
            }

            string? device = OverlayDisplay.RobloxDeviceName();
            DisplayMode? original = DisplaySystem.GetCurrentMode(device);
            if (original == null || SameSize(original, wanted.Width, wanted.Height))
                return;

            DisplayMode? target = DisplaySystem.FindMode(device, wanted.Width, wanted.Height, original.RefreshRate);
            if (target == null)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"The screen Roblox is on does not support {wanted.Width}x{wanted.Height}");
                return;
            }

            int code = ChangeMode(device, () => DisplaySystem.ApplyTemporaryMode(device, target));
            if (code != DisplaySystem.Success)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Could not switch to {target.DisplayName}: {DisplaySystem.DescribeError(code)}");
                return;
            }
            _applied = new AppliedMode(device, original, target.Width, target.Height);
            App.Logger.WriteLine(LOG_IDENT, $"Switched {device ?? "the primary screen"} from {original.DisplayName} to {target.DisplayName}");
        }
    }

    internal static void Restore()
    {
        const string LOG_IDENT = "InGameResolution::Restore";
        lock (Gate)
        {
            if (_applied is not { } applied)
                return;
            _applied = null;
            DisplayMode? current = DisplaySystem.GetCurrentMode(applied.Device);
            if (current == null || !SameSize(current, applied.Width, applied.Height))
            {
                App.Logger.WriteLine(LOG_IDENT, "The resolution was changed during the game, leaving it as it is");
                return;
            }
            int code = ChangeMode(applied.Device, () => DisplaySystem.RestoreMode(applied.Device, applied.Original));
            App.Logger.Write(
                code == DisplaySystem.Success ? LogSeverity.Info : LogSeverity.Warning,
                LOG_IDENT,
                code == DisplaySystem.Success
                    ? "Restored " + applied.Original.DisplayName
                    : "Could not restore " + applied.Original.DisplayName + ": " + DisplaySystem.DescribeError(code)
            );
        }
    }

    private static int ChangeMode(string? device, Func<int> change)
    {
        const string LOG_IDENT = "InGameResolution::ChangeMode";
        IntPtr game = OverlayDisplay.RobloxWindow();
        bool fullscreen = game != IntPtr.Zero && WindowController.FillsScreen(game);
        int code = change();
        if (code != DisplaySystem.Success || !fullscreen)
            return code;
        DisplayInfo? screen = DisplaySystem.GetDisplays().Find(display => string.Equals(display.DeviceName, device, StringComparison.OrdinalIgnoreCase));
        if (screen != null)
            WindowController.FillScreen(game, screen);
        else
            App.Logger.WriteWarning(LOG_IDENT, "The Roblox window could not be fitted to the new resolution");
        return code;
    }

    private static bool Matches(AppSettings settings, long placeId, long universeId)
    {
        if (!settings.UsePlaceId || !long.TryParse(settings.PlaceId, out long wantedPlace) || wantedPlace <= 0)
            return true;
        return wantedPlace == placeId || (settings.TargetUniverseId is > 0 && settings.TargetUniverseId == universeId);
    }

    private static bool SameSize(DisplayMode mode, int width, int height) => mode.Width == width && mode.Height == height;

    private static AppSettings ReadSettings()
    {
        const string LOG_IDENT = "InGameResolution::ReadSettings";
        try
        {
            if (App.Settings.HasFileOnDiskChanged())
                return JsonFile.Deserialize<AppSettings>(App.Settings.FileLocation, JsonOptions.Tolerant);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The newest settings could not be read: " + ex.Message);
        }
        return App.Settings.Prop;
    }
}
