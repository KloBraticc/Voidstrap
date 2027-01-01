using Voidstrap.Models.Persistable;

namespace Voidstrap.Integrations.Overlays;

internal static class MusicIslandCommands
{
    public static async Task RunAsync(MusicCommand command, double? value)
    {
        const string LOG_IDENT = "MusicIslandCommands::Run";
        MusicIslandSettings settings = App.Settings.Prop.MusicIsland;
        double? argument = value;
        TimeSpan? target = null;
        switch (command)
        {
            case MusicCommand.VolumeUp:
            case MusicCommand.VolumeDown:
                argument = Math.Clamp(settings.VolumeStep, 1, 100) / 100.0;
                break;
            case MusicCommand.SeekBackward:
            case MusicCommand.SeekForward:
                argument = settings.SeekStep;
                break;
            case MusicCommand.SeekTo:
                if (value is not double seconds || !double.IsFinite(seconds))
                    return;
                target = TimeSpan.FromSeconds(Math.Max(0, seconds));
                argument = null;
                break;
            case MusicCommand.SetVolume:
                if (value is not double volume || !double.IsFinite(volume))
                    return;
                argument = Math.Clamp(volume, 0, 1);
                break;
        }
        try
        {
            await SpotifyNowPlaying.ExecuteAsync(command, argument, target).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The music command could not be completed: " + ex.GetType().Name);
        }
    }

    public static bool ShowsFeedback(MusicFeedback feedback)
    {
        MusicIslandSettings settings = App.Settings.Prop.MusicIsland;
        if (!settings.ShowFeedback)
            return false;
        if (feedback.Command is MusicCommand.Previous or MusicCommand.Next && feedback.Status == MusicCommandStatus.Accepted)
            return false;
        return feedback.Command switch
        {
            MusicCommand.VolumeUp or MusicCommand.VolumeDown or MusicCommand.SetVolume or MusicCommand.Mute => settings.FeedbackVolume,
            MusicCommand.SeekBackward or MusicCommand.SeekForward or MusicCommand.SeekTo => settings.FeedbackSeek,
            _ => settings.FeedbackTransport,
        };
    }
}
