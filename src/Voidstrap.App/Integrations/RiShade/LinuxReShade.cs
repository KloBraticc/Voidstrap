using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Voidstrap.Integrations.RiShade
{
    // ReShade for Sober and Mocktail. Effects run through the vkBasalt Vulkan
    // layer, which hooks Roblox's render passes and captures the depth buffer
    // next to the swapchain images, so depth aware ReShade effects work without
    // changing any Roblox shader.
    internal static class LinuxReShade
    {
        private const string LogIdent = "LinuxReShade";
        private const string PackBaseUrl = "https://github.com/crosire/reshade-shaders/archive/refs/heads/";
        private static readonly string[] PackBranches = ["slim", "legacy"];
        private static readonly SemaphoreSlim DownloadGate = new(1, 1);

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
