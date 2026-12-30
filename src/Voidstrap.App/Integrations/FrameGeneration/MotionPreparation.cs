using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal static class MotionPreparation
    {
        private static readonly int Workers = Math.Max(1, Environment.ProcessorCount / 4);
        private static readonly (string Source, string Entry, string Profile)[] Shaders =
        [
            (MotionShaders.Flow, "CSFlow", "cs_5_0"),
            (MotionShaders.Interpolation, "CSSelect", "cs_5_0"),
            (MotionShaders.Flow, "CSSmooth", "cs_5_0"),
            (MotionShaders.Flow, "CSFlowTop", "cs_5_0"),
            (MotionShaders.Flow, "CSLuma", "cs_5_0"),
            (MotionShaders.Flow, "CSDown", "cs_5_0"),
            (MotionShaders.Flow, "CSCourse", "cs_5_0"),
            (MotionShaders.Interpolation, "CSProject", "cs_5_0"),
            (MotionShaders.Interpolation, "CSVote", "cs_5_0"),
            (MotionShaders.Interpolation, "CSPlan", "cs_5_0"),
            (MotionShaders.Interpolation, "CSHold", "cs_5_0"),
            (MotionShaders.Interpolation, "CSScene", "cs_5_0"),
            (MotionShaders.Interpolation, "PSInterpolate", "ps_5_0"),
            (MotionShaders.Interpolation, "PSMerge", "ps_5_0"),
            (MotionShaders.Interpolation, "VSMain", "vs_5_0"),
        ];
        private static readonly Lazy<Task> _task = new(() => Task.Run(() => Compile("Motion", Shaders)));

        public static bool Finished => _task.Value.IsCompleted;

        public static void Start() => _ = _task.Value;

        public static void Compile(string name, (string Source, string Entry, string Profile)[] shaders)
        {
            const string LOG_IDENT = "MotionPreparation::Compile";
            long started = Stopwatch.GetTimestamp();
            try
            {
                Parallel.ForEach(
                    shaders,
                    new ParallelOptions { MaxDegreeOfParallelism = Workers },
                    shader => OverlayShaderCompiler.Compile(shader.Source, shader.Entry, shader.Profile)
                );
                App.Logger.WriteLine(LOG_IDENT, $"{name} shaders are ready after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0}ms");
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }
    }
}
