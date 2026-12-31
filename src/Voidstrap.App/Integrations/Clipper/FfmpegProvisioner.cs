using System.IO.Compression;
using System.Runtime.InteropServices;
using Voidstrap.Core;
using Voidstrap.Platform;

namespace Voidstrap.Integrations.Clipper;

internal static class FfmpegProvisioner
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly SystemProcessService Processes = new();

    private static readonly TimeSpan DownloadInterval = TimeSpan.FromDays(7);

    private static string? _found;

    private static string ExecutableName => Utility.Platform.IsWindows ? "ffmpeg.exe" : "ffmpeg";

    private static string ManagedPath => Path.Combine(Paths.UserData, "Tools", "ffmpeg", ExecutableName);

    public static async Task<string?> EnsureAsync(CancellationToken token)
    {
        const string LOG_IDENT = "FfmpegProvisioner::EnsureAsync";
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_found != null && File.Exists(_found))
                return _found;
            foreach (string candidate in Candidates().Distinct().Where(File.Exists))
                if (await WorksAsync(candidate, token).ConfigureAwait(false))
                    return _found = candidate;
            bool recent = File.Exists(ManagedPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(ManagedPath) < DownloadInterval;
            if (!recent && await DownloadAsync(token).ConfigureAwait(false) && await WorksAsync(ManagedPath, token).ConfigureAwait(false))
                return _found = ManagedPath;
            App.Logger.WriteLine(LOG_IDENT, "No usable FFmpeg is available");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            Gate.Release();
        }
        return null;
    }

    private static IEnumerable<string> Candidates()
    {
        if (Processes.FindExecutable("ffmpeg") is { } installed)
            yield return installed;
        string[] folders = Utility.Platform.IsWindows
            ? [Path.Combine(Paths.LocalAppData, "Microsoft", "WinGet", "Links")]
            : ["/usr/bin", "/usr/local/bin", "/opt/homebrew/bin", "/snap/bin"];
        foreach (string folder in folders)
            yield return Path.Combine(folder, ExecutableName);
        yield return ManagedPath;
    }

    private static async Task<bool> WorksAsync(string path, CancellationToken token)
    {
        const string LOG_IDENT = "FfmpegProvisioner::WorksAsync";
        List<(string Topic, string Answer)> needs = [("encoder=libx264", "Encoder libx264")];
        if (Utility.Platform.UsesLinuxHost)
            needs.Add(("demuxer=x11grab", "window_id"));
        if (Utility.Platform.IsLinux)
            needs.Add(("demuxer=pulse", "Demuxer pulse"));
        foreach ((string topic, string answer) in needs)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            OperationResult<ProcessExecution> result = await Processes
                .ExecuteAsync(new ProcessCommand(path, ["-hide_banner", "-h", topic]), timeout.Token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Value?.StandardOutput.Contains(answer, StringComparison.Ordinal) == true)
                continue;
            App.Logger.WriteLine(LOG_IDENT, $"{path} has no {topic}, looking for another FFmpeg");
            return false;
        }
        return true;
    }

    private static async Task<bool> DownloadAsync(CancellationToken token)
    {
        const string LOG_IDENT = "FfmpegProvisioner::DownloadAsync";
        if (await FindDownloadAsync(token).ConfigureAwait(false) is not { } download)
            return false;
        string folder = Path.Combine(Path.GetDirectoryName(ManagedPath)!, "download");
        try
        {
            string archive = Path.Combine(folder, "archive");
            string unpacked = Path.Combine(folder, ExecutableName);
            App.Logger.WriteLine(LOG_IDENT, "Downloading " + download.Url);
            await ResilientDownload
                .DownloadAsync(App.HttpClient, [download.Url], archive, App.FfmpegMaxDownloadBytes, download.Sha256, token: token)
                .ConfigureAwait(false);
            if (download.Url.EndsWith(".zip", StringComparison.Ordinal))
            {
                using ZipArchive zip = ZipFile.OpenRead(archive);
                zip.Entries.First(static entry => entry.Name == ExecutableName).ExtractToFile(unpacked, true);
            }
            else
            {
                string member = Path.GetFileName(download.Url).Replace(".tar.xz", "/bin/ffmpeg", StringComparison.Ordinal);
                OperationResult<ProcessExecution> result = await Processes
                    .ExecuteAsync(new ProcessCommand("tar", ["-xf", archive, "-C", folder, "--strip-components=2", member]), token)
                    .ConfigureAwait(false);
                if (result.Value?.ExitCode != 0)
                    throw new InvalidDataException(result.Failure?.Message ?? result.Value?.StandardError ?? "The archive could not be unpacked");
            }
            if (!Utility.Platform.IsWindows)
                File.SetUnixFileMode(unpacked, (UnixFileMode)0b111_101_101);
            File.SetLastWriteTimeUtc(unpacked, DateTime.UtcNow);
            File.Move(unpacked, ManagedPath, true);
            return true;
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static async Task<(string Url, string Sha256)?> FindDownloadAsync(CancellationToken token)
    {
        bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        if (Utility.Platform.IsMacOS)
        {
            string latest = App.FfmpegMacDownloadUrl + (arm ? "arm64" : "amd64") + "/release/ffmpeg.zip";
            using HttpResponseMessage response = await App
                .HttpClient.GetAsync(latest, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string url = response.RequestMessage!.RequestUri!.AbsoluteUri;
            if (Uri.Compare(new Uri(url), new Uri(latest), UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
                throw new InvalidDataException("The FFmpeg download moved to another host");
            return await ReadChecksumAsync(url, url + ".sha256", token).ConfigureAwait(false);
        }
        if (Utility.Platform.IsFreeBSD)
            return null;
        string target = Utility.Platform.IsWindows ? "win64-gpl.zip" : arm ? "linuxarm64-gpl.tar.xz" : "linux64-gpl.tar.xz";
        string file = App.FfmpegDownloadUrl + "ffmpeg-master-latest-" + target;
        return await ReadChecksumAsync(file, App.FfmpegDownloadUrl + "checksums.sha256", token).ConfigureAwait(false);
    }

    private static async Task<(string Url, string Sha256)> ReadChecksumAsync(string url, string checksums, CancellationToken token)
    {
        string text = await Http.GetStringBoundedAsync(App.HttpClient, checksums, token: token).ConfigureAwait(false);
        string file = Path.GetFileName(url);
        string line = text.Split('\n').Select(static line => line.Trim()).First(line => line.EndsWith(" " + file, StringComparison.Ordinal));
        return (url, line[..line.IndexOf(' ')]);
    }
}
