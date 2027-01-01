using Voidstrap.Integrations.FrameGeneration;

namespace Voidstrap.Integrations.AntiAliasing
{
    internal static class AntiAliasingPreparation
    {
        internal static readonly string[][] Passes =
        [
            [],
            ["PSFxaa"],
            ["PSFxaaUltra"],
            ["PSSmaaEdge", "PSSmaaWeights", "PSSmaaBlend"],
            ["PSSmaaEdge", "PSSmaaWeightsUltra", "PSSmaaBlend"],
            ["PSDlaaMask", "PSDlaa"],
            ["PSNfaa"],
            ["PSPass", "PSTsaa", "PSTsaaSharpen"],
        ];
        private static readonly Lazy<Task>[] _tasks = [.. Passes.Select(passes => new Lazy<Task>(() => Task.Run(() => Compile(passes))))];

        public static bool Finished(int method) => _tasks[method].Value.IsCompleted;

        public static void Start(int method) => _ = _tasks[method].Value;

        private static void Compile(string[] passes) =>
            MotionPreparation.Compile(
                "Anti aliasing",
                [(AntiAliasingShaders.Source, "VSMain", "vs_5_0"), .. passes.Select(pass => (AntiAliasingShaders.Source, pass, "ps_5_0"))]
            );
    }
}
