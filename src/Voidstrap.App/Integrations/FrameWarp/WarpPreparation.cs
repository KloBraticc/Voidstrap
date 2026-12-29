using Voidstrap.Integrations.FrameGeneration;

namespace Voidstrap.Integrations.FrameWarp
{
    internal static class WarpPreparation
    {
        private static readonly (string Source, string Entry, string Profile)[] Shaders =
        [
            (WarpShaders.Motion, "CSSearch", "cs_5_0"),
            (WarpShaders.Motion, "CSFit", "cs_5_0"),
            (WarpShaders.Layers, "CSLayers", "cs_5_0"),
            (WarpShaders.Layers, "CSRows", "cs_5_0"),
            (WarpShaders.Layers, "PSMasks", "ps_5_0"),
            (WarpShaders.Layers, "PSBackdrop", "ps_5_0"),
            (WarpShaders.Layers, "PSShrink", "ps_5_0"),
            (WarpShaders.Motion, "CSAlign", "cs_5_0"),
            (WarpShaders.Layers, "CSDepth", "cs_5_0"),
            (WarpShaders.Motion, "CSSolve", "cs_5_0"),
            (WarpShaders.Motion, "CSPick", "cs_5_0"),
            (WarpShaders.Motion, "CSTensor", "cs_5_0"),
            (WarpShaders.Motion, "CSForesee", "cs_5_0"),
            (WarpShaders.Layers, "CSSpread", "cs_5_0"),
            (WarpShaders.Layers, "CSFrozen", "cs_5_0"),
            (WarpShaders.Layers, "VSMain", "vs_5_0"),
            (WarpShaders.Fill, "CSGather", "cs_5_0"),
            (WarpShaders.Fill, "CSUp", "cs_5_0"),
            (WarpShaders.Fill, "CSDown", "cs_5_0"),
            (WarpShaders.Fill, "PSFill", "ps_5_0"),
            (MotionShaders.Flow, "CSFlow", "cs_5_0"),
            (MotionShaders.Flow, "CSSmooth", "cs_5_0"),
            (MotionShaders.Flow, "CSFlowTop", "cs_5_0"),
            (MotionShaders.Flow, "CSLuma", "cs_5_0"),
            (MotionShaders.Flow, "CSDown", "cs_5_0"),
            (MotionShaders.Flow, "CSCourse", "cs_5_0"),
        ];
        private static readonly Lazy<Task> _task = new(static () => Task.Run(static () => MotionPreparation.Compile("Frame Warp", Shaders)));

        public static bool Finished => _task.Value.IsCompleted;

        public static void Start() => _ = _task.Value;
    }
}
