using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Voidstrap.Models;

namespace Voidstrap.Integrations.FastFlagPreview
{
    internal static class RustudioRenderer
    {
        private const string Version = "0.10.2";
        private const string WindowsUrl = "https://github.com/rustudio-org/rustudio/releases/download/v0.10.2/rustudio-windows-x64.zip";
        private const string WindowsSha256 = "69b5b2fa15d5eaf59dde386f665b140b5a9d010d3836f29d7317f3f8d7a379f0";
        private const string LinuxUrl = "https://github.com/rustudio-org/rustudio/releases/download/v0.10.2/rustudio-linux-x86_64.tar.gz";
        private const string LinuxSha256 = "0f53313f6d07d5e8a21655fd427f14b13bdb8821a73010d2416166b5c53d13b4";
        private const long MaxDownloadBytes = 256L * 1024 * 1024;
        private const int ContentTimeoutMs = 600_000;
        private const int RenderTimeoutMs = 90_000;
        private static readonly SemaphoreSlim InstallGate = new(1, 1);
        private static readonly SemaphoreSlim RenderGate = new(1, 1);

        public static bool IsSupported =>
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64
            && (Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsLinux);

        private static string RootDir => Path.Combine(Paths.Extensions, "Rustudio");

        private static string BinDir => Path.Combine(RootDir, "bin");

        private static string ExePath => Path.Combine(BinDir, Voidstrap.Utility.Platform.IsWindows ? "rustudio-windows-x64/rustudio.exe" : "rustudio-linux-x86_64/rustudio");

        private static string MarkerPath => Path.Combine(RootDir, ".version");

        private static string ContentMarkerPath => Path.Combine(RootDir, ".content");

        private static string PlacePath => Path.Combine(RootDir, "FastFlagPreview.rbxlx");

