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
        private const string PlaceResource = "Voidstrap.Resources.FastFlagPreview.rbxl.gz";
        private const string Camera = "57.3,24.9,-137.9,-12,-10";
        private const long MaxDownloadBytes = 256L * 1024 * 1024;
        private const long RequiredFreeBytes = 700L * 1024 * 1024;
        private const int ContentTimeoutMs = 900_000;
        private const int RenderTimeoutMs = 120_000;
        private const int MaxFailures = 3;
        private static readonly SemaphoreSlim InstallGate = new(1, 1);
        private static readonly Dictionary<string, BitmapSource> Frames = new();
        public static readonly bool LowEnd = Environment.ProcessorCount <= 2 || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 4L * 1024 * 1024 * 1024;

        private static readonly int Concurrency = LowEnd ? 1 : Math.Clamp(Environment.ProcessorCount / 3, 2, 4);

        private static readonly SemaphoreSlim RenderGate = new(Concurrency, Concurrency);

        private static readonly SemaphoreSlim PlaceGate = new(1, 1);

        private static bool _placeWritten;

        private static string? _placeHash;
        private static int _failures;

        public static bool IsSupported =>
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64
            && (Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsLinux);

        public static int FrameWidth => LowEnd ? 256 : 384;

        public static int FrameHeight => LowEnd ? 144 : 216;

        private static int Width(FastFlagPreviewFrame frame) => frame.Large ? (LowEnd ? 960 : 1600) : FrameWidth;

        private static int Height(FastFlagPreviewFrame frame) => frame.Large ? (LowEnd ? 540 : 900) : FrameHeight;

        internal static string RootDir => Path.Combine(Paths.LocalAppData, "VoidstrapPreviewRenderer");

        private static string BinDir => Path.Combine(RootDir, "bin");

        private static string FramesDir => Path.Combine(RootDir, "frames");

        private static string ExePath => Path.Combine(BinDir, Voidstrap.Utility.Platform.IsWindows ? "rustudio-windows-x64/rustudio.exe" : "rustudio-linux-x86_64/rustudio");

        private static string MarkerPath => Path.Combine(RootDir, ".version");

        private static string ContentMarkerPath => Path.Combine(RootDir, ".content");

        private static string AssetsMarkerPath => Path.Combine(RootDir, ".assets");

        private static string PlacePath => Path.Combine(RootDir, "FastFlagPreview.rbxl");

        private static bool Marked(string path)
        {
            try
            {
                return File.Exists(path) && File.ReadAllText(path).Trim() == Version;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static BitmapSource? TryGetCached(FastFlagPreviewFrame frame)
        {
            lock (Frames)
                return Frames.TryGetValue(CacheKey(frame, RobloxCookie.Exists), out BitmapSource? image) ? image : null;
        }

        private static readonly LinkedList<FastFlagPreviewFrame> Queue = new();
        private static int _workers;

        public static void Prewarm(IEnumerable<FastFlagPreviewFrame> frames, bool urgent)
        {
            if (!IsSupported || _failures >= MaxFailures || !Marked(ContentMarkerPath) || !File.Exists(ExePath))
                return;
            lock (Queue)
            {
                foreach (FastFlagPreviewFrame frame in urgent ? frames.Reverse() : frames)
                {
                    if (TryGetCached(frame) != null)
                        continue;
                    Queue.Remove(frame);
                    if (urgent)
                        Queue.AddFirst(frame);
                    else
                        Queue.AddLast(frame);
                }
                int start = Math.Min(Concurrency - _workers, Queue.Count);
                if (start <= 0)
                    return;
                _workers += start;
                for (int i = 0; i < start; i++)
                    _ = Task.Run(DrainQueueAsync);
            }
        }

        private static async Task DrainQueueAsync()
        {
            while (true)
            {
                FastFlagPreviewFrame frame;
                lock (Queue)
                {
                    if (Queue.First is not LinkedListNode<FastFlagPreviewFrame> node || _failures >= MaxFailures)
                    {
                        Queue.Clear();
                        _workers--;
                        return;
                    }
                    frame = node.Value;
                    Queue.RemoveFirst();
                }
                try
                {
                    await RenderAsync(frame, null, CancellationToken.None);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                }
            }
        }

        private static string CacheKey(FastFlagPreviewFrame frame, bool signedIn) => frame.Key + (signedIn ? "-a" : "-g");

        private static readonly Dictionary<string, SemaphoreSlim> FrameGates = new();

        private static SemaphoreSlim FrameGateFor(string key)
        {
            lock (FrameGates)
                return FrameGates.TryGetValue(key, out SemaphoreSlim? gate) ? gate : FrameGates[key] = new SemaphoreSlim(1, 1);
        }

        public static async Task<BitmapSource> RenderAsync(FastFlagPreviewFrame frame, IProgress<FastFlagPreviewProgress>? progress, CancellationToken token)
        {
            const string LOG_IDENT = "RustudioRenderer::RenderAsync";
            if (TryGetCached(frame) is BitmapSource cached)
                return cached;
            if (!IsSupported || _failures >= MaxFailures)
                throw new InvalidOperationException("The preview renderer is unavailable");
            string key = CacheKey(frame, RobloxCookie.Exists);
            SemaphoreSlim frameGate = FrameGateFor(key);
            await frameGate.WaitAsync(token);
            try
            {
                if (TryGetCached(frame) is BitmapSource ready)
                    return ready;
                try
                {
                    await EnsureInstalledAsync(progress, token);
                    progress?.Report(new FastFlagPreviewProgress(FastFlagPreviewStage.Rendering, null));
                    await RenderGate.WaitAsync(token);
                    try
                    {
                        if (TryGetCached(frame) is BitmapSource rendered)
                            return rendered;
                        string? cookie = RobloxCookie.Get();
                        string path = Path.Combine(FramesDir, PlaceHash + "-r3-" + key + "-" + Width(frame) + "x" + Height(frame) + ".png");
                        if (!File.Exists(path))
                            await RenderFileAsync(frame, path, cookie, token);
                        BitmapSource image = Load(await File.ReadAllBytesAsync(path, token));
                        lock (Frames)
                            Frames[key] = image;
                        _failures = 0;
                        return image;
                    }
                    finally
                    {
                        RenderGate.Release();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _failures++;
                    App.Logger.WriteException(LOG_IDENT, ex);
                    throw;
                }
            }
            finally
            {
                frameGate.Release();
            }
        }

        private static string PlaceHash
        {
            get
            {
                if (_placeHash != null)
                    return _placeHash;
                using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(PlaceResource)
                    ?? throw new InvalidOperationException("The preview place is missing");
                return _placeHash = Convert.ToHexString(SHA256.HashData(source))[..12];
            }
        }

        private static BitmapSource Load(byte[] bytes)
        {
            BitmapImage image = new();
            using MemoryStream stream = new(bytes);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        private static async Task RenderFileAsync(FastFlagPreviewFrame frame, string path, string? cookie, CancellationToken token)
        {
            Directory.CreateDirectory(FramesDir);
            await PlaceGate.WaitAsync(token);
            try
            {
                if (!_placeWritten)
                {
                    using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(PlaceResource)
                        ?? throw new InvalidOperationException("The preview place is missing"))
                    using (GZipStream place = new(source, CompressionMode.Decompress))
                    using (FileStream target = File.Create(PlacePath))
                        await place.CopyToAsync(target, token);
                    _placeWritten = true;
                }
            }
            finally
            {
                PlaceGate.Release();
            }
            string unique = Guid.NewGuid().ToString("N");
            string temp = path + "." + unique + ".tmp.png";
            string logFile = path + "." + unique + ".log";
            string cookieFile = Path.Combine(RootDir, "session-" + Guid.NewGuid().ToString("N"));
            TryDelete(temp);
            try
            {
                Dictionary<string, string> env = new()
                {
                    ["RUSTUDIO_PERF_QUALITY"] = frame.Quality <= 3 || frame.Quality >= 21 ? "manual" : "automatic",
                    ["RUSTUDIO_AUTO_QUALITY_LEVEL"] = frame.Quality.ToString(),
                    ["RUSTUDIO_PERF_DETAIL"] = Lowest(frame.Detail, frame.Quality <= 3 ? "low" : frame.Quality <= 10 ? "medium" : "high"),
                    ["RUSTUDIO_PERF_GRASS"] = Lowest(frame.Grass, frame.Quality <= 3 ? "off" : frame.Quality <= 10 ? "reduced" : "full"),
                    ["RUSTUDIO_PERF_SHADOWS"] = frame.Quality <= 3 ? "off" : frame.Quality <= 10 ? "reduced" : "full",
                    ["RUSTUDIO_PERF_SSAO"] = frame.Quality <= 14 ? "off" : "on",
                    ["RUSTUDIO_PERF_BLOOM"] = frame.Quality <= 3 ? "off" : "on",
                };
                string[] args =
                {
                    "--headless", "--no-ui",
                    "--window", Width(frame) * frame.AliasScale / 100 + "x" + Height(frame) * frame.AliasScale / 100,
                    "--camera", Camera,
                    "--screenshot", temp,
                    "--log", logFile,
                    PlacePath,
                };
                if (!string.IsNullOrEmpty(cookie))
                {
                    FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
                    if (!OperatingSystem.IsWindows())
                        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    await using (FileStream stream = new(cookieFile, options))
                    await using (StreamWriter writer = new(stream))
                        await writer.WriteAsync(cookie);
                    env["RUSTUDIO_COOKIE_FILE"] = cookieFile;
                }
                if (!string.IsNullOrEmpty(cookie))
                    args = args[..^1].Concat(new[] { "--shot-after", File.Exists(AssetsMarkerPath) ? "3" : "10", PlacePath }).ToArray();
                int exit = await RunAsync(args, env, RenderTimeoutMs, token);
                if (exit != 0)
                    throw new InvalidOperationException("The preview renderer failed, exit code " + exit);
                if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                    throw new InvalidOperationException("The preview renderer did not write a screenshot, exit code " + exit);
                if (!string.IsNullOrEmpty(cookie) && !File.Exists(AssetsMarkerPath))
                    File.WriteAllText(AssetsMarkerPath, Version);
                if (frame.GraySky || frame.AliasScale < 100)
                    WriteProcessed(temp, path, frame);
                else
                    File.Move(temp, path, true);
            }
            finally
            {
                TryDelete(cookieFile);
                try
                {
                    if (File.Exists(logFile))
                        File.Move(logFile, Path.Combine(RootDir, "render.log"), true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    TryDelete(logFile);
                }
                TryDelete(temp);
            }
        }

        private static async Task EnsureInstalledAsync(IProgress<FastFlagPreviewProgress>? progress, CancellationToken token)
        {
            const string LOG_IDENT = "RustudioRenderer::EnsureInstalledAsync";
            if (Marked(ContentMarkerPath) && File.Exists(ExePath))
                return;
            await InstallGate.WaitAsync(token);
            try
            {
                if (Marked(ContentMarkerPath) && File.Exists(ExePath))
                    return;
                Directory.CreateDirectory(RootDir);
                if (new DriveInfo(Path.GetPathRoot(RootDir) ?? RootDir).AvailableFreeSpace < RequiredFreeBytes)
                    throw new IOException("Not enough free disk space for the preview renderer");
                if (!Marked(MarkerPath) || !File.Exists(ExePath))
                {
                    App.Logger.WriteLine(LOG_IDENT, "Downloading the pinned preview renderer");
                    progress?.Report(new FastFlagPreviewProgress(FastFlagPreviewStage.Downloading, 0));
                    await InstallBinaryAsync(progress, token);
                    File.WriteAllText(MarkerPath, Version);
                }
                App.Logger.WriteLine(LOG_IDENT, "Installing Studio content for the preview renderer");
                progress?.Report(new FastFlagPreviewProgress(FastFlagPreviewStage.Preparing, null));
                int exit = await RunAsync(new[] { "--install-studio-content" }, null, ContentTimeoutMs, token);
                if (exit != 0)
                    throw new InvalidOperationException("The preview renderer could not install Studio content, exit code " + exit);
                await RenderFileAsync(FastFlagPreviewFrame.Default, Path.Combine(RootDir, "warmup.png"), RobloxCookie.Get(), token);
                TryDelete(Path.Combine(RootDir, "warmup.png"));
                Compress();
                File.WriteAllText(ContentMarkerPath, Version);
            }
            finally
            {
                InstallGate.Release();
            }
        }

        private static void Compress()
        {
            const string LOG_IDENT = "RustudioRenderer::Compress";
            if (!Voidstrap.Utility.Platform.IsWindows)
                return;
            try
            {
                ProcessStartInfo psi = new()
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "compact.exe"),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                };
                foreach (string arg in new[] { "/c", "/s:" + RootDir, "/i", "/q", "/exe:lzx" })
                    psi.ArgumentList.Add(arg);
                using Process? process = Process.Start(psi);
                if (process == null)
                    return;
                process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(300_000))
                    process.Kill(true);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "The renderer folder could not be compressed: " + ex.Message);
            }
        }

        private static async Task InstallBinaryAsync(IProgress<FastFlagPreviewProgress>? progress, CancellationToken token)
        {
            bool windows = Voidstrap.Utility.Platform.IsWindows;
            string archive = Path.Combine(RootDir, "download.tmp");
            try
            {
                TryDelete(archive);
                await DownloadAsync(windows ? WindowsUrl : LinuxUrl, archive, progress, token);
                await using (FileStream file = File.OpenRead(archive))
                {
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                    if (!hash.Equals(windows ? WindowsSha256 : LinuxSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The preview renderer download failed its pinned SHA 256 check");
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
                    await using (FileStream file = File.OpenRead(archive))
                    await using (GZipStream gzip = new(file, CompressionMode.Decompress))
                        await TarFile.ExtractToDirectoryAsync(gzip, BinDir, true, token);
                    File.SetUnixFileMode(ExePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                if (!File.Exists(ExePath))
                    throw new InvalidDataException("The preview renderer archive did not contain the renderer");
            }
            finally
            {
                TryDelete(archive);
            }
        }

        private static async Task DownloadAsync(string url, string destination, IProgress<FastFlagPreviewProgress>? progress, CancellationToken token)
        {
            using HttpResponseMessage response = await App.HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps
                || !(finalUri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) || finalUri.Host.EndsWith("githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The download did not come from GitHub over HTTPS");
            long? length = response.Content.Headers.ContentLength;
            if (length is long size && (size <= 0 || size > MaxDownloadBytes))
                throw new InvalidDataException("The download has an invalid size");
            await using Stream source = await response.Content.ReadAsStreamAsync(token);
            await using FileStream target = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            byte[] buffer = new byte[81920];
            long total = 0;
            int lastPercent = -1;
            int read;
            while ((read = await source.ReadAsync(buffer, token)) > 0)
            {
                total += read;
                if (total > MaxDownloadBytes)
                    throw new InvalidDataException("The download exceeded the size limit");
                await target.WriteAsync(buffer.AsMemory(0, read), token);
                if (length is long expected && (int)(total * 100 / expected) is int percent && percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(new FastFlagPreviewProgress(FastFlagPreviewStage.Downloading, percent));
                }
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
            psi.Environment.Remove("RUSTUDIO_ACCOUNT_ID");
            if (extra?.ContainsKey("RUSTUDIO_COOKIE_FILE") == true)
                psi.Environment.Remove("RUSTUDIO_NO_SESSION");
            if (extra != null)
                foreach (KeyValuePair<string, string> pair in extra)
                    psi.Environment[pair.Key] = pair.Value;

            using Process process = Process.Start(psi) ?? throw new InvalidOperationException("The preview renderer could not be started");
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
            }
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
                if (token.IsCancellationRequested)
                    throw;
                throw new TimeoutException("The preview renderer timed out");
            }
            return process.ExitCode;
        }

        private static void WriteProcessed(string source, string destination, FastFlagPreviewFrame frame)
        {
            BitmapSource image = new FormatConvertedBitmap(Load(File.ReadAllBytes(source)), System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int sourceWidth = image.PixelWidth;
            int sourceHeight = image.PixelHeight;
            byte[] sourcePixels = new byte[sourceWidth * 4 * sourceHeight];
            image.CopyPixels(sourcePixels, sourceWidth * 4, 0);
            int width = Width(frame);
            int height = Height(frame);
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            for (int y = 0; y < height; y++)
            {
                int sy = Math.Min(sourceHeight - 1, y * sourceHeight / height);
                for (int x = 0; x < width; x++)
                {
                    int sx = Math.Min(sourceWidth - 1, x * sourceWidth / width);
                    Buffer.BlockCopy(sourcePixels, (sy * sourceWidth + sx) * 4, pixels, (y * width + x) * 4, 4);
                }
            }
            if (frame.GraySky)
                PaintGraySky(pixels, width, height);
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride)));
            using FileStream output = File.Create(destination);
            encoder.Save(output);
        }

        private static void PaintGraySky(byte[] pixels, int width, int height)
        {
            bool[] seen = new bool[width * height];
            Stack<int> pending = new();
            for (int x = 0; x < width; x++)
                pending.Push(x);
            while (pending.Count > 0)
            {
                int index = pending.Pop();
                if (seen[index])
                    continue;
                seen[index] = true;
                int offset = index * 4;
                int blue = pixels[offset];
                int green = pixels[offset + 1];
                int red = pixels[offset + 2];
                if (blue < red + 30 || blue < green)
                    continue;
                byte gray = (byte)Math.Clamp(110 + (red + green + blue) / 12, 0, 255);
                pixels[offset] = gray;
                pixels[offset + 1] = gray;
                pixels[offset + 2] = gray;
                int x0 = index % width;
                int y0 = index / width;
                if (x0 > 0) pending.Push(index - 1);
                if (x0 < width - 1) pending.Push(index + 1);
                if (y0 < height - 1) pending.Push(index + width);
                if (y0 > 0) pending.Push(index - width);
            }
        }

        private static string Lowest(string a, string b)
        {
            string[] order = { "off", "low", "reduced", "medium", "high", "full" };
            return Array.IndexOf(order, a) <= Array.IndexOf(order, b) ? a : b;
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
