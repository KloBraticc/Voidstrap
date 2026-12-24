using System.Collections.Concurrent;
using Vortice.D3DCompiler;
using Vortice.Direct3D;

namespace Voidstrap.Integrations.Overlays
{
    internal static class OverlayShaderCompiler
    {
        private static readonly ConcurrentDictionary<(string Source, string Entry), byte[]> _compiled = new();

        public static byte[] Compile(string source, string entry, string profile) =>
            _compiled.GetOrAdd((source, entry), static (key, profile) => Build(key.Source, key.Entry, profile), profile);

        private static byte[] Build(string source, string entry, string profile)
        {
            Compiler.Compile(source, null!, null!, entry, entry, profile, ShaderFlags.OptimizationLevel3, out Blob? code, out Blob? errors);
            using (code)
            using (errors)
                return code?.AsBytes().ToArray() ?? throw new InvalidOperationException($"Shader {entry} failed to compile: {errors?.AsString()}");
        }
    }
}
