using Voidstrap.Integrations.FrameGeneration;

namespace Voidstrap.Integrations.FrameWarp
{
    internal static class WarpPreparation
    {
        private static readonly (string Source, string Entry, string Profile)[] Shaders =
        [
            (WarpShaders.Motion, "CSTensor", "cs_5_0"),
            (WarpShaders.Motion, "CSForesee", "cs_5_0"),
            (WarpShaders.Motion, "CSSearch", "cs_5_0"),
            (WarpShaders.Motion, "CSFit", "cs_5_0"),
            (WarpShaders.Motion, "CSPick", "cs_5_0"),
            (WarpShaders.Motion, "CSCompare", "cs_5_0"),
            (WarpShaders.Motion, "CSWeigh", "cs_5_0"),
            (WarpShaders.Motion, "CSAlign", "cs_5_0"),
            (WarpShaders.Motion, "CSSolve", "cs_5_0"),
            (DepthShaders.Source, "CSDepth", "cs_5_0"),
            (DepthShaders.Source, "CSPlane", "cs_5_0"),
            (DepthShaders.Source, "CSSpread", "cs_5_0"),
            (WarpShaders.Layers, "CSRange", "cs_5_0"),
            (WarpShaders.Layers, "CSExpect", "cs_5_0"),
            (WarpShaders.Layers, "CSJudge", "cs_5_0"),
            (WarpShaders.Layers, "CSHalve", "cs_5_0"),
            (WarpShaders.Layers, "CSVote", "cs_5_0"),
            (WarpShaders.Layers, "CSCoarse", "cs_5_0"),
            (WarpShaders.Layers, "CSZone", "cs_5_0"),
            (WarpShaders.Layers, "CSGrow", "cs_5_0"),
            (WarpShaders.Layers, "CSCount", "cs_5_0"),
            (WarpShaders.Layers, "CSLearn", "cs_5_0"),
            (WarpShaders.Layers, "CSPalette", "cs_5_0"),
            (WarpShaders.Layers, "CSBelief", "cs_5_0"),
            (WarpShaders.Layers, "CSMatte", "cs_5_0"),
            (WarpShaders.Layers, "CSPlate", "cs_5_0"),
            (WarpShaders.Layers, "CSAround", "cs_5_0"),
            (WarpShaders.Layers, "CSCalm", "cs_5_0"),
            (WarpShaders.Layers, "CSFrozen", "cs_5_0"),
            (WarpShaders.Layers, "VSMain", "vs_5_0"),
            (WarpShaders.Layers, "PSShrink", "ps_5_0"),
            (WarpShaders.Fill, "CSGather", "cs_5_0"),
            (WarpShaders.Fill, "CSDown", "cs_5_0"),
            (WarpShaders.Fill, "CSUp", "cs_5_0"),
            (PanelShaders.Source, "CSTrace", "cs_5_0"),
            (PanelShaders.Source, "CSBeside", "cs_5_0"),
            (PanelShaders.Source, "CSReach", "cs_5_0"),
            (PanelShaders.Source, "CSEnclosed", "cs_5_0"),
            (PanelShaders.Source, "CSPanel", "cs_5_0"),
            (HudShaders.Source, "CSLearn", "cs_5_0"),
            (HudShaders.Source, "CSLeft", "cs_5_0"),
            (HudShaders.Source, "VSMain", "vs_5_0"),
            (HudShaders.Source, "PSSettle", "ps_5_0"),
            (PaintShaders.Source, "VSMain", "vs_5_0"),
            (PaintShaders.Source, "PSPaint", "ps_5_0"),
            (PaintShaders.Source, "PSFront", "ps_5_0"),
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
