using System.Windows;
using System.Windows.Threading;
using Voidstrap.UI;

namespace Voidstrap.Integrations;

internal static class VoidEditClipHandoff
{
    private static readonly object Gate = new();

    private static readonly List<string> Pending = [];

    private static Task _prompt = Task.CompletedTask;

    public static void Add(string clip)
    {
        if (!VoidEditLauncher.IsAvailable || !App.Settings.Prop.VoidEditAskForRecordings)
            return;
        lock (Gate)
        {
            if (!Pending.Contains(clip, StringComparer.OrdinalIgnoreCase))
                Pending.Add(clip);
        }
    }

    public static Task PromptAsync()
    {
        lock (Gate)
            return _prompt = PromptAfterAsync(_prompt);
    }

    private static async Task PromptAfterAsync(Task previous)
    {
        const string LOG_IDENT = "VoidEditClipHandoff::PromptAfterAsync";
        await previous.ConfigureAwait(false);
        List<string> clips;
        lock (Gate)
        {
            clips = Pending.Where(File.Exists).ToList();
            Pending.Clear();
        }
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (clips.Count == 0 || dispatcher == null || dispatcher.HasShutdownStarted)
            return;
        try
        {
            await await dispatcher.InvokeAsync(() => AskAsync(clips), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private static async Task AskAsync(List<string> clips)
    {
        const string LOG_IDENT = "VoidEditClipHandoff::AskAsync";
        string message = string.Format(Strings.Ui_VoidEdit_AskRecordings_Prompt, clips.Count);
        if (Frontend.ShowMessageBox(message, MessageBoxImage.Question, MessageBoxButton.YesNo, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        App.Logger.WriteLine(LOG_IDENT, $"Opening {clips.Count} recordings in Void Edit");
        foreach (string clip in clips)
            await VoidEditLauncher.OpenAsync(clip);
    }
}
