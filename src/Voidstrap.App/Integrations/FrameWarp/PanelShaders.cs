namespace Voidstrap.Integrations.FrameWarp
{
    internal static class PanelShaders
    {
        public const string Source =
            WarpShaders.Common
            + """
                #define PACE 12
                #define MOST 0.25
                #define EDGE 0.04
                #define FITTING 60
                #define TOLERANCE 0.03
                #define KEPT 0.25
                #define GONE 0.12
                #define DEAD 0.5
                #define SURE 0.55
                #define BORDER 1024
                #define THIN 32

                Texture2D<float4> now : register(t0);
                Texture2D<float4> traceThen : register(t1);
                Texture2D<float2> nearCells : register(t2);
                Texture2D<float4> fitNow : register(t3);
                Texture2D<float2> foundThen : register(t4);
                Texture2D<float4> lowPlate : register(t5);
                Texture2D<float4> highPlate : register(t6);
                RWTexture2D<float4> traceOut : register(u0);

                float tone(int2 p)
                {
                    return log2(dot(now[min(p, int2(full.xy) - 1)].rgb, float3(0.3, 0.6, 0.1)) + 0.1);
                }

                [numthreads(8, 8, 1)]
                void CSTrace(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy);
                    float2 p = at + 1;
                    float2 move = placedFull(p, fitNow[uint2(0, 0)], fitNow[uint2(1, 0)].xyz, nearCells.SampleLevel(lin, cellUvFull(p), 0).x) - p;
                    float4 old = sound(traceThen[at]);
                    float2 g = float2(tone(at + int2(1, 0)), tone(at + int2(0, 1))) - tone(at);
                    float size = length(g), kept = length(old.xy);
                    float2 mainly = kept * old.z > size ? old.xy / max(kept, 1e-4) : g / max(size, 1e-4);
                    float across = max(abs(dot(move, mainly)) - DEAD, 0) * fairness(fitNow[uint2(2, 0)].x);
                    float learn = min(1 - exp(-across / PACE), MOST);
                    float agrees = saturate(dot(g, old.xy) / (max(size, EDGE) * max(kept, EDGE * 0.25)));
                    float gone = saturate(1 - 4 * dot(g, old.xy) / max(kept * kept, 1e-5));
                    float2 uv = (p - 0.5 + move) * full.zw;
                    float4 low = lowPlate.SampleLevel(lin, uv, 0);
                    float3 c = now[at].rgb, off = max(low.rgb - c, c - highPlate.SampleLevel(lin, uv, 0).rgb);
                    float trust = saturate((low.a - KEPT) / (1 - KEPT)), differs = max(off.x, max(off.y, off.z));
                    float fits = lerp(old.w, differs < TOLERANCE ? 1 : 0, 1 - exp(-length(move) * trust / FITTING)) * step(0.5, foundThen[at].y);
                    traceOut[at] = float4(lerp(old.xy, g, learn), lerp(old.z, agrees, learn) * lerp(1, exp(-args.x / GONE), gone), fits);
                }

                Texture2D<float4> trace : register(t0);
                Texture2D<float4> reachThen : register(t0);
                RWTexture2D<float4> reachOut : register(u0);

                float crossed(float g, float sure)
                {
                    return sure > SURE && abs(g) > EDGE ? sign(g) : 0;
                }

                [numthreads(8, 8, 1)]
                void CSBeside(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy);
                    float4 own = trace[at], left = trace[max(at - int2(1, 0), 0)], up = trace[max(at - int2(0, 1), 0)];
                    reachOut[at] = float4(
                        at.x == 0 ? BORDER + 1 : -crossed(left.x, left.z),
                        at.x == int(full.x) - 1 ? BORDER + 1 : crossed(own.x, own.z),
                        at.y == 0 ? BORDER + 1 : -crossed(up.y, up.z),
                        at.y == int(full.y) - 1 ? BORDER + 1 : crossed(own.y, own.z)
                    );
                }

                [numthreads(8, 8, 1)]
                void CSReach(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy), most = int2(full.xy) - 1;
                    int far = int(args.x);
                    float4 own = reachThen[at];
                    float4 next = float4(reachThen[max(at - int2(far, 0), 0)].x, reachThen[min(at + int2(far, 0), most)].y, reachThen[max(at - int2(0, far), 0)].z, reachThen[min(at + int2(0, far), most)].w);
                    reachOut[at] = own != 0 ? own : next + sign(next) * far;
                }

                RWTexture2D<float> panelOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSEnclosed(uint3 id : SV_DispatchThreadID)
                {
                    float4 v = reachThen[id.xy], size = abs(v);
                    bool4 outside = size > BORDER, real = size > 0 && !outside;
                    float4 distance = outside ? size - BORDER : size;
                    float bright = dot(real && v > 0, 1), dark = dot(real && v < 0, 1);
                    bool wide = all(size > 0) && min(bright, dark) == 0 && (bright > 1 || dark > 2);
                    bool2 same = bool2(real.x && real.y && v.x * v.y > 0, real.z && real.w && v.z * v.w > 0);
                    bool2 beside = bool2((outside.x && real.y && v.y > 0) || (outside.y && real.x && v.x > 0), (outside.z && real.w && v.w > 0) || (outside.w && real.z && v.z > 0));
                    bool2 thin = (same || beside) && float2(distance.x + distance.y, distance.z + distance.w) < THIN;
                    panelOut[id.xy] = wide || any(thin) ? 1 : 0;
                }

                Texture2D<float> enclosed : register(t0);
                Texture2D<float4> traceNow : register(t1);
                RWTexture2D<float2> foundOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSPanel(uint3 id : SV_DispatchThreadID)
                {
                    float sum = 0;
                    [unroll] for (int k = 0; k < 25; k++) sum += enclosed[clamp(int2(id.xy) + int2(k % 5 - 2, k / 5 - 2), 0, int2(full.xy) - 1)];
                    float inside = smoothstep(0.35, 0.55, sum / 25);
                    foundOut[id.xy] = float2(inside * (1 - smoothstep(0.55, 0.75, traceNow[id.xy].w)), inside);
                }
                """;
    }
}
