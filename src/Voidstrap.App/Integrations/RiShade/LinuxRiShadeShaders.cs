using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Voidstrap.Integrations.RiShade
{
    internal static class LinuxRiShadeShaders
    {
        public const string LayerName = "VK_LAYER_VOIDSTRAP_rishade";
        private const string LayerLibraryResource = "Voidstrap.Resources.Linux.libvoidstrap_rishade.so";
        private const string LayerLibraryName = "libvoidstrap_rishade.so";
        private const string LayerManifestName = "VkLayer_VOIDSTRAP_rishade.json";

        private const string LayerManifest = """
            {
                "file_format_version": "1.1.2",
                "layer": {
                    "name": "VK_LAYER_VOIDSTRAP_rishade",
                    "type": "GLOBAL",
                    "library_path": "./libvoidstrap_rishade.so",
                    "api_version": "1.3.0",
                    "implementation_version": "1",
                    "description": "Voidstrap RiShade Vulkan shader and sky layer",
                    "functions": {
                        "vkNegotiateLoaderLayerInterfaceVersion": "voidstrap_rishade_NegotiateLoaderLayerInterfaceVersion",
                        "vkGetInstanceProcAddr": "voidstrap_rishade_GetInstanceProcAddr",
                        "vkGetDeviceProcAddr": "voidstrap_rishade_GetDeviceProcAddr"
                    }
                }
            }

            """;

        public static readonly (string Key, string Label)[] SkyOptions =
        [
            ("", "Off"),
            ("clear", "Clear"),
            ("clouds", "Clouds"),
            ("sunset", "Sunset"),
            ("dusk", "Dusk"),
            ("rain", "Rain"),
            ("storm", "Storm"),
            ("snow", "Snow"),
            ("aurora", "Aurora"),
        ];

        public static string LiveConfigPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "voidstrap", "runtime", "rishade-live.ini");

        public static void WriteLiveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LiveConfigPath)!);
                Models.Persistable.AppSettings s = App.Settings.Prop;
                string content = string.Join("\n", new[]
                {
                    $"sky={s.RiShadeSky ?? string.Empty}",
                    $"sharpen={s.RiShadeSharpen}", $"vibrance={s.RiShadeVibrance}", $"contrast={s.RiShadeContrast}",
                    $"warmth={s.RiShadeWarmth}", $"vignette={s.RiShadeVignette}", $"bloom={s.RiShadeBloom}",
                    $"motionblur={s.RiShadeMotionBlur}", $"ambientocclusion={s.RiShadeAmbientOcclusion}",
                    $"reflections={s.RiShadeReflections}", $"globalillumination={s.RiShadeGlobalIllumination}",
                    $"tonemapping={s.RiShadeTonemapping}", $"godrays={s.RiShadeGodrays}",
                    $"contactshadows={s.RiShadeContactShadows}", $"depthoffield={s.RiShadeDepthOfField}",
                    $"lensflare={s.RiShadeLensFlare}", $"fog={s.RiShadeFog}",
                }) + "\n";
                string temp = LiveConfigPath + ".tmp";
                File.WriteAllText(temp, content);
                File.Move(temp, LiveConfigPath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteLine("LinuxRiShadeShaders", "Could not write live RiShade settings: " + ex.Message);
            }
        }

        public static string BuildShaderSpec()
        {
            var s = App.Settings.Prop;
            (string Key, int Value)[] entries =
            [
                ("sharpen", s.RiShadeSharpen),
                ("vibrance", s.RiShadeVibrance),
                ("contrast", s.RiShadeContrast),
                ("warmth", s.RiShadeWarmth),
                ("vignette", s.RiShadeVignette),
                ("bloom", s.RiShadeBloom),
                ("motionblur", s.RiShadeMotionBlur),
                ("ambientocclusion", s.RiShadeAmbientOcclusion),
                ("reflections", s.RiShadeReflections),
                ("globalillumination", s.RiShadeGlobalIllumination),
                ("tonemapping", s.RiShadeTonemapping),
                ("godrays", s.RiShadeGodrays),
                ("contactshadows", s.RiShadeContactShadows),
                ("depthoffield", s.RiShadeDepthOfField),
                ("lensflare", s.RiShadeLensFlare),
                ("fog", s.RiShadeFog),
            ];

            List<string> parts = [];
            foreach ((string key, int rawValue) in entries)
            {
                int value = Math.Clamp(rawValue, 0, 100);
                if (value > 0)
                    parts.Add(key + "=" + value.ToString(CultureInfo.InvariantCulture));
            }
            return string.Join(",", parts);
        }

        public static bool HasAnyActiveEffect()
        {
            return Voidstrap.Utility.Platform.UsesLinuxHost && App.Settings.Prop.RiShadeEnabled;
        }

        public static Dictionary<string, string>? BuildEnvironment(bool forMocktail)
        {
            if (!HasAnyActiveEffect())
                return null;

            WriteLiveSettings();

            string? layerDir = InstallLayer();
            if (string.IsNullOrWhiteSpace(layerDir))
                return null;

            Dictionary<string, string> env = new(StringComparer.Ordinal)
            {
                ["VK_LOADER_LAYERS_DISABLE"] = AddVulkanLayerDisableFilter(
                    Environment.GetEnvironmentVariable("VK_LOADER_LAYERS_DISABLE"),
                    "VK_LAYER_VKBASALT_post_processing"
                ),
                ["ENABLE_VKBASALT"] = "0",
                ["DISABLE_VKBASALT"] = "1",
                ["VOIDSTRAP_RISHADE_LIVE_CONFIG"] = LiveConfigPath,
            };
            if (forMocktail)
            {
                env["VK_ADD_LAYER_PATH"] = layerDir;
                env["VK_INSTANCE_LAYERS"] = LayerName;
            }
            else
            {
                env["VK_LAYER_PATH"] = PrependSearchPath(layerDir, Environment.GetEnvironmentVariable("VK_LAYER_PATH"));
                // Sober's Android Vulkan startup crashes when layers are forced
                // through VK_INSTANCE_LAYERS. Use the loader's supported enable
                // variable instead, as Vinegar does for Sober's Vulkan layer.
                env["VK_LOADER_LAYERS_ENABLE"] = LayerName;
            }

            string spec = BuildShaderSpec();
            if (!string.IsNullOrWhiteSpace(spec))
                env["VOIDSTRAP_RISHADE_SHADERS"] = spec;

            string sky = (App.Settings.Prop.RiShadeSky ?? string.Empty).Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(sky))
                env["VOIDSTRAP_RISHADE_SKY"] = sky;

            if (App.Settings.Prop.RiShadeReflectEverything)
                env["VOIDSTRAP_RISHADE_REFLECT_EVERYTHING"] = "1";

            string? shaderPack = FindShaderPack(forMocktail);
            if (!string.IsNullOrWhiteSpace(shaderPack))
                env["VOIDSTRAP_RISHADE_SHADER_PACK"] = shaderPack;

            return env;
        }

        private static string AddVulkanLayerDisableFilter(string? filters, string layer)
        {
            if (string.IsNullOrWhiteSpace(filters))
                return layer;
            string[] entries = filters.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (entries.Contains(layer, StringComparer.Ordinal))
                return filters;
            return filters + "," + layer;
        }

        public static IReadOnlyList<string> BuildFlatpakArguments(IReadOnlyDictionary<string, string> env)
        {
            List<string> args = [];
            if (env.TryGetValue("VOIDSTRAP_RISHADE_LIVE_CONFIG", out string? liveConfig) && !string.IsNullOrWhiteSpace(liveConfig))
                args.Add("--filesystem=" + Path.GetDirectoryName(liveConfig) + ":ro");
            if (env.TryGetValue("VK_ADD_LAYER_PATH", out string? layerDir) && !string.IsNullOrWhiteSpace(layerDir))
                args.Add("--filesystem=" + layerDir + ":ro");
            else if (env.TryGetValue("VK_LAYER_PATH", out string? layerPaths) && !string.IsNullOrWhiteSpace(layerPaths))
            {
                string? layerDirectory = layerPaths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(layerDirectory))
                    args.Add("--filesystem=" + layerDirectory + ":ro");
            }
            if (env.TryGetValue("VOIDSTRAP_RISHADE_SHADER_PACK", out string? pack) && !string.IsNullOrWhiteSpace(pack))
            {
                foreach (string onePack in pack.Split(':', StringSplitOptions.RemoveEmptyEntries))
                {
                    string? packDir = Path.GetDirectoryName(onePack);
                    if (!string.IsNullOrWhiteSpace(packDir))
                        args.Add("--filesystem=" + packDir + ":ro");
                }
            }
            foreach (KeyValuePair<string, string> pair in env)
                args.Add("--env=" + pair.Key + "=" + pair.Value);
            return args;
        }

        private static string? FindShaderPack(bool forMocktail)
        {
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string root = forMocktail
                    ? Path.Combine(home, ".var", "app", "space.bigrat.mocktail", "data", "mocktail", "payloads")
                    : Path.Combine(home, ".var", "app", "org.vinegarhq.Sober", "data", "sober");
                if (!Directory.Exists(root))
                    return null;
                List<string> packs = Directory
                    .EnumerateFiles(root, "shaders_vulkan_mobile.pack", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToList();
                if (packs.Count > 0)
                    return string.Join(Path.PathSeparator, packs);
                return forMocktail ? null : ExtractSoberShaderPack(root);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string PrependSearchPath(string first, string? existing)
        {
            if (string.IsNullOrWhiteSpace(existing))
                return first;
            return string.Join(
                Path.PathSeparator,
                new[] { first }.Concat(existing.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Distinct(StringComparer.Ordinal)
            );
        }

        private static string? ExtractSoberShaderPack(string root)
        {
            try
            {
                string packages = Path.Combine(root, "packages");
                if (!Directory.Exists(packages))
                    return null;
                foreach (string apk in Directory.EnumerateFiles(packages, "base.apk", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    FileInfo apkInfo = new(apk);
                    using FileStream package = new(apk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using ZipArchive archive = new(package, ZipArchiveMode.Read);
                    ZipArchiveEntry? entry = archive.GetEntry("assets/shaders/shaders_vulkan_mobile.pack");
                    if (entry is null || entry.Length <= 0)
                        continue;
                    string stamp = apkInfo.LastWriteTimeUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
                        + "-" + entry.Length.ToString(CultureInfo.InvariantCulture);
                    string directory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "voidstrap", "runtime", "shaderpacks", "sober", stamp);
                    Directory.CreateDirectory(directory);
                    string output = Path.Combine(directory, "shaders_vulkan_mobile.pack");
                    if (!File.Exists(output) || new FileInfo(output).Length != entry.Length)
                    {
                        string temporary = output + ".tmp";
                        using (Stream source = entry.Open())
                        using (FileStream destination = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                            source.CopyTo(destination);
                        File.Move(temporary, output, true);
                    }
                    App.Logger.WriteLine("LinuxRiShadeShaders", "Extracted Sober's Vulkan shader pack for RiShade");
                    return output;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteLine("LinuxRiShadeShaders", "Could not extract Sober's Vulkan shader pack: " + ex.Message);
            }
            return null;
        }

        private static string? InstallLayer()
        {
            try
            {
                using Stream? library = typeof(LinuxRiShadeShaders).Assembly.GetManifestResourceStream(LayerLibraryResource);
                if (library == null)
                {
                    App.Logger.WriteLine("LinuxRiShadeShaders", "This build has no RiShade Vulkan layer");
                    return null;
                }
                using MemoryStream buffer = new();
                library.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                string stamp = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..16];
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "voidstrap",
                    "elixir",
                    "layer",
                    stamp
                );
                Directory.CreateDirectory(dir);
                string libPath = Path.Combine(dir, LayerLibraryName);
                if (!File.Exists(libPath) || new FileInfo(libPath).Length != bytes.Length)
                    File.WriteAllBytes(libPath, bytes);
                string manifestPath = Path.Combine(dir, LayerManifestName);
                if (!File.Exists(manifestPath))
                    File.WriteAllText(manifestPath, LayerManifest, Encoding.UTF8);
                return dir;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("LinuxRiShadeShaders", "Failed to extract RiShade Vulkan layer: " + ex.Message);
                return null;
            }
        }
    }
}
