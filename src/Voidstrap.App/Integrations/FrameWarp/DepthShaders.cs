namespace Voidstrap.Integrations.FrameWarp
{
    internal static class DepthShaders
    {
        public const string Source =
            WarpShaders.Common
            + """
                #define GAUGE 0.02
                #define KEEP 0.95
                #define SUREST 400
                #define SAMPLES 16
                #define SPACING 3
                #define SEARCH 6
                #define WALK 0.0006
                #define NOISE 0.0003
                #define SHARED 30
                #define MOST_TOLD 100
                #define TRUSTED 6
                #define NEAREST 8
                #define SHAKE 0.05

                Texture2D<float4> flowIn : register(t0);
                Texture2D<float4> tensorIn : register(t1);
                Texture2D<float4> fitIn : register(t2);
                Texture2D<float2> depthBefore : register(t3);
                Texture2D<float> frozenIn : register(t4);
                Texture2D<float> lumaNow : register(t5);
                Texture2D<float> lumaThen : register(t6);
                Texture2D<float4> planesThen : register(t7);
                RWTexture2D<float2> depthOut : register(u0);

                static float shown[SAMPLES];
                static float4 turned;
                static float3 moves;
                static float2 slope;

                float2 beside(int k)
                {
                    return (float2(k & 3, k >> 2) - 1.5) * SPACING;
                }

                float compared(float2 p, float near, out float off[SAMPLES])
                {
                    float mean = 0, sum = 0;
                    [loop] for (int k = 0; k < SAMPLES; k++)
                    {
                        float2 o = beside(k);
                        off[k] = lumaThen.SampleLevel(lin, placed(p + o, turned, moves, max(near + dot(slope, o) * 0.25, 0)) * work.zw, 0) - shown[k];
                        mean += off[k] / SAMPLES;
                    }
                    [loop] for (int n = 0; n < SAMPLES; n++)
                    {
                        off[n] -= mean * 0.8;
                        sum += min(abs(off[n]), 0.15);
                    }
                    return sum / SAMPLES;
                }

                float carried(float near, float2 p)
                {
                    float3 r = rotated(float3(ray(p), 1), turned.xyz);
                    return clamp(near * r.z / max(1 - near * moves.z, 0.3), 0, NEAREST);
                }

                [numthreads(8, 8, 1)]
                void CSDepth(uint3 id : SV_DispatchThreadID)
                {
                    float4 state = fitIn[uint2(2, 0)], step_ = fitIn[uint2(1, 0)], lift = fitIn[uint2(4, 0)], plane = 0;
                    float2 p = (id.xy + 0.5) * 4;
                    bool fresh = step_.w > 0;
                    turned = fitIn[uint2(0, 0)];
                    moves = step_.xyz;
                    float2 still = placed(p, turned, 0, 0), gone = still;
                    float usual = 1;
                    [loop] for (int turn = 0; turn < 2; turn++)
                    {
                        plane = planesThen.SampleLevel(lin, cellUv(gone), 0);
                        usual = fresh ? 1 : carried(plane.x + lift.z, p);
                        gone = placed(p, turned, moves, usual);
                    }
                    slope = fresh ? 0 : plane.yz;
                    float2 old = fresh || any(gone < 0) || any(gone > work.xy) ? 0 : depthBefore.SampleLevel(lin, cellUv(gone), 0);
                    float3 grain = tensorIn[id.xy].xyz;
                    float moved = spread(flowIn[id.xy].xy, grain);
                    float open = parted(frozenIn[id.xy] * 6, moved) * parted((spread(still - p, grain) - 0.2) / 0.8, moved);
                    float held = min(old.y, SUREST) * KEEP * open;
                    float near = old.y > 1e-3 ? lerp(usual, carried(max(old.x / old.y + lift.x + lift.z, 0), p), held / (held + TRUSTED)) : usual;

                    float less = max(near - 0.05, 0), more = near + 0.05;
                    float pace = length(placed(p, turned, moves, more) - placed(p, turned, moves, less)) / (more - less), stride = 1 / max(pace, 0.05);
                    float off[SAMPLES], costs[SEARCH * 2 + 1], best = 1e9, pick = near;
                    int reach = pace > 0.1 ? SEARCH : 0, chosen = 0;
                    [unroll] for (int c = 0; c < SEARCH * 2 + 1; c++) costs[c] = 1;
                    [loop] for (int k = 0; k < SAMPLES; k++) shown[k] = lumaNow.SampleLevel(lin, (p + beside(k)) * work.zw, 0);
                    [loop] for (int n = -reach; n <= reach; n++)
                    {
                        float tried = near + n * stride;
                        if (tried < 0 || tried > NEAREST) continue;
                        float cost = compared(p, tried, off) + WALK * abs(n) * (1 + held * 0.05);
                        costs[n + SEARCH] = cost;
                        if (cost >= best) continue;
                        best = cost;
                        pick = tried;
                        chosen = n;
                    }
                    float rival = 1;
                    [loop] for (int d = -reach; d <= reach; d++)
                        if (abs(d - chosen) > 2) rival = min(rival, costs[d + SEARCH]);

                    float left[SAMPLES], right[SAMPLES], half_ = stride * 0.5, bend = 0, missed = 0;
                    [loop] for (int round = 0; round < 2; round++)
                    {
                        compared(p, pick, off);
                        compared(p, pick - half_, left);
                        compared(p, pick + half_, right);
                        bend = missed = 0;
                        float pull = 0;
                        [loop] for (int i = 0; i < SAMPLES; i++)
                        {
                            float g = (right[i] - left[i]) / stride, w = 1 / (1 + off[i] * off[i] * 400);
                            bend += w * g * g;
                            pull += w * g * off[i];
                            missed += w * off[i] * off[i];
                        }
                        pick = clamp(pick - clamp(pull / max(bend, 1e-9), -stride, stride), 0, NEAREST);
                    }

                    float2 found = placed(p, turned, moves, pick);
                    float told = min(bend / (missed / SAMPLES + NOISE) / SHARED, MOST_TOLD) * lasting(state.x) * open * smoothstep(1.2, 2, rival / (best + 0.002));
                    float shaken = (SHAKE * length(still - p) + 0.02) / max(pace, 0.05);
                    told /= 1 + told * SHARED * shaken * shaken;
                    if (any(found < 0) || any(found > work.xy)) told = 0;
                    float change = pick - near, jump = change * change * held * told / max(held + told, 1e-6);
                    held /= 1 + max(jump - 4, 0) * 0.25;
                    float both = held + told;
                    near = clamp(near + change * told / max(both, 1e-3), 0, NEAREST) * pow(clamp(state.y, 0.2, 5), -GAUGE);
                    depthOut[id.xy] = sound(float4(near * both, both, 0, 0)).xy;
                }

                #define AROUND 40
                #define SCALES 3
                #define WIDTH 8
                #define SMOOTHED 2

                Texture2D<float2> depthIn : register(t0);
                Texture2D<float> lumaIn : register(t1);
                Texture2D<float4> fitSolved : register(t2);
                Texture2D<float> frozenBefore : register(t3);
                Texture2D<float4> planesIn : register(t4);
                RWTexture2D<float4> planeOut : register(u0);
                RWTexture2D<float2> spreadOut : register(u0);

                static float2 where[AROUND];
                static float3 saw[AROUND];

                float weight(int k, float reach)
                {
                    return saw[k].y / (1 + dot(where[k], where[k]) / (reach * reach));
                }

                float odd(int k, float3 plane)
                {
                    float off = (plane.x + dot(plane.yz, where[k]) - saw[k].x) / saw[k].z;
                    return off * off;
                }

                float3 fitted(float reach, float3 course, bool robust)
                {
                    float3 one = 0, two = 0, seen = 0;
                    [loop] for (int k = 0; k < AROUND; k++)
                    {
                        float w = weight(k, reach);
                        float2 o = where[k];
                        if (robust) w /= (1 + odd(k, course)) * (1 + odd(k, course));
                        one += w * float3(1, o);
                        two += w * float3(o.x * o.x, o.x * o.y, o.y * o.y);
                        seen += w * saw[k].x * float3(1, o);
                    }
                    one.x += 1e-5;
                    float2 mean = one.yz / one.x, both = seen.yz - seen.x * mean;
                    float rest = one.x * reach * reach * 0.02 + 1e-4;
                    float xx = two.x - one.x * mean.x * mean.x + rest, xy = two.y - one.x * mean.x * mean.y, yy = two.z - one.x * mean.y * mean.y + rest;
                    float2 lean = float2(yy * both.x - xy * both.y, xx * both.y - xy * both.x) / max(xx * yy - xy * xy, 1e-9);
                    return float3(seen.x / one.x - dot(lean, mean), lean);
                }

                float misfit(float3 plane)
                {
                    float sum = 0, all_ = 0;
                    [loop] for (int k = 0; k < AROUND; k++)
                    {
                        float w = weight(k, WIDTH), off = odd(k, plane);
                        sum += w * off / (1 + off);
                        all_ += w;
                    }
                    return sum / max(all_, 1e-6) + 0.02 * dot(plane.yz, plane.yz) * WIDTH * WIDTH;
                }

                float alike(int2 q, float centre, float sharp)
                {
                    return exp(-sharp * abs(lumaIn.SampleLevel(lin, (q + 0.5) * grid.zw, 0) - centre)) * (1.02 - saturate(frozenBefore[q] * 2));
                }

                [numthreads(8, 8, 1)]
                void CSPlane(uint3 id : SV_DispatchThreadID)
                {
                    static const int2 from[9] = { int2(0, 0), int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1), int2(3, 3), int2(-3, 3), int2(3, -3), int2(-3, -3) };
                    static const float reaches[SCALES] = { 3, 7, 16 };
                    int2 at = int2(id.xy);
                    float lift = fitSolved[uint2(4, 0)].y, centre = lumaIn.SampleLevel(lin, (at + 0.5) * grid.zw, 0), least = 1e9;
                    float3 best = 0;
                    [loop] for (int k = 0; k < AROUND; k++)
                    {
                        float angle = k * 2.39996, away = k == 0 ? 0 : 0.7 + 0.18 * k + 0.0136 * k * k;
                        int2 o = int2(round(away * float2(cos(angle), sin(angle)))), q = at + o;
                        where[k] = o;
                        saw[k] = float3(0, 0, 1);
                        if (any(q < 0) || any(q >= int2(grid.xy))) continue;
                        float2 d = depthIn[q];
                        float near = d.y > 1e-3 ? d.x / d.y + lift : 0;
                        saw[k] = float3(near, d.y / (d.y + 4) * max(alike(q, centre, 10), 0.1 * alike(q, centre, 0)), 0.04 + 0.08 * near + 0.4 / sqrt(d.y + 1));
                    }
                    int count = args.x == 0 ? SCALES * 2 : 9;
                    [loop] for (int c = 0; c < count + 2; c++)
                    {
                        float3 plane;
                        if (c >= count) plane = fitted(WIDTH, best, true);
                        else if (args.x == 0) plane = fitted(reaches[c % SCALES], best, c >= SCALES);
                        else
                        {
                            int2 o = from[c] * (c < 5 ? int(args.x) : max(int(args.x) / 3, 1)), n = at + o;
                            if (any(n < 0) || any(n >= int2(grid.xy))) continue;
                            plane = planesIn[n].xyz;
                            plane.x -= dot(plane.yz, o);
                        }
                        float miss = misfit(plane);
                        if (miss >= least) continue;
                        least = miss;
                        best = plane;
                    }
                    planeOut[id.xy] = sound(float4(best, least));
                }

                [numthreads(8, 8, 1)]
                void CSSpread(uint3 id : SV_DispatchThreadID)
                {
                    static const int2 around[8] = { int2(1, 0), int2(1, 1), int2(0, 1), int2(-1, 1), int2(-1, 0), int2(-1, -1), int2(0, -1), int2(1, -1) };
                    int2 at = int2(id.xy);
                    float centre = lumaIn.SampleLevel(lin, (at + 0.5) * grid.zw, 0), clear = 1 - saturate(frozenBefore[at] * 2), told = 0.002, own = planesIn[at].x;
                    [loop] for (int i = 0; i < 16; i++) told += min(depthIn[uint2((i + 0.5) / 16 * grid.x, at.y)].y, 60) * 0.0005;
                    [loop] for (int ring = 0; ring < 6; ring++)
                    {
                        int far = ring == 0 ? 0 : 1 << (ring - 1);
                        [loop] for (int k = 0; k < (ring == 0 ? 1 : 8); k++)
                        {
                            int2 q = at + around[k] * far;
                            if (any(q < 0) || any(q >= int2(grid.xy))) continue;
                            told += min(depthIn[q].y, 60) * alike(q, centre, 12 * clear) / (1 + far * far * 3);
                        }
                    }
                    float2 sum = float2(own, 1) * 0.05;
                    [loop] for (int y = -SMOOTHED; y <= SMOOTHED; y++)
                        [loop] for (int x = -SMOOTHED; x <= SMOOTHED; x++)
                        {
                            int2 o = int2(x, y), n = at + o;
                            if (any(n < 0) || any(n >= int2(grid.xy))) continue;
                            float4 plane = planesIn[n];
                            float near = plane.x - dot(plane.yz, o), off = (near - own) / (0.06 + 0.12 * own);
                            sum += float2(near, 1) / ((1 + off * off) * (0.05 + plane.w) * (1 + 0.15 * dot(o, o)));
                        }
                    spreadOut[id.xy] = float2(clamp(sum.x / sum.y, 0, NEAREST), told);
                }
                """;
    }
}
