using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Voidstrap.Integrations.RiShade
{
    // ReShade for Sober, Rosemary and Mocktail. Effects run through Voidstrap's ReShade
    // Vulkan layer (native/reshade_overlay), which hooks Roblox's render passes,
    // captures the depth buffer next to the swapchain images and draws the
    // in-game ReShade menu, so depth aware effects work without changing any
    // Roblox shader. Builds without the layer fall back to vkBasalt.
    internal static class LinuxReShade
    {
        private const string LogIdent = "LinuxReShade";
        // The same list ReShade's own installer offers: every effect package.
        private const string PackageListUrl = "https://raw.githubusercontent.com/crosire/reshade-shaders/list/EffectPackages.ini";
        private const string PackMarkerName = ".voidstrap-pack";
        private const string PackVersion = "all-packages-1";
        private const string OverlayResource = "Voidstrap.Resources.Linux.libvoidstrap_reshade.so";
        private const string CheckerResource = "Voidstrap.Resources.Linux.voidstrap-fxcheck";
        // Written by voidstrap-fxcheck: effects the layer cannot run. The layer
        // reads the same file to hide them from its in-game menu.
        private const string UnsupportedFileName = ".voidstrap-unsupported";
        private const string CheckerHeader = "# voidstrap-fxcheck 2";
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly SemaphoreSlim CheckGate = new(1, 1);
        private static HashSet<string>? _unsupported;
        private static DateTime _unsupportedStamp;
        private static readonly SemaphoreSlim DownloadGate = new(1, 1);
        private static readonly object OverlayGate = new();
        private static string? _overlayDirectory;
        private static bool _overlayChecked;

        private const string OverlayManifest = """
            {
              "file_format_version": "1.0.0",
              "layer": {
                "name": "VK_LAYER_VOIDSTRAP_reshade",
                "type": "GLOBAL",
                "library_path": "./libvoidstrap_reshade.so",
                "api_version": "1.3.223",
                "implementation_version": "1",
                "description": "Voidstrap ReShade layer with the in-game menu",
                "functions": {
                  "vkGetInstanceProcAddr": "vkBasalt_GetInstanceProcAddr",
                  "vkGetDeviceProcAddr": "vkBasalt_GetDeviceProcAddr"
                },
                "enable_environment": { "ENABLE_VOIDSTRAP_RESHADE": "1" },
                "disable_environment": { "DISABLE_VOIDSTRAP_RESHADE": "1" }
              }
            }
            """;

        private const string OverlaySoberWrapper = """
            #!/bin/sh
            target=
            for parent in /usr/lib/*-linux-gnu/GL /usr/lib/extensions/vulkan; do
                candidate="$parent/VoidstrapReShade"
                if mkdir -p "$candidate" 2>/dev/null && cp -f "$VOIDSTRAP_RESHADE_LAYER_SOURCE/libvoidstrap_reshade.so" "$VOIDSTRAP_RESHADE_LAYER_SOURCE/voidstrap_reshade.json" "$candidate/"; then
                    target="$candidate"
                    break
                fi
            done
            if [ -n "$target" ]; then
                export VK_ADD_LAYER_PATH="$target"
            else
                echo "Voidstrap: ReShade could not be copied into the sandbox, starting Sober without it" >&2
                unset VK_LOADER_LAYERS_ENABLE
            fi
            if [ "${VOIDSTRAP_MANGOHUD:-0}" = "1" ] && [ -x /usr/lib/extensions/vulkan/MangoHud/bin/mangohud ]; then
                exec /usr/lib/extensions/vulkan/MangoHud/bin/mangohud /app/bin/sober "$@"
            fi
            exec /app/bin/sober "$@"

            """;

        private const string ReflectionPass = "void PS_FilterV(";
        private const string ReflectionStrength = "float alpha = reflection.w;";
        private const string FlatnessFunction = """
            float VoidstrapFlatness(float2 uv)
            {
                float3 sum = 0.0;
                for (int x = -2; x <= 2; x++)
                {
                    for (int y = -2; y <= 2; y++)
                        sum += tex2Dlod(sCommonTex1, float4(uv + (float2(x, y) * 2.0 + 0.5) * qUINT::PIXEL_SIZE, 0, 0)).xyz * 2.0 - 1.0;
                }
                return smoothstep(0.92, 0.99, length(sum) / 25.0);
            }


            """;

        private sealed record ShaderRepair(string Folder, string File, string Problem, params (string Original, string Repaired)[] Changes);

        private static readonly ShaderRepair[] ShaderRepairs =
        [
            new("qUINT", "qUINT_ssr.fx", "grain on grass and leaves",
                (ReflectionPass, FlatnessFunction + ReflectionPass),
                (ReflectionStrength, ReflectionStrength.TrimEnd(';') + " * VoidstrapFlatness(i.uv);")),
            new("Insane-Shaders", "ReVeil.fx", "never finished loading in a square window",
                ("int((b) > (a)) * (b)", "int((b) >= (a)) * (b)")),
            new("Insane-Shaders", "BilateralComic.fx", "grey blocks in dark areas",
                ("return (normalize(min(cross(-vDeriv, hDeriv), 0.00001)) * 0.5 + 0.5);",
                 "float3 direction = min(cross(-vDeriv, hDeriv), 0.00001); return (dot(direction, direction) > 0.0 ? normalize(direction) : float3(0.0, 0.0, 0.0)) * 0.5 + 0.5;")),
        ];

        public static event EventHandler? Changed;

        public static string Root => Path.Combine(Voidstrap.Platform.Linux.LinuxEffectLayers.ConfigDirectory, "reshade");

        private static string PreviousRoot => Root + ".old";

        public static string ShaderDirectory => Path.Combine(Root, "Shaders");

        public static string TextureDirectory => Path.Combine(Root, "Textures");

        public static bool ShadersInstalled
        {
            get
            {
                try
                {
                    return File.Exists(Path.Combine(ShaderDirectory, "ReShade.fxh"))
                        && File.Exists(Path.Combine(Root, PackMarkerName))
                        && File.ReadAllText(Path.Combine(Root, PackMarkerName)).Trim() == PackVersion;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        private static int _packagesDone;

        public static int PackagesDone => Volatile.Read(ref _packagesDone);

        public static int PackagesTotal { get; private set; }

        public static bool IsDownloading { get; private set; }

        public static string? LastError { get; private set; }

        public static bool RuntimeSupported =>
            Voidstrap.Utility.Platform.UsesLinuxHost
            && (
                Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime is Voidstrap.Utility.LinuxRuntimeChoice.Sober or Voidstrap.Utility.LinuxRuntimeChoice.Mocktail
                || (Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesRosemary && !Voidstrap.Utility.Platform.IsFreeBSD)
            );

        public static bool BlockedByRiShade =>
            App.Settings.Prop.RiShadeEnabled && LinuxRiShadeShaders.RuntimeSupported;

        public static bool IsChecking { get; private set; }

        // Set when a check fails, so the settings page does not keep retrying it
        public static bool CheckFailed { get; private set; }

        private static string UnsupportedFile => Path.Combine(Root, UnsupportedFileName);

        // True once the installed pack was checked by this version of the checker.
        public static bool CompatibilityChecked
        {
            get
            {
                try
                {
                    return File.Exists(UnsupportedFile)
                        && File.ReadLines(UnsupportedFile).FirstOrDefault() == CheckerHeader
                        && File.GetLastWriteTimeUtc(UnsupportedFile) >= File.GetLastWriteTimeUtc(Path.Combine(Root, PackMarkerName));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        private static HashSet<string> Unsupported()
        {
            try
            {
                if (!File.Exists(UnsupportedFile))
                    return new HashSet<string>(StringComparer.Ordinal);
                DateTime stamp = File.GetLastWriteTimeUtc(UnsupportedFile);
                if (_unsupported is null || stamp != _unsupportedStamp)
                {
                    _unsupported = File.ReadLines(UnsupportedFile)
                        .Where(line => line.Length > 0 && line[0] != '#')
                        .Select(line => line.Trim())
                        .ToHashSet(StringComparer.Ordinal);
                    _unsupportedStamp = stamp;
                }
                return _unsupported;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }
        }

        private static bool IsSupported(string relativePath, HashSet<string> unsupported)
        {
            return !unsupported.Contains(relativePath.Replace(Path.DirectorySeparatorChar, '/'));
        }

        // Effects the layer can run. Ones that fail to compile or hang the
        // graphics card are left out once the pack has been checked.
        public static IReadOnlyList<string> AvailableEffects()
        {
            try
            {
                if (!Directory.Exists(ShaderDirectory))
                    return Array.Empty<string>();
                HashSet<string> unsupported = Unsupported();
                return Directory
                    .EnumerateFiles(ShaderDirectory, "*.fx", SearchOption.AllDirectories)
                    .Select(path => Path.GetRelativePath(ShaderDirectory, path))
                    .Where(name => IsSupported(name, unsupported))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        public static IReadOnlyList<string> MissingEffects()
        {
            if (!ShadersInstalled)
                return Array.Empty<string>();
            return App.Settings.Prop.LinuxReShadeEffects
                .Where(name => !File.Exists(Path.Combine(ShaderDirectory, name)))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        public static IReadOnlyList<string> EnabledEffectPaths()
        {
            if (!ShadersInstalled)
                return Array.Empty<string>();
            HashSet<string> unsupported = Unsupported();
            return App.Settings.Prop.LinuxReShadeEffects
                .Where(name => IsSupported(name, unsupported))
                .Select(name => Path.GetFullPath(Path.Combine(ShaderDirectory, name)))
                .Where(path => path.StartsWith(ShaderDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(path))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        // Compiles every installed effect with the layer's compiler (in a
        // separate process, one child per effect) and records which cannot run.
        public static async Task<bool> EnsureCheckedAsync(CancellationToken cancellationToken = default)
        {
            if (!ShadersInstalled || CompatibilityChecked)
                return true;
            await CheckGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (CompatibilityChecked)
                    return true;
                using Stream? checker = typeof(LinuxReShade).Assembly.GetManifestResourceStream(CheckerResource);
                if (checker == null)
                {
                    App.Logger.WriteLine(LogIdent, "This build has no effect checker, every effect is listed");
                    CheckFailed = true;
                    return false;
                }
                IsChecking = true;
                Changed?.Invoke(null, EventArgs.Empty);
                Directory.CreateDirectory(OverlayDirectory);
                string checkerPath = Path.Combine(OverlayDirectory, "voidstrap-fxcheck");
                string temporary = checkerPath + ".tmp";
                using (FileStream output = File.Create(temporary))
                    await checker.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.Move(temporary, checkerPath, true);

                System.Diagnostics.ProcessStartInfo info = new(checkerPath)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                info.ArgumentList.Add(Root);
                info.ArgumentList.Add(UnsupportedFile);
                using System.Diagnostics.Process process = System.Diagnostics.Process.Start(info)
                    ?? throw new IOException("The effect checker did not start");
                Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
                Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(10));
                try
                {
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(true); } catch (InvalidOperationException) { }
                    throw;
                }
                string result = (await stdout.ConfigureAwait(false)).Trim();
                if (process.ExitCode != 0)
                    throw new IOException("The effect checker failed: " + (await stderr.ConfigureAwait(false)).Trim());
                App.Logger.WriteLine(LogIdent, "Checked the ReShade effects: " + result);
                CheckFailed = false;
                Voidstrap.Utility.LinuxEffectMapper.RefreshConfiguration();
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                App.Logger.WriteWarning(LogIdent, "The ReShade effects could not be checked: " + ex.Message);
                CheckFailed = true;
                return false;
            }
            finally
            {
                IsChecking = false;
                CheckGate.Release();
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }

        public static bool ShouldApply => App.Settings.Prop.LinuxReShadeEnabled && RuntimeSupported && !BlockedByRiShade;

        public static void SetEnabled(bool enabled)
        {
            if (enabled && !App.LinuxReShadeAvailable)
            {
                App.Logger.WriteLine(LogIdent, "ReShade is not available in this version, keeping it off");
                return;
            }
            App.Settings.Prop.LinuxReShadeEnabled = enabled;
            App.Settings.Save();
            if (enabled && !ShadersInstalled)
                _ = EnsureShadersAsync();
            Voidstrap.Utility.LinuxEffectMapper.RefreshConfiguration();
            Changed?.Invoke(null, EventArgs.Empty);
        }

        public static void SetEffect(string name, bool enabled)
        {
            List<string> effects = App.Settings.Prop.LinuxReShadeEffects;
            effects.RemoveAll(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
            if (enabled)
                effects.Add(name);
            App.Settings.SaveDeferred();
            Voidstrap.Utility.LinuxEffectMapper.RefreshConfiguration();
        }

        public static void SetDepth(bool enabled)
        {
            App.Settings.Prop.LinuxReShadeDepth = enabled;
            App.Settings.SaveDeferred();
            Voidstrap.Utility.LinuxEffectMapper.RefreshConfiguration();
        }

        public static string OverlayDirectory => Path.Combine(Voidstrap.Platform.Linux.LinuxEffectLayers.ConfigDirectory, "overlay");

        // Extracts the ReShade layer, its manifest and Sober's launch script.
        // Returns null when this build has no layer, so vkBasalt is used instead.
        public static string? InstallOverlay()
        {
            lock (OverlayGate)
            {
                if (_overlayChecked)
                    return _overlayDirectory;
                _overlayChecked = true;
                try
                {
                    using Stream? library = typeof(LinuxReShade).Assembly.GetManifestResourceStream(OverlayResource);
                    if (library == null)
                    {
                        App.Logger.WriteLine(LogIdent, "This build has no ReShade layer, using vkBasalt without the in game menu");
                        return null;
                    }
                    using MemoryStream buffer = new();
                    library.CopyTo(buffer);
                    byte[] bytes = buffer.ToArray();
                    string directory = OverlayDirectory;
                    Directory.CreateDirectory(directory);
                    string libraryPath = Path.Combine(directory, Voidstrap.Platform.Linux.LinuxEffectLayers.OverlayLibraryName);
                    if (!File.Exists(libraryPath) || !SHA256.HashData(File.ReadAllBytes(libraryPath)).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                    {
                        string temporary = libraryPath + ".tmp";
                        File.WriteAllBytes(temporary, bytes);
                        File.Move(temporary, libraryPath, true);
                    }
                    WriteIfChanged(Path.Combine(directory, Voidstrap.Platform.Linux.LinuxEffectLayers.OverlayManifestName), OverlayManifest);
                    string wrapper = Path.Combine(directory, Voidstrap.Platform.Linux.LinuxEffectLayers.OverlaySoberWrapperName);
                    WriteIfChanged(wrapper, OverlaySoberWrapper);
                    if (!OperatingSystem.IsWindows())
                        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    _overlayDirectory = directory;
                    return directory;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    App.Logger.WriteWarning(LogIdent, "The ReShade layer could not be extracted: " + ex.Message);
                    _overlayChecked = false;
                    return null;
                }
            }
        }

        public static void RepairShaders() => RepairShaders(ShaderDirectory);

        private static void RepairShaders(string shaderDirectory)
        {
            foreach (ShaderRepair repair in ShaderRepairs)
                RepairShader(shaderDirectory, repair);
        }

        private static void RepairShader(string shaderDirectory, ShaderRepair repair)
        {
            string path = Path.Combine(shaderDirectory, repair.Folder, repair.File);
            try
            {
                if (!File.Exists(path))
                    return;
                string source = File.ReadAllText(path);
                if (repair.Changes.All(change => source.Contains(change.Repaired, StringComparison.Ordinal)))
                    return;
                if (repair.Changes.Any(change => source.Split(change.Original).Length != 2))
                {
                    App.Logger.WriteLine(LogIdent, $"{repair.File} has changed, leaving it as it was downloaded");
                    return;
                }
                foreach ((string original, string repaired) in repair.Changes)
                    source = source.Replace(original, repaired, StringComparison.Ordinal);
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, source, new UTF8Encoding(false));
                File.Move(temporary, path, true);
                App.Logger.WriteLine(LogIdent, $"Repaired {repair.File}: {repair.Problem}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LogIdent, $"{repair.File} could not be changed: {ex.Message}");
            }
        }

        private static void WriteIfChanged(string path, string text)
        {
            if (!File.Exists(path) || File.ReadAllText(path) != text)
                File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private static void RestoreInterruptedUpdate()
        {
            if (!Directory.Exists(Root) && Directory.Exists(PreviousRoot))
                Directory.Move(PreviousRoot, Root);
        }

        public static async Task<bool> EnsureShadersAsync(bool force = false, CancellationToken cancellationToken = default)
        {
            if (ShadersInstalled && !force)
            {
                // A failed check only means every effect stays listed
                await EnsureCheckedAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            bool installed = await DownloadShadersAsync(force, cancellationToken).ConfigureAwait(false);
            if (installed)
                await EnsureCheckedAsync(cancellationToken).ConfigureAwait(false);
            return installed;
        }

        private static async Task<bool> DownloadShadersAsync(bool force, CancellationToken cancellationToken)
        {
            await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            string staging = Root + ".download";
            string archives = Root + ".archives";
            try
            {
                RestoreInterruptedUpdate();
                if (ShadersInstalled && !force)
                    return true;
                IsDownloading = true;
                LastError = null;
                Volatile.Write(ref _packagesDone, 0);
                PackagesTotal = 0;
                Changed?.Invoke(null, EventArgs.Empty);
                foreach (string directory in new[] { staging, archives })
                {
                    if (Directory.Exists(directory))
                        Directory.Delete(directory, true);
                    Directory.CreateDirectory(directory);
                }
                Directory.CreateDirectory(Path.Combine(staging, "Shaders"));
                Directory.CreateDirectory(Path.Combine(staging, "Textures"));

                List<EffectPackage> packages = ParsePackageList(await Http.GetStringAsync(PackageListUrl, cancellationToken).ConfigureAwait(false));
                if (packages.Count == 0)
                    throw new InvalidDataException("ReShade's effect package list is empty");
                PackagesTotal = packages.Count;
                Changed?.Invoke(null, EventArgs.Empty);

                // Download every package in parallel, then install them in reverse
                // list order so the standard effects (and their ReShade.fxh) win
                // when two packages ship the same file, like ReShade's installer.
                string?[] downloaded = new string?[packages.Count];
                using SemaphoreSlim parallel = new(4, 4);
                await Task.WhenAll(packages.Select(async (package, index) =>
                {
                    await parallel.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        string file = Path.Combine(archives, index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".zip");
                        using (Stream download = await Http.GetStreamAsync(package.DownloadUrl, cancellationToken).ConfigureAwait(false))
                        using (FileStream output = File.Create(file))
                            await download.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                        downloaded[index] = file;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        App.Logger.WriteWarning(LogIdent, "Skipped the ReShade package " + package.Name + ": " + ex.Message);
                    }
                    finally
                    {
                        parallel.Release();
                        Interlocked.Increment(ref _packagesDone);
                        Changed?.Invoke(null, EventArgs.Empty);
                    }
                })).ConfigureAwait(false);

                int installed = 0;
                for (int index = packages.Count - 1; index >= 0; index--)
                {
                    if (downloaded[index] is not string file)
                        continue;
                    try
                    {
                        using ZipArchive archive = ZipFile.OpenRead(file);
                        ExtractPackage(archive, packages[index], staging);
                        installed++;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        App.Logger.WriteWarning(LogIdent, "Could not install the ReShade package " + packages[index].Name + ": " + ex.Message);
                    }
                }
                if (!File.Exists(Path.Combine(staging, "Shaders", "ReShade.fxh")))
                    throw new InvalidDataException("The standard ReShade effects could not be downloaded");
                RepairShaders(Path.Combine(staging, "Shaders"));
                File.WriteAllText(Path.Combine(staging, PackMarkerName), PackVersion);
                KeepAddedFiles(Root, staging);
                ReplaceDirectory(staging, Root, PreviousRoot);
                App.Logger.WriteLine(LogIdent, "Installed " + installed + " of " + packages.Count + " ReShade packages, " + AvailableEffects().Count + " effects, to " + Root);
                Voidstrap.Utility.LinuxEffectMapper.RefreshConfiguration();
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LastError = ex.Message;
                App.Logger.WriteWarning(LogIdent, "The ReShade shaders could not be downloaded: " + ex.Message);
                return false;
            }
            finally
            {
                foreach (string directory in new[] { staging, archives })
                {
                    try
                    {
                        if (Directory.Exists(directory))
                            Directory.Delete(directory, true);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                IsDownloading = false;
                DownloadGate.Release();
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new() { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Voidstrap");
            return client;
        }

        private static void KeepAddedFiles(string installed, string staging)
        {
            foreach (string folder in new[] { "Shaders", "Textures" })
            {
                string source = Path.Combine(installed, folder);
                if (!Directory.Exists(source))
                    continue;
                foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(staging, folder, Path.GetRelativePath(source, file));
                    if (File.Exists(target))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target);
                }
            }
        }

        private static void ReplaceDirectory(string source, string target, string previous)
        {
            if (!Directory.Exists(target))
            {
                Directory.Move(source, target);
                return;
            }
            if (Directory.Exists(previous))
                Directory.Delete(previous, true);
            Directory.Move(target, previous);
            try
            {
                Directory.Move(source, target);
            }
            catch
            {
                Directory.Move(previous, target);
                throw;
            }
            try
            {
                Directory.Delete(previous, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LogIdent, "The previous ReShade shaders could not be removed: " + ex.Message);
            }
        }

        private sealed record EffectPackage(string Name, string DownloadUrl, string InstallPath, string TextureInstallPath, HashSet<string> DeniedEffects);

        private static List<EffectPackage> ParsePackageList(string text)
        {
            List<EffectPackage> packages = [];
            Dictionary<string, string>? section = null;
            void Flush()
            {
                if (section is null || !section.TryGetValue("DownloadUrl", out string? url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                    return;
                packages.Add(new EffectPackage(
                    section.GetValueOrDefault("PackageName") ?? url,
                    url,
                    RelativeInstallPath(section.GetValueOrDefault("InstallPath"), "Shaders"),
                    RelativeInstallPath(section.GetValueOrDefault("TextureInstallPath"), "Textures"),
                    new HashSet<string>((section.GetValueOrDefault("DenyEffectFiles") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase)));
            }
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    Flush();
                    section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }
                int equals = line.IndexOf('=');
                if (section is not null && equals > 0)
                    section[line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
            Flush();
            return packages;
        }

        // ".\reshade-shaders\Shaders\OtisFX" becomes "Shaders/OtisFX".
        private static string RelativeInstallPath(string? installPath, string fallback)
        {
            string[] parts = (installPath ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            int start = Array.FindIndex(parts, part => part.Equals("Shaders", StringComparison.OrdinalIgnoreCase) || part.Equals("Textures", StringComparison.OrdinalIgnoreCase));
            if (start < 0 || parts.Skip(start).Any(part => part is "." or ".."))
                return fallback;
            return string.Join('/', parts.Skip(start));
        }

        private static readonly string[] TextureExtensions = [".png", ".jpg", ".jpeg", ".dds", ".bmp", ".tga"];

        private static void ExtractPackage(ZipArchive archive, EffectPackage package, string staging)
        {
            List<(ZipArchiveEntry Entry, string[] Parts)> files = archive.Entries
                .Where(entry => !entry.FullName.EndsWith('/'))
                .Select(entry => (entry, entry.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)))
                .ToList();
            bool hasShaderFolder = files.Any(file => Array.FindIndex(file.Parts, IsShaders) is int i && i >= 0 && i < file.Parts.Length - 1);
            bool hasTextureFolder = files.Any(file => Array.FindIndex(file.Parts, IsTextures) is int i && i >= 0 && i < file.Parts.Length - 1);
            // Packages without a Shaders folder keep their effects next to the
            // shallowest folder that holds an .fx file.
            int effectDepth = files.Where(file => IsEffectSource(file.Parts[^1])).Select(file => file.Parts.Length - 1).DefaultIfEmpty(-1).Min();
            foreach ((ZipArchiveEntry entry, string[] parts) in files)
            {
                string name = parts[^1];
                string? relative = null;
                int shaders = Array.FindIndex(parts, IsShaders);
                int textures = Array.FindIndex(parts, IsTextures);
                if (hasShaderFolder && shaders >= 0 && shaders < parts.Length - 1)
                    relative = package.InstallPath + "/" + string.Join('/', parts.Skip(shaders + 1));
                else if (hasTextureFolder && textures >= 0 && textures < parts.Length - 1)
                    relative = package.TextureInstallPath + "/" + string.Join('/', parts.Skip(textures + 1));
                else if (!hasShaderFolder && IsEffectSource(name) && effectDepth >= 0 && parts.Length - 1 >= effectDepth)
                    relative = package.InstallPath + "/" + string.Join('/', parts.Skip(effectDepth));
                else if (!hasTextureFolder && TextureExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()))
                    relative = package.TextureInstallPath + "/" + name;
                if (relative is null)
                    continue;
                if (name.EndsWith(".fx", StringComparison.OrdinalIgnoreCase) && package.DeniedEffects.Contains(name))
                    continue;
                string target = Path.GetFullPath(Path.Combine(staging, relative));
                if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
            }
        }

        private static bool IsShaders(string part) => part.Equals("Shaders", StringComparison.OrdinalIgnoreCase);

        private static bool IsTextures(string part) => part.Equals("Textures", StringComparison.OrdinalIgnoreCase);

        private static bool IsEffectSource(string name) =>
            name.EndsWith(".fx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".fxh", StringComparison.OrdinalIgnoreCase);
    }
}
