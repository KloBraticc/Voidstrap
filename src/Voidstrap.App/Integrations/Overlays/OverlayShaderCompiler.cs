using System.Collections.Concurrent;
using System.Security.Cryptography;
using Vortice.D3DCompiler;
using Vortice.Direct3D;

namespace Voidstrap.Integrations.Overlays
{
    internal static class OverlayShaderCompiler
    {
        private static readonly ConcurrentDictionary<(string Source, string Entry, string Profile), byte[]> _compiled = new();

        private static string Folder => Path.Combine(Paths.Cache, "Shaders");

        public static byte[] Compile(string source, string entry, string profile) =>
            _compiled.GetOrAdd((source, entry, profile), static key => Load(key.Source, key.Entry, key.Profile));

        private static byte[] Load(string source, string entry, string profile)
        {
            const string LOG_IDENT = "OverlayShaderCompiler::Load";
            byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes($"{profile}\n{entry}\n{source}"));
            string path = Path.Combine(Folder, Convert.ToHexString(key) + ".bin");
            try
            {
                if (File.Exists(path) && TryUnpack(File.ReadAllBytes(path), out byte[] saved))
                    return saved;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Could not read the stored shader {entry}: {ex.Message}");
            }
            byte[] code = Build(source, entry, profile);
            string temporary = $"{path}.{Guid.NewGuid():N}";
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(temporary, [.. SHA256.HashData(code), .. code]);
                File.Move(temporary, path, true);
            }
            catch (Exception ex)
            {
                if (!File.Exists(path))
                    App.Logger.WriteWarning(LOG_IDENT, $"Could not store the shader {entry}: {ex.Message}");
                RemoveTemporary(temporary);
            }
            return code;
        }

        private static void RemoveTemporary(string path)
        {
            const string LOG_IDENT = "OverlayShaderCompiler::RemoveTemporary";
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Could not remove {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        private static bool TryUnpack(byte[] file, out byte[] code)
        {
            code = file.Length > SHA256.HashSizeInBytes ? file[SHA256.HashSizeInBytes..] : [];
            return code.Length > 0 && SHA256.HashData(code).AsSpan().SequenceEqual(file.AsSpan(0, SHA256.HashSizeInBytes));
        }

        private static byte[] Build(string source, string entry, string profile)
        {
            Compiler.Compile(source, null!, null!, entry, entry, profile, ShaderFlags.OptimizationLevel3, out Blob? code, out Blob? errors);
            using (code)
            using (errors)
                return code?.AsBytes().ToArray() ?? throw new InvalidOperationException($"Shader {entry} failed to compile: {errors?.AsString()}");
        }
    }
}
