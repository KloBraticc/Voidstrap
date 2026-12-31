#if CROSSPLAT
using Voidstrap.Core;
using Voidstrap.Platform;
#else
using Microsoft.VisualBasic.FileIO;
#endif

namespace Voidstrap.Utility;

internal static class RecycleBin
{
#if CROSSPLAT
    private static readonly TimeSpan TrashTimeout = TimeSpan.FromSeconds(10);

    public static async Task SendAsync(string path)
    {
        SystemProcessService processes = new();
        if (processes.FindExecutable("gio") is { } gio)
        {
            using CancellationTokenSource timeout = new(TrashTimeout);
            OperationResult<ProcessExecution> result = await processes
                .ExecuteAsync(new ProcessCommand(gio, ["trash", "--", path]), timeout.Token)
                .ConfigureAwait(false);
            if (result.Value?.ExitCode == 0)
                return;
        }
        File.Delete(path);
    }
#else
    public static Task SendAsync(string path) =>
        Task.Run(() => FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin));
#endif
}
