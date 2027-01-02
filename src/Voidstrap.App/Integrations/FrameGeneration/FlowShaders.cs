namespace Voidstrap.Integrations.FrameGeneration
{
    internal static class FlowShaders
    {
        public const string Search =
            MotionShaders.Common
            + """
                Texture2D<float4> picture : register(t0);
                Texture2DArray<float> luma : register(t0);
                Texture2DArray<float4> coarse : register(t1);
                Texture2DArray<float4> oldFlow : register(t2);
                Texture2DArray<float4> courseFlow : register(t3);
                Texture2DArray<float4> found : register(t4);
                RWTexture2DArray<float> lumaOut : register(u0);
                RWTexture2D<unorm float4> colorOut : register(u1);
                RWTexture2DArray<float4> flowOut : register(u0);

                static uint way;

                float4 refQuad(float2 uv)
                {
                    return luma.GatherRed(lin, float3(uv, uint(args.w) ^ way)).wzxy;
                }

                float4 otherQuad(float2 uv)
                {
                    return luma.GatherRed(lin, float3(uv, uint(args.w) ^ way ^ 1)).wzxy;
                }

                float2 flowAt(Texture2DArray<float4> flow, float2 uv)
                {
                    return flow.SampleLevel(lin, float3(uv, way), 0).xy;
                }

                #define PIXELS 64.0
                #define ROUGH_QUADS 8
                #define RADIUS 8
                #define SPAN 17
                #define OWN_WAY 1024
                #define TURNS 3
                #define SETTLED 0.0001
                #define STEP_COST 0.0015
                #define SHIFT_COST 0.1666
                #define DAMP 0.002
                #define REACH 8.0
                #define OTHER 0.18
                #define EXTRA 0.004
                #define SHARP 0.002
                #define TRUST 0.8
                #define CALM_ERROR 0.01172
                #define CALM_LUMA 0.03125
                #define CALM_FLOW 0.8
                #define CALM_SURE 0.02
                #define CALM_LEAST 0.00006

                [numthreads(8, 8, 1)]
                void CSPrepare(uint3 id : SV_DispatchThreadID)
                {
                    float2 uv = (id.xy + 0.5) * work.zw, o = 0.25 * work.zw;
                    float3 c = picture.SampleLevel(lin, uv - o, 0).rgb + picture.SampleLevel(lin, uv + o, 0).rgb;
                    c += picture.SampleLevel(lin, uv + float2(o.x, -o.y), 0).rgb + picture.SampleLevel(lin, uv + float2(-o.x, o.y), 0).rgb;
                    c *= 0.25;
                    lumaOut[uint3(id.xy, args.w)] = sqrt(dot(saturate(c), float3(0.299, 0.587, 0.114)));
                    colorOut[id.xy] = float4(c, 1);
                }

                [numthreads(8, 8, 1)]
                void CSShrink(uint3 id : SV_DispatchThreadID)
                {
                    lumaOut[uint3(id.xy, args.w)] = luma.SampleLevel(lin, float3((id.xy * 2 + 1) * args.xy, args.w), 0);
                }

                [numthreads(8, 8, 1)]
                void CSCourse(uint3 id : SV_DispatchThreadID)
                {
                    float2 p = min((id.xy + 0.5) * 4, work.xy) - work.xy * 0.5;
                    float3 ray = float3(p, args.w), turn = id.z == 0 ? args.xyz : -args.xyz;
                    float angle = length(turn), s, c;
                    float3 axis = turn / max(angle, 1e-6);
                    sincos(angle, s, c);
                    ray = ray * c + cross(axis, ray) * s + axis * dot(axis, ray) * (1 - c);
                    float2 course = ray.xy / ray.z * args.w - p;
                    uint w, h, layers;
                    courseFlow.GetDimensions(w, h, layers);
                    flowOut[id] = float4(course, w > 0 ? course - courseFlow[id].xy : 0);
                }

                static uint packed[25];
                static float refMean;
                static float2 slope;
                static float3 hess;
                static float shift;

                uint pack(float4 v)
                {
                    uint4 b = uint4(v * 255 + 0.5) << uint4(0, 8, 16, 24);
                    return b.x | b.y | b.z | b.w;
                }

                float4 unpack(uint v)
                {
                    return ((v >> uint4(0, 8, 16, 24)) & 255) / 255.0;
                }

                float4 centre(float4 a, float4 b, float4 c, float4 d)
                {
                    return float4(a.w, b.z, c.y, d.x);
                }

                float4 across(float4 a, float4 b, float4 c, float4 d)
                {
                    return float4(b.zw, d.xy) - float4(a.zw, c.xy);
                }

                float4 down(float4 a, float4 b, float4 c, float4 d)
                {
                    return float4(c.y, d.x, c.w, d.z) - float4(a.y, b.x, a.w, b.z);
                }

                void loadPatch(int2 corner)
                {
                    float4 v[25];
                    [unroll] for (int i = 0; i < 25; i++)
                    {
                        v[i] = refQuad((corner + int2(i % 5, i / 5) * 2) * level.zw);
                        packed[i] = pack(v[i]);
                    }
                    float mean = 0;
                    float2 lean = 0;
                    float3 h = 0;
                    [unroll] for (int j = 0; j < 4; j++)
                        [unroll] for (int k = 0; k < 4; k++)
                        {
                            int q = j * 5 + k;
                            float4 gx = across(v[q], v[q + 1], v[q + 5], v[q + 6]) * 0.5, gy = down(v[q], v[q + 1], v[q + 5], v[q + 6]) * 0.5;
                            mean += dot(centre(v[q], v[q + 1], v[q + 5], v[q + 6]), 1);
                            lean += float2(dot(gx, 1), dot(gy, 1));
                            h += float3(dot(gx, gx), dot(gx, gy), dot(gy, gy));
                        }
                    refMean = mean / PIXELS;
                    slope = lean / PIXELS;
                    hess = h - float3(lean.x * slope.x, lean.x * slope.y, lean.y * slope.y);
                    hess.xz += DAMP;
                }

                int2 roughQuad(int i)
                {
                    return int2((i & 1) * 2 + ((i >> 1) & 1), i >> 1);
                }

                float compare(float4 mine[ROUGH_QUADS], float mean, int2 at)
                {
                    float4 other[ROUGH_QUADS], sum = 0, diff = 0;
                    [unroll] for (int i = 0; i < ROUGH_QUADS; i++)
                    {
                        other[i] = otherQuad((at + roughQuad(i) * 2 + 1) * level.zw);
                        sum += other[i];
                    }
                    shift = dot(sum, 0.25 / ROUGH_QUADS) - mean;
                    [unroll] for (int k = 0; k < ROUGH_QUADS; k++) diff += abs(other[k] - mine[k] - shift);
                    return dot(diff, 0.25 / ROUGH_QUADS) + abs(shift) * SHIFT_COST;
                }

                float rough(int2 at)
                {
                    float4 mine[ROUGH_QUADS];
                    [unroll] for (int i = 0; i < ROUGH_QUADS; i++)
                    {
                        int q = roughQuad(i).y * 5 + roughQuad(i).x;
                        mine[i] = centre(unpack(packed[q]), unpack(packed[q + 1]), unpack(packed[q + 5]), unpack(packed[q + 6]));
                    }
                    return compare(mine, refMean, at);
                }

                float4 square(int2 at, int i, int j)
                {
                    return otherQuad((at + int2(i, j) * 2 + 1) * level.zw);
                }

                float3 align(int2 corner, float2 start, float off, int turns)
                {
                    float2 u = start, best = start;
                    float least = 1e9, det = 1.0 / (hess.x * hess.z - hess.y * hess.y);
                    [loop] for (int n = 0; n <= turns; n++)
                    {
                        float2 whole = floor(u), f = u - whole;
                        int2 at = corner + int2(whole);
                        uint never = asuint(f.x) & 0x80000000;
                        float4 upper[5], lower[5], over[5], under[5];
                        [unroll] for (int c = 0; c < 5; c++)
                        {
                            upper[c] = square(at, c, 0);
                            over[c] = unpack(packed[c] ^ never);
                        }
                        float sum = 0, error = 0;
                        float2 pull = 0;
                        [unroll] for (int j = 0; j < 4; j++)
                        {
                            [unroll] for (int i = 0; i < 5; i++)
                            {
                                lower[i] = square(at, i, j + 1);
                                under[i] = unpack(packed[j * 5 + 5 + i] ^ never);
                            }
                            [unroll] for (int k = 0; k < 4; k++)
                            {
                                float4 a = upper[k], b = upper[k + 1], d = lower[k];
                                float4 top = lerp(a, float4(a.y, b.x, a.w, b.z), f.x);
                                float4 low = lerp(float4(a.zw, d.xy), float4(a.w, b.z, d.y, lower[k + 1].x), f.x);
                                float4 apart = lerp(top, low, f.y) - centre(over[k], over[k + 1], under[k], under[k + 1]);
                                sum += dot(apart, 1);
                                error += dot(abs(apart - off), 1);
                                pull.x += dot(apart, across(over[k], over[k + 1], under[k], under[k + 1]));
                                pull.y += dot(apart, down(over[k], over[k + 1], under[k], under[k + 1]));
                            }
                            [unroll] for (int m = 0; m < 5; m++)
                            {
                                upper[m] = lower[m];
                                over[m] = under[m];
                            }
                        }
                        float cost = (error + abs(sum) * SHIFT_COST) / PIXELS;
                        off = sum / PIXELS;
                        if (cost < least)
                        {
                            least = cost;
                            best = u;
                        }
                        pull = pull * 0.5 - sum * slope;
                        float2 step = float2(hess.z * pull.x - hess.y * pull.y, hess.x * pull.y - hess.y * pull.x) * det;
                        u -= step;
                        if (any(abs(u - start) > REACH) || dot(step, step) < SETTLED) break;
                    }
                    return float3(best, least);
                }

                groupshared uint topBest;

                [numthreads(SPAN, SPAN, 1)]
                void CSTop(uint3 cell : SV_GroupID, uint3 thread : SV_GroupThreadID, uint index : SV_GroupIndex)
                {
                    way = cell.z;
                    if (index == 0) topBest = 0xffffffff;
                    GroupMemoryBarrierWithGroupSync();
                    int2 corner = int2(cell.xy) * 4 - 2;
                    float4 mine[ROUGH_QUADS], sum = 0;
                    [unroll] for (int i = 0; i < ROUGH_QUADS; i++)
                    {
                        mine[i] = refQuad((corner + roughQuad(i) * 2 + 1) * level.zw);
                        sum += mine[i];
                    }
                    int2 course = args.z > 0 ? int2(round(flowAt(courseFlow, (cell.xy + 0.5) * grid.zw) / args.x)) : 0;
                    int2 d = int2(thread.xy) - RADIUS;
                    float mean = dot(sum, 0.25 / ROUGH_QUADS), cost = compare(mine, mean, corner + course + d) + STEP_COST * l1(d);
                    uint choice = index;
                    [branch] if (args.z > 0)
                    {
                        float own = compare(mine, mean, corner + d) * (1 + OTHER) + EXTRA + STEP_COST * l1(d);
                        if (own < cost)
                        {
                            cost = own;
                            choice |= OWN_WAY;
                        }
                    }
                    InterlockedMin(topBest, (uint(min(cost, 0.99) * 1048576.0) << 11) | choice);
                    GroupMemoryBarrierWithGroupSync();
                    if (index == 0)
                    {
                        uint k = topBest & (OWN_WAY - 1);
                        int2 pick = int2(k % SPAN, k / SPAN) - RADIUS + (topBest & OWN_WAY ? 0 : course);
                        loadPatch(corner);
                        rough(corner + pick);
                        float3 r = align(corner, pick, shift, TURNS);
                        flowOut[cell] = float4(r.xy * args.x, r.z, 0);
                    }
                }

                [numthreads(8, 8, 1)]
                void CSSeek(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    way = id.z;
                    int2 corner = int2(id.xy) * 4 - 2;
                    loadPatch(corner);
                    float inv = 1.0 / args.x;
                    float2 uv = (id.xy + 0.5) * grid.zw, o = grid.zw;
                    float4 ahead = args.z > 0 ? courseFlow.SampleLevel(lin, float3(uv, way), 0) : 0;
                    float2 options[8];
                    options[0] = flowAt(coarse, uv) * inv;
                    options[1] = flowAt(coarse, uv + float2(o.x, 0)) * inv;
                    options[2] = flowAt(coarse, uv - float2(o.x, 0)) * inv;
                    options[3] = flowAt(coarse, uv + float2(0, o.y)) * inv;
                    options[4] = flowAt(coarse, uv - float2(0, o.y)) * inv;
                    options[5] = 0;
                    options[6] = args.y > 0 ? (flowAt(oldFlow, uv) + ahead.zw) * inv : options[0];
                    options[7] = args.z > 0 ? ahead.xy * inv : options[0];
                    float2 pick = options[0];
                    float least = rough(corner + int2(round(pick))), off = shift;
                    [unroll] for (int k = 1; k < 8; k++)
                    {
                        float cost = rough(corner + int2(round(options[k]))) * (1 + OTHER) + EXTRA + STEP_COST * min(l1(options[k] - options[0]), 8);
                        if (cost < least)
                        {
                            least = cost;
                            pick = options[k];
                            off = shift;
                        }
                    }
                    float3 r = align(corner, pick, off, TURNS);
                    flowOut[id] = float4(r.xy * args.x, r.z, 0);
                }

                [numthreads(8, 8, 1)]
                void CSDense(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    way = id.z;
                    float2 at = id.xy * 2 + 1;
                    float4 mine = refQuad(at * level.zw), sum = 0;
                    int2 base = int2(floor((float2(id.xy) - 0.5) * 0.5));
                    float total = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float4 f = found[uint3(clamp(base + int2(k & 1, k >> 1), 0, int2(args.xy) - 1), way)];
                        float d = 0;
                        [unroll] for (int s = 0; s < 4; s++)
                            d += abs(luma.SampleLevel(lin, float3((at + float2(s & 1, s >> 1) - 0.5 + f.xy) * level.zw, uint(args.w) ^ way ^ 1), 0) - mine[s]);
                        float w = exp(-TRUST * f.z) / (SHARP + d * 0.25);
                        sum += f * w;
                        total += w;
                    }
                    flowOut[id] = sum / total;
                }

                [numthreads(8, 8, 1)]
                void CSMend(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    float4 own = found[id], sum = 0;
                    float total = 0, strict = CALM_FLOW * exp(-own.z / CALM_SURE) / args.x;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        float4 f = found[uint3(clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, int2(grid.xy) - 1), id.z)];
                        float w = (exp(-f.z / CALM_ERROR - strict * l1(f.xy - own.xy)) + CALM_LEAST) * (k == 4 ? 4 : (k & 1) ? 2 : 1);
                        sum += f * w;
                        total += w;
                    }
                    flowOut[id] = sum / total;
                }

                [numthreads(8, 8, 1)]
                void CSCalm(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    uint frame = uint(args.w) ^ id.z;
                    float2 cell = 2.0 * level.zw;
                    float mine = luma.SampleLevel(lin, float3((id.xy + 0.5) * cell, frame), 0);
                    float4 own = found[id], sum = 0;
                    float total = 0, strict = CALM_FLOW * exp(-own.z / CALM_SURE);
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        int2 q = clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, int2(grid.xy) - 1);
                        float4 f = found[uint3(q, id.z)];
                        float there = luma.SampleLevel(lin, float3((q + 0.5) * cell, frame), 0);
                        float w = exp(-f.z / CALM_ERROR - abs(there - mine) / CALM_LUMA - strict * l1(f.xy - own.xy)) + CALM_LEAST;
                        w *= k == 4 ? 4 : (k & 1) ? 2 : 1;
                        sum += f * w;
                        total += w;
                    }
                    flowOut[id] = sum / total;
                }
                """;
    }
}
