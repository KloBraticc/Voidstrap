using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voidstrap.Integrations.FastFlagPreview
{
    internal static class VoidRenderPreview
    {
        private const string PlaceResource = "Voidstrap.Resources.FastFlagPreview.rbxl.gz";
        private const string GrassPlaceResource = "Voidstrap.Resources.FastFlagPreviewGrass.rbxl.gz";
        private const int MaxFailures = 3;
        private const int SceneIdleMs = 5000;
        private static readonly int ProcessorCount = Environment.ProcessorCount;
        public static readonly bool LowEnd = ProcessorCount <= 2 || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 4L * 1024 * 1024 * 1024;
        private static readonly SemaphoreSlim SceneGate = new(1, 1);
        private static readonly Timer SceneRelease = new(ReleaseIdleScenes);
        private static readonly Dictionary<string, BitmapSource> Frames = new();
        private static readonly Dictionary<string, FastFlagPreviewFrame> FrameParams = new();
        private static IntPtr _scene;
        private static IntPtr _grassScene;
        private static int _failures;
        private static int _legacyCleaned;

        public static bool IsSupported =>
            RuntimeInformation.OSArchitecture == Architecture.X64
            && (Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsLinux);

        public static bool Ready => IsSupported && _failures < MaxFailures;

        public static int FrameWidth => LowEnd ? 256 : 384;

        public static int FrameHeight => LowEnd ? 144 : 216;

        private static int Width(FastFlagPreviewFrame frame) => frame.Large ? (LowEnd ? 960 : 1600) : FrameWidth;

        private static int Height(FastFlagPreviewFrame frame) => frame.Large ? (LowEnd ? 540 : 900) : FrameHeight;

        internal static string LegacyRootDir => Path.Combine(Paths.LocalAppData, "VoidstrapPreviewRenderer");

        public static BitmapSource? TryGetCached(FastFlagPreviewFrame frame)
        {
            lock (Frames)
                return Frames.TryGetValue(frame.Key, out BitmapSource? image) ? image : null;
        }

        public static BitmapSource? TryGetNearest(FastFlagPreviewFrame frame)
        {
            lock (Frames)
            {
                if (Frames.TryGetValue(frame.Key, out BitmapSource? exact))
                    return exact;
                BitmapSource? best = null;
                int bestScore = int.MaxValue;
                foreach (KeyValuePair<string, BitmapSource> pair in Frames)
                {
                    if (!FrameParams.TryGetValue(pair.Key, out FastFlagPreviewFrame? candidate) || candidate.Large != frame.Large)
                        continue;
                    int score = Score(candidate, frame);
                    if (score >= bestScore)
                        continue;
                    bestScore = score;
                    best = pair.Value;
                }
                return best;
            }
        }

        private static int Score(FastFlagPreviewFrame candidate, FastFlagPreviewFrame target)
        {
            int score = Math.Abs(candidate.Quality - target.Quality) * 100;
            score += Math.Abs(DetailLevel(candidate.Detail) - DetailLevel(target.Detail)) * 20;
            score += Math.Abs(GrassLevel(candidate.Grass) - GrassLevel(target.Grass)) * 10;
            score += Math.Abs(candidate.AliasScale - target.AliasScale) / 5;
            if (candidate.GraySky != target.GraySky)
                score += 5;
            if (candidate.GrassMap != target.GrassMap)
                score += 10000;
            score += (Math.Abs(candidate.GrassMin - target.GrassMin) + Math.Abs(candidate.GrassMax - target.GrassMax)) / 10;
            return score;
        }

        private static int DetailLevel(string value) => value switch { "low" => 0, "medium" => 1, _ => 2 };

        private static int GrassLevel(string value) => value switch { "off" => 0, "reduced" => 1, _ => 2 };

        public static void Warm()
        {
            const string LOG_IDENT = "VoidRenderPreview::Warm";
            if (!Ready)
                return;
            if (Interlocked.Exchange(ref _legacyCleaned, 1) == 0)
                _ = Task.Run(RemoveLegacyRenderer);
            _ = Task.Run(async () =>
            {
                try
                {
                    await RenderAsync(FastFlagPreviewFrame.Default, null, CancellationToken.None);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "The preview renderer could not warm up: " + ex.Message);
                }
            });
        }

        public static void Prewarm(IEnumerable<FastFlagPreviewFrame> frames, bool urgent)
        {
            if (!Ready)
                return;
            FastFlagPreviewFrame[] requested = frames.Distinct().Where(frame => TryGetCached(frame) == null).ToArray();
            if (requested.Length == 0)
                return;
            _ = Task.Run(async () =>
            {
                foreach (FastFlagPreviewFrame frame in requested)
                {
                    try
                    {
                        await RenderAsync(frame, null, CancellationToken.None);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        return;
                    }
                }
            });
        }

        public static async Task<BitmapSource> RenderAsync(FastFlagPreviewFrame frame, IProgress<FastFlagPreviewProgress>? progress, CancellationToken token)
        {
            const string LOG_IDENT = "VoidRenderPreview::RenderAsync";
            if (TryGetCached(frame) is BitmapSource cached)
                return cached;
            if (!Ready)
                throw new InvalidOperationException("The preview renderer is unavailable");
            progress?.Report(new FastFlagPreviewProgress(FastFlagPreviewStage.Rendering, null));
            await SceneGate.WaitAsync(token);
            try
            {
                if (TryGetCached(frame) is BitmapSource ready)
                    return ready;
                BitmapSource image = await Task.Run(() => RenderFrame(frame), token);
                lock (Frames)
                {
                    Frames[frame.Key] = image;
                    FrameParams[frame.Key] = frame;
                }
                _failures = 0;
                return image;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                if (Interlocked.Exchange(ref _failures, MaxFailures) < MaxFailures)
                    App.Logger.WriteWarning(LOG_IDENT, "The preview renderer library cannot load on this system, previews are off: " + ex.Message);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _failures++;
                App.Logger.WriteException(LOG_IDENT, ex);
                throw;
            }
            finally
            {
                SceneRelease.Change(SceneIdleMs, Timeout.Infinite);
                SceneGate.Release();
            }
        }

        private static void ReleaseIdleScenes(object? state)
        {
            const string LOG_IDENT = "VoidRenderPreview::ReleaseIdleScenes";
            if (!SceneGate.Wait(0))
                return;
            try
            {
                if (_scene != IntPtr.Zero || _grassScene != IntPtr.Zero)
                    App.Logger.WriteLine(LOG_IDENT, "Closing the preview places until the next preview");
                CloseScene(ref _scene);
                CloseScene(ref _grassScene);
                lock (Frames)
                {
                    foreach (string key in FrameParams.Where(frame => frame.Value.Large).Select(frame => frame.Key).ToArray())
                    {
                        Frames.Remove(key);
                        FrameParams.Remove(key);
                    }
                }
            }
            finally
            {
                SceneGate.Release();
            }
        }

        private static void CloseScene(ref IntPtr scene)
        {
            if (scene == IntPtr.Zero)
                return;
            VoidRenderNative.Close(scene);
            scene = IntPtr.Zero;
        }

        private static BitmapSource RenderFrame(FastFlagPreviewFrame frame)
        {
            IntPtr scene = frame.GrassMap ? EnsureGrassScene() : EnsureScene();
            ApplyOptions(scene, frame);
            int width = Width(frame);
            int height = Height(frame);
            int scale = Math.Clamp(frame.AliasScale, 25, 100);
            int renderWidth = Math.Max(1, width * scale / 100);
            int renderHeight = Math.Max(1, height * scale / 100);
            uint[] source = new uint[renderWidth * renderHeight];
            unsafe
            {
                fixed (uint* pixels = source)
                {
                    for (int pass = 0; pass < 2; pass++)
                        if (VoidRenderNative.Render(scene, pixels, renderWidth, renderHeight, renderWidth * 4) == 0)
                            throw new InvalidOperationException("The preview renderer failed: " + VoidRenderNative.LastError());
                }
            }
            uint[] output = source;
            if (renderWidth != width || renderHeight != height)
            {
                output = new uint[width * height];
                for (int y = 0; y < height; y++)
                {
                    int sy = Math.Min(renderHeight - 1, y * renderHeight / height);
                    for (int x = 0; x < width; x++)
                        output[y * width + x] = source[sy * renderWidth + Math.Min(renderWidth - 1, x * renderWidth / width)];
                }
            }
            BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, output, width * 4);
            bitmap.Freeze();
            return bitmap;
        }

        private static void ApplyOptions(IntPtr scene, FastFlagPreviewFrame frame)
        {
            int quality = Math.Clamp(frame.Quality, 1, 21);
            Set(scene, "quality", quality <= 3 ? 0 : quality <= 10 ? 1 : 2);
            Set(scene, "shadows", quality <= 3 ? 0 : 1);
            Set(scene, "soft_shadows", quality <= 10 ? 0 : 1);
            Set(scene, "ssao", quality <= 14 ? 0 : 1);
            Set(scene, "specular", quality <= 3 ? 0 : 1);
            Set(scene, "render_distance", quality <= 3 ? 250 : quality <= 10 ? 600 : 0);
            Set(scene, "fxaa", frame.AliasScale < 100 ? 0 : quality <= 3 ? 0 : 1);
            Set(scene, "texture_detail", DetailLevel(frame.Detail) * 0.5);
            Set(scene, "grass", GrassLevel(frame.Grass) * 0.5);
            Set(scene, "gray_sky", frame.GraySky ? 1 : 0);
            Set(scene, "grass_min_distance", frame.GrassMin);
            Set(scene, "grass_max_distance", frame.GrassMax);
            Set(scene, "character", 0);
            Set(scene, "fog", 1);
        }

        private static void Set(IntPtr scene, string name, double value)
        {
            if (VoidRenderNative.SetOption(scene, name, value) == 0)
                throw new InvalidOperationException("The preview renderer rejected an option: " + VoidRenderNative.LastError());
        }

        private static IntPtr EnsureScene()
        {
            const string LOG_IDENT = "VoidRenderPreview::EnsureScene";
            if (_scene != IntPtr.Zero)
                return _scene;
            string path = ExtractPlace(PlaceResource, "FastFlagPreview-");
            IntPtr scene = VoidRenderNative.Open(path);
            if (scene == IntPtr.Zero)
                throw new InvalidOperationException("The preview place could not be opened: " + VoidRenderNative.LastError());
            VoidRenderNative.SetTimeMode(scene, VoidRenderNative.TimeCycle, 0);
            VoidRenderNative.SetTimeOfDay(scene, 9.5f);
            VoidRenderNative.SetCamera(scene, -155f, 212f, -95f, -500f, 330f, 350f, 72f);
            App.Logger.WriteLine(LOG_IDENT, "The preview place is loaded");
            return _scene = scene;
        }

        private static IntPtr EnsureGrassScene()
        {
            const string LOG_IDENT = "VoidRenderPreview::EnsureGrassScene";
            if (_grassScene != IntPtr.Zero)
                return _grassScene;
            string path = ExtractPlace(GrassPlaceResource, "FastFlagPreviewGrass-");
            IntPtr scene = VoidRenderNative.Open(path);
            if (scene == IntPtr.Zero)
                throw new InvalidOperationException("The grass preview place could not be opened: " + VoidRenderNative.LastError());
            VoidRenderNative.SetTimeMode(scene, VoidRenderNative.TimePlace, 0);
            App.Logger.WriteLine(LOG_IDENT, "The grass preview place is loaded");
            return _grassScene = scene;
        }

        private static string ExtractPlace(string resource, string prefix)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string hash;
            using (Stream source = assembly.GetManifestResourceStream(resource) ?? throw new InvalidOperationException("The preview place is missing"))
                hash = Convert.ToHexString(SHA256.HashData(source))[..12];
            Directory.CreateDirectory(Paths.Temp);
            string path = Path.Combine(Paths.Temp, prefix + hash + ".rbxl");
            if (File.Exists(path))
                return path;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (Stream source = assembly.GetManifestResourceStream(resource) ?? throw new InvalidOperationException("The preview place is missing"))
            using (GZipStream place = new(source, CompressionMode.Decompress))
            using (FileStream target = File.Create(temp))
                place.CopyTo(target);
            File.Move(temp, path, true);
            return path;
        }

        private static void RemoveLegacyRenderer()
        {
            const string LOG_IDENT = "VoidRenderPreview::RemoveLegacyRenderer";
            try
            {
                if (Directory.Exists(LegacyRootDir))
                {
                    Directory.Delete(LegacyRootDir, true);
                    App.Logger.WriteLine(LOG_IDENT, "Removed the old preview renderer folder");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The old preview renderer folder could not be removed: " + ex.Message);
            }
        }
    }
}