        private static bool IsInstalled
        {
            get
            {
                try
                {
                    return File.Exists(ExePath)
                        && File.Exists(ContentMarkerPath)
                        && File.Exists(MarkerPath)
                        && File.ReadAllText(MarkerPath).Trim() == Version;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        public static async Task EnsureInstalledAsync(CancellationToken token)
        {
            const string LOG_IDENT = "RustudioRenderer::EnsureInstalledAsync";
            await InstallGate.WaitAsync(token);
            try
            {
                if (IsInstalled)
                    return;
                Directory.CreateDirectory(RootDir);
                if (!File.Exists(MarkerPath) || File.ReadAllText(MarkerPath).Trim() != Version || !File.Exists(ExePath))
                {
                    App.Logger.WriteLine(LOG_IDENT, "Downloading the pinned rustudio renderer");
                    await InstallBinaryAsync(token);
                    File.WriteAllText(MarkerPath, Version);
                }
                App.Logger.WriteLine(LOG_IDENT, "Installing Studio content for the renderer");
                int exit = await RunAsync(new[] { "--install-studio-content" }, null, ContentTimeoutMs, token);
                if (exit != 0)
                    throw new InvalidOperationException("rustudio could not install Studio content, exit code " + exit);
                File.WriteAllText(ContentMarkerPath, Version);
            }
            finally
            {
                InstallGate.Release();
            }
        }

        public static async Task<BitmapSource> RenderAsync(FastFlagPreviewSettings settings, int width, int height, CancellationToken token)
        {
            await EnsureInstalledAsync(token);
            await RenderGate.WaitAsync(token);
            string output = Path.Combine(RootDir, "render-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                WritePlace();
                Dictionary<string, string> env = new()
                {
                    ["RUSTUDIO_PERF_QUALITY"] = "automatic",
                    ["RUSTUDIO_AUTO_QUALITY_LEVEL"] = Math.Clamp(settings.Quality, 1, 21).ToString(),
                    ["RUSTUDIO_PERF_SHADOWS"] = settings.ShadowIntensity <= 0 ? "off" : settings.ShadowIntensity < 0.75 ? "reduced" : "full",
                    ["RUSTUDIO_PERF_GRASS"] = settings.MaxGrassDistance <= 0 ? "off" : settings.MaxGrassDistance < 200 ? "reduced" : "full",
                    ["RUSTUDIO_PERF_DETAIL"] = settings.LowPolyMeshes || settings.TextureLevel <= 1 ? "low" : settings.TextureLevel == 2 ? "medium" : "high",
                };
                string[] args =
                {
                    "--headless", "--no-ui",
                    "--window", Math.Clamp(width, 160, 1920) + "x" + Math.Clamp(height, 120, 1080),
                    "--camera", "90,30,90,45,-12",
                    "--screenshot", output,
                    "--log", Path.Combine(RootDir, "render.log"),
                    PlacePath,
                };
                int exit = await RunAsync(args, env, RenderTimeoutMs, token);
                if (exit != 0 || !File.Exists(output))
                    throw new InvalidOperationException("rustudio render failed, exit code " + exit);
                byte[] bytes = await File.ReadAllBytesAsync(output, token);
                BitmapImage image = new();
                using (MemoryStream stream = new(bytes))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                }
                image.Freeze();
                return image;
            }
            finally
            {
                try { File.Delete(output); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                RenderGate.Release();
            }
        }

        private static void WritePlace()
        {
            using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("Voidstrap.Resources.FastFlagPreview.rbxlx")
                ?? throw new InvalidOperationException("The preview place is missing");
            using FileStream target = File.Create(PlacePath);
            source.CopyTo(target);
        }

        private static async Task InstallBinaryAsync(CancellationToken token)
        {
            bool windows = Voidstrap.Utility.Platform.IsWindows;
            string archive = Path.Combine(RootDir, "download.tmp");
            try
            {
                File.Delete(archive);
                await DownloadAsync(windows ? WindowsUrl : LinuxUrl, archive, token);
                await using (FileStream file = File.OpenRead(archive))
                {
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                    if (!hash.Equals(windows ? WindowsSha256 : LinuxSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The rustudio download failed its pinned SHA 256 check");
                }
                if (Directory.Exists(BinDir))
                    Directory.Delete(BinDir, true);
                Directory.CreateDirectory(BinDir);
                if (windows)
                {
                    ZipFile.ExtractToDirectory(archive, BinDir);
                }
                else
                {
                    await using FileStream file = File.OpenRead(archive);
                    await using GZipStream gzip = new(file, CompressionMode.Decompress);
                    await TarFile.ExtractToDirectoryAsync(gzip, BinDir, true, token);
                    File.SetUnixFileMode(ExePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                if (!File.Exists(ExePath))
                    throw new InvalidDataException("The rustudio archive did not contain the renderer");
            }
            finally
            {
                try { File.Delete(archive); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private static async Task DownloadAsync(string url, string destination, CancellationToken token)
        {
            using HttpResponseMessage response = await App.HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps
                || !(finalUri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) || finalUri.Host.EndsWith("githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The download did not come from GitHub over HTTPS");
            if (response.Content.Headers.ContentLength is long length && (length <= 0 || length > MaxDownloadBytes))
                throw new InvalidDataException("The download has an invalid size");
            await using Stream source = await response.Content.ReadAsStreamAsync(token);
            await using FileStream target = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            byte[] buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token)) > 0)
            {
                total += read;
                if (total > MaxDownloadBytes)
                    throw new InvalidDataException("The download exceeded the size limit");
                await target.WriteAsync(buffer.AsMemory(0, read), token);
            }
        }

        private static async Task<int> RunAsync(IEnumerable<string> args, Dictionary<string, string>? extra, int timeoutMs, CancellationToken token)
        {
            ProcessStartInfo psi = new()
            {
                FileName = ExePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = RootDir,
            };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            psi.Environment["RUSTUDIO_CACHE_DIR"] = Path.Combine(RootDir, "cache");
            psi.Environment["RUSTUDIO_CONTENT_DIR"] = Path.Combine(RootDir, "content");
            psi.Environment["RUSTUDIO_STUDIO_DOWNLOAD_DIR"] = Path.Combine(RootDir, "studio");
            psi.Environment["RUSTUDIO_SETTINGS_FILE"] = Path.Combine(RootDir, "settings.json");
            foreach (string key in new[] { "RUSTUDIO_NO_SETTINGS_SAVE", "RUSTUDIO_NO_UPDATE_CHECK", "RUSTUDIO_NO_PLUGINS", "RUSTUDIO_NO_SESSION", "RUSTUDIO_NO_RECENT", "RUSTUDIO_NO_START_PAGE" })
                psi.Environment[key] = "1";
            if (extra != null)
                foreach (KeyValuePair<string, string> pair in extra)
                    psi.Environment[pair.Key] = pair.Value;

            using Process process = Process.Start(psi) ?? throw new InvalidOperationException("rustudio could not be started");
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                throw;
            }
            return process.ExitCode;
        }
    }
}
