using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        public const string UnsupportedRuntimeMessage = "RiShade only runs in Sober and Mocktail. Switch the player runtime to one of them to use RiShade shaders.";
        private const string SoberLayerSourceVariable = "VOIDSTRAP_RISHADE_LAYER_SOURCE";
        private const string SoberWrapperName = "rishade-sober-launch.sh";
        private const string ShaderPackName = "shaders_vulkan_mobile.pack";

        // Sober is killed when a Vulkan layer comes from the home directory, so the
        // launch script copies it into the sandbox first.
        private const string SoberWrapper = """
            #!/bin/sh
            target=
            for parent in /usr/lib/*-linux-gnu/GL /usr/lib/extensions/vulkan; do
                candidate="$parent/VoidstrapRiShade"
                if mkdir -p "$candidate" 2>/dev/null && cp -f "$VOIDSTRAP_RISHADE_LAYER_SOURCE/libvoidstrap_rishade.so" "$VOIDSTRAP_RISHADE_LAYER_SOURCE/VkLayer_VOIDSTRAP_rishade.json" "$candidate/"; then
                    target="$candidate"
                    break
                fi
            done
            if [ -n "$target" ]; then
                export VK_ADD_LAYER_PATH="$target"
            else
                echo "Voidstrap: RiShade could not be copied into the sandbox, starting Sober without it" >&2
                unset VK_INSTANCE_LAYERS
            fi
            if [ "${VOIDSTRAP_MANGOHUD:-0}" = "1" ] && [ -x /usr/lib/extensions/vulkan/MangoHud/bin/mangohud ]; then
                exec /usr/lib/extensions/vulkan/MangoHud/bin/mangohud /app/bin/sober "$@"
            fi
            exec /app/bin/sober "$@"

            """;

        private const string LayerManifest = """
            {
                "file_format_version": "1.1.2",
                "layer": {
                    "name": "VK_LAYER_VOIDSTRAP_rishade",
                    "type": "GLOBAL",
                    "library_path": "./libvoidstrap_rishade.so",
                    "api_version": "1.4.0",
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

        public static (string Key, string Label)[] SkyOptions =>
        [
            ("", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Off),
            ("clear", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Clear),
            ("clouds", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Clouds),
            ("sunset", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Sunset),
            ("dusk", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Dusk),
            ("rain", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Rain),
            ("storm", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Storm),
            ("snow", Voidstrap.Resources.Strings.Ui_Appearance_Snow),
            ("aurora", Voidstrap.Resources.Strings.Ui_RiShade_Linux_Sky_Aurora),
        ];

        public static (string Label, string Setting)[] ShaderSliders =>
        [
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_Sharpen, nameof(Models.Persistable.AppSettings.RiShadeSharpen)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_Vibrance, nameof(Models.Persistable.AppSettings.RiShadeVibrance)),
            (Voidstrap.Resources.Strings.Ui_Mods_Contrast, nameof(Models.Persistable.AppSettings.RiShadeContrast)),
            (Voidstrap.Resources.Strings.Ui_Mods_Warmth, nameof(Models.Persistable.AppSettings.RiShadeWarmth)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_Vignette, nameof(Models.Persistable.AppSettings.RiShadeVignette)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_Bloom, nameof(Models.Persistable.AppSettings.RiShadeBloom)),
            (Voidstrap.Resources.Strings.Ui_Mods_MotionBlur, nameof(Models.Persistable.AppSettings.RiShadeMotionBlur)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_AmbientOcclusion, nameof(Models.Persistable.AppSettings.RiShadeAmbientOcclusion)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_Reflections, nameof(Models.Persistable.AppSettings.RiShadeReflections)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_GlobalIllumination, nameof(Models.Persistable.AppSettings.RiShadeGlobalIllumination)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_ToneMapping, nameof(Models.Persistable.AppSettings.RiShadeTonemapping)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_GodRays, nameof(Models.Persistable.AppSettings.RiShadeGodrays)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_ContactShadows, nameof(Models.Persistable.AppSettings.RiShadeContactShadows)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_DepthOfField, nameof(Models.Persistable.AppSettings.RiShadeDepthOfField)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_LensFlare, nameof(Models.Persistable.AppSettings.RiShadeLensFlare)),
            (Voidstrap.Resources.Strings.Ui_RiShade_Linux_Shader_Fog, nameof(Models.Persistable.AppSettings.RiShadeFog)),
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
                    $"reflecteverything={(s.RiShadeReflectEverything ? 1 : 0)}",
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

        public static bool RuntimeSupported =>
            Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime
                is Voidstrap.Utility.LinuxRuntimeChoice.Sober
                    or Voidstrap.Utility.LinuxRuntimeChoice.Mocktail;

        public static bool HasAnyActiveEffect()
        {
            return Voidstrap.Utility.Platform.UsesLinuxHost && App.Settings.Prop.RiShadeEnabled;
        }

        public static Dictionary<string, string>? BuildEnvironment(bool forMocktail, bool flatpak = true)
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
                [forMocktail ? "VK_ADD_LAYER_PATH" : SoberLayerSourceVariable] = layerDir,
                ["VK_INSTANCE_LAYERS"] = LayerName,
            };
            if (string.Equals(Environment.GetEnvironmentVariable("VOIDSTRAP_RISHADE_TRACE"), "1", StringComparison.Ordinal))
            {
                env["VOIDSTRAP_RISHADE_TRACE"] = "1";
                env["VOIDSTRAP_RISHADE_TRACE_FILE"] = Path.Combine(Path.GetDirectoryName(LiveConfigPath)!, "rishade-trace.log");
            }

            string spec = BuildShaderSpec();
            if (!string.IsNullOrWhiteSpace(spec))
                env["VOIDSTRAP_RISHADE_SHADERS"] = spec;

            string sky = (App.Settings.Prop.RiShadeSky ?? string.Empty).Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(sky))
                env["VOIDSTRAP_RISHADE_SKY"] = sky;

            if (App.Settings.Prop.RiShadeReflectEverything)
                env["VOIDSTRAP_RISHADE_REFLECT_EVERYTHING"] = "1";

            string? shaderPack = forMocktail ? FindShaderPack(flatpak) : ExtractSoberShaderPack();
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
            HashSet<string> filesystems = new(StringComparer.Ordinal);

            void AddFilesystem(string? path, string mode)
            {
                if (string.IsNullOrWhiteSpace(path))
                    return;
                string arg = "--filesystem=" + path + ":" + mode;
                if (filesystems.Add(arg))
                    args.Add(arg);
            }

            if (env.TryGetValue("VOIDSTRAP_RISHADE_LIVE_CONFIG", out string? liveConfig) && !string.IsNullOrWhiteSpace(liveConfig))
                AddFilesystem(Path.GetDirectoryName(liveConfig), "create");
            if (env.TryGetValue("VOIDSTRAP_RISHADE_TRACE_FILE", out string? traceFile) && !string.IsNullOrWhiteSpace(traceFile))
                AddFilesystem(Path.GetDirectoryName(traceFile), "create");
            if (env.TryGetValue("VK_ADD_LAYER_PATH", out string? layerDir) && !string.IsNullOrWhiteSpace(layerDir))
                AddFilesystem(layerDir, "ro");
            if (env.TryGetValue(SoberLayerSourceVariable, out string? soberLayerDir) && !string.IsNullOrWhiteSpace(soberLayerDir))
            {
                AddFilesystem(soberLayerDir, "ro");
                args.Add("--command=" + Path.Combine(soberLayerDir, SoberWrapperName));
            }
            if (env.TryGetValue("VOIDSTRAP_RISHADE_SHADER_PACK", out string? pack) && !string.IsNullOrWhiteSpace(pack))
            {
                foreach (string onePack in pack.Split(':', StringSplitOptions.RemoveEmptyEntries))
                {
                    AddFilesystem(Path.GetDirectoryName(onePack), "ro");
                }
            }
            foreach (KeyValuePair<string, string> pair in env)
                args.Add("--env=" + pair.Key + "=" + pair.Value);
            return args;
        }

        private static string? FindShaderPack(bool flatpak)
        {
            // Use the pack from the payload Mocktail is running (current.json),
            // in the Flatpak or native data folder, instead of every pack left
            // behind by older Roblox versions.
            try
            {
                foreach (bool useFlatpak in new[] { flatpak, !flatpak })
                {
                    string? assets = Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ResolveActivePayloadAssetsDirectory(useFlatpak);
                    if (string.IsNullOrWhiteSpace(assets))
                        continue;
                    string pack = Path.Combine(assets, "shaders", ShaderPackName);
                    if (File.Exists(pack))
                        return pack;
                }
                App.Logger.WriteLine("LinuxRiShadeShaders", "Mocktail's Vulkan shader pack was not found, RiShade cannot tell Roblox's shaders apart");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                App.Logger.WriteLine("LinuxRiShadeShaders", "Could not find Mocktail's Vulkan shader pack: " + ex.Message);
            }
            return null;
        }

        // Sober keeps Roblox's shaders inside the package, so they are copied out once per Roblox version.
        private static string? ExtractSoberShaderPack()
        {
            try
            {
                string? packageFile = Voidstrap.Platform.Linux.SoberApkAssetIndexProvider.CreateDefault().FindPackageFile(default).Value;
                if (packageFile is null)
                {
                    App.Logger.WriteLine("LinuxRiShadeShaders", "Sober has no Roblox package yet, RiShade cannot tell Roblox's shaders apart");
                    return null;
                }
                FileInfo package = new(packageFile);
                string root = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "voidstrap", "elixir", "sober-shaders");
                string directory = Path.Combine(root, package.Length.ToString("x") + "-" + package.LastWriteTimeUtc.Ticks.ToString("x"));
                string pack = Path.Combine(directory, ShaderPackName);
                if (File.Exists(pack))
                    return pack;
                using System.IO.Compression.ZipArchive archive = System.IO.Compression.ZipFile.OpenRead(package.FullName);
                System.IO.Compression.ZipArchiveEntry? entry = archive.GetEntry("assets/shaders/" + ShaderPackName);
                if (entry is null)
                {
                    App.Logger.WriteLine("LinuxRiShadeShaders", "Roblox's package has no Vulkan shader pack, RiShade cannot tell Roblox's shaders apart");
                    return null;
                }
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
                Directory.CreateDirectory(directory);
                string temporary = pack + ".tmp";
                using (Stream source = entry.Open())
                using (FileStream target = File.Create(temporary))
                    source.CopyTo(target);
                File.Move(temporary, pack, true);
                return pack;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                App.Logger.WriteLine("LinuxRiShadeShaders", "Could not read Roblox's Vulkan shader pack: " + ex.Message);
                return null;
            }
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
                if (!File.Exists(manifestPath) || File.ReadAllText(manifestPath) != LayerManifest)
                    File.WriteAllText(manifestPath, LayerManifest, new UTF8Encoding(false));
                string wrapperPath = Path.Combine(dir, SoberWrapperName);
                if (!File.Exists(wrapperPath) || File.ReadAllText(wrapperPath) != SoberWrapper)
                    File.WriteAllText(wrapperPath, SoberWrapper, new UTF8Encoding(false));
                File.SetUnixFileMode(wrapperPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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
