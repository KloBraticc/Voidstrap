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
    // ReShade for Sober and Mocktail. Effects run through Voidstrap's ReShade
    // Vulkan layer (native/reshade_overlay), which hooks Roblox's render passes,
    // captures the depth buffer next to the swapchain images and draws the
    // in-game ReShade menu, so depth aware effects work without changing any
    // Roblox shader. Builds without the layer fall back to vkBasalt.
    internal static class LinuxReShade
    {
        private const string LogIdent = "LinuxReShade";
        private const string PackBaseUrl = "https://github.com/crosire/reshade-shaders/archive/refs/heads/";
        private static readonly string[] PackBranches = ["slim", "legacy"];
        private const string OverlayResource = "Voidstrap.Resources.Linux.libvoidstrap_reshade.so";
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
            target=/usr/lib/extensions/vulkan/VoidstrapReShade
            if ! { mkdir -p "$target" && cp -f "$VOIDSTRAP_RESHADE_LAYER_SOURCE/libvoidstrap_reshade.so" "$VOIDSTRAP_RESHADE_LAYER_SOURCE/voidstrap_reshade.json" "$target/"; }; then
                echo "Voidstrap: ReShade could not be copied to $target, starting Sober without it" >&2
                unset VK_LOADER_LAYERS_ENABLE
            fi
            if [ "${VOIDSTRAP_MANGOHUD:-0}" = "1" ] && [ -x /usr/lib/extensions/vulkan/MangoHud/bin/mangohud ]; then
                exec /usr/lib/extensions/vulkan/MangoHud/bin/mangohud /app/bin/sober "$@"
            fi
            exec /app/bin/sober "$@"

            """;

        public static event EventHandler? Changed;

        public static string Root => Path.Combine(Voidstrap.Platform.Linux.LinuxEffectLayers.ConfigDirectory, "reshade");

        public static string ShaderDirectory => Path.Combine(Root, "Shaders");

        public static string TextureDirectory => Path.Combine(Root, "Textures");

        public static bool ShadersInstalled => File.Exists(Path.Combine(ShaderDirectory, "ReShade.fxh"));

        public static bool IsDownloading { get; private set; }

        public static string? LastError { get; private set; }

        public static bool RuntimeSupported =>
            Voidstrap.Utility.Platform.UsesLinuxHost
            && Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime is Voidstrap.Utility.LinuxRuntimeChoice.Sober or Voidstrap.Utility.LinuxRuntimeChoice.Mocktail;

        public static bool BlockedByRiShade =>
            App.Settings.Prop.RiShadeEnabled
            && Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime == Voidstrap.Utility.LinuxRuntimeChoice.Mocktail;

        public static IReadOnlyList<string> AvailableEffects()
        {
            try
            {
                if (!Directory.Exists(ShaderDirectory))
                    return Array.Empty<string>();
                return Directory
                    .EnumerateFiles(ShaderDirectory, "*.fx", SearchOption.AllDirectories)
                    .Select(path => Path.GetRelativePath(ShaderDirectory, path))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        public static IReadOnlyList<string> EnabledEffectPaths()
        {
            if (!ShadersInstalled)
                return Array.Empty<string>();
            return App.Settings.Prop.LinuxReShadeEffects
                .Select(name => Path.GetFullPath(Path.Combine(ShaderDirectory, name)))
                .Where(path => path.StartsWith(ShaderDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(path))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        public static bool ShouldApply => App.Settings.Prop.LinuxReShadeEnabled && RuntimeSupported && !BlockedByRiShade;

        public static void SetEnabled(bool enabled)
        {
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
                        App.Logger.WriteLine(LogIdent, "This build has no ReShade layer, using vkBasalt without the in-game menu");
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
                    App.Logger.WriteLine(LogIdent, "The ReShade layer could not be extracted: " + ex.Message);
                    _overlayChecked = false;
                    return null;
                }
            }
        }

        private static void WriteIfChanged(string path, string text)
        {
            if (!File.Exists(path) || File.ReadAllText(path) != text)
                File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        public static async Task<bool> EnsureShadersAsync(bool force = false, CancellationToken cancellationToken = default)
        {
            if (ShadersInstalled && !force)
                return true;
            await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            string staging = Root + ".download";
            try
            {
                if (ShadersInstalled && !force)
                    return true;
                IsDownloading = true;
                LastError = null;
                Changed?.Invoke(null, EventArgs.Empty);
                if (Directory.Exists(staging))
                    Directory.Delete(staging, true);
                Directory.CreateDirectory(Path.Combine(staging, "Shaders"));
                Directory.CreateDirectory(Path.Combine(staging, "Textures"));
                using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Voidstrap");
                foreach (string branch in PackBranches.Reverse())
                {
                    using Stream download = await http.GetStreamAsync(PackBaseUrl + branch + ".zip", cancellationToken).ConfigureAwait(false);
                    using MemoryStream buffer = new();
                    await download.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
                    buffer.Position = 0;
                    using ZipArchive archive = new(buffer, ZipArchiveMode.Read);
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        int slash = entry.FullName.IndexOf('/');
                        if (slash < 0 || entry.FullName.EndsWith('/'))
                            continue;
                        string relative = entry.FullName[(slash + 1)..];
                        if (!relative.StartsWith("Shaders/", StringComparison.Ordinal) && !relative.StartsWith("Textures/", StringComparison.Ordinal))
                            continue;
                        string target = Path.GetFullPath(Path.Combine(staging, relative));
                        if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                            continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        entry.ExtractToFile(target, true);
                    }
                }
                if (!File.Exists(Path.Combine(staging, "Shaders", "ReShade.fxh")))
                    throw new InvalidDataException("The ReShade shader pack has no ReShade.fxh");
                if (Directory.Exists(Root))
                    Directory.Delete(Root, true);
                Directory.Move(staging, Root);
                App.Logger.WriteLine(LogIdent, "Installed " + AvailableEffects().Count + " ReShade effects to " + Root);
                Voidstrap.Utility.LinuxEffectMapper.RefreshConfiguration();
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LastError = ex.Message;
                App.Logger.WriteLine(LogIdent, "The ReShade shaders could not be downloaded: " + ex.Message);
                try
                {
                    if (Directory.Exists(staging))
                        Directory.Delete(staging, true);
                }
                catch (IOException) { }
                return false;
            }
            finally
            {
                IsDownloading = false;
                DownloadGate.Release();
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }
    }
}
