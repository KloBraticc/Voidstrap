namespace Voidstrap.Integrations.FrameGeneration
{
    internal static class MotionShaders
    {
        public const string Common = """
            cbuffer Params : register(b0)
            {
                float4 work;
                float4 level;
                float4 grid;
                float4 args;
                float4 moments[4];
            };

            SamplerState lin : register(s0);
            SamplerState pnt : register(s1);

            float l1(float2 v)
            {
                return abs(v.x) + abs(v.y);
            }

            """;

        public const string Flow =
            Common
            + """
                Texture2D<float4> colorIn : register(t0);
                Texture2D<float> refLuma : register(t0);
                Texture2D<float> otherLuma : register(t1);
                Texture2D<float4> guideFlow : register(t2);
                Texture2D<float4> oldFlow : register(t3);
                Texture2D<float4> courseFlow : register(t4);
                RWTexture2D<float> lumaOut : register(u0);
                RWTexture2D<float4> flowOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSLuma(uint3 id : SV_DispatchThreadID)
                {
                    float2 uv = (id.xy + 0.5) * work.zw;
                    float2 o = 0.25 * work.zw;
                    float3 c = colorIn.SampleLevel(lin, uv - o, 0).rgb + colorIn.SampleLevel(lin, uv + o, 0).rgb;
                    c += colorIn.SampleLevel(lin, uv + float2(o.x, -o.y), 0).rgb + colorIn.SampleLevel(lin, uv + float2(-o.x, o.y), 0).rgb;
                    lumaOut[id.xy] = sqrt(dot(saturate(c * 0.25), float3(0.299, 0.587, 0.114)));
                }

                [numthreads(8, 8, 1)]
                void CSDown(uint3 id : SV_DispatchThreadID)
                {
                    lumaOut[id.xy] = refLuma.SampleLevel(lin, (id.xy * 2 + 1) * args.xy, 0);
                }

                [numthreads(8, 8, 1)]
                void CSCourse(uint3 id : SV_DispatchThreadID)
                {
                    float2 p = min((id.xy + 0.5) * 4, work.xy) - work.xy * 0.5;
                    float3 ray = float3(p, args.w);
                    float angle = length(args.xyz), s, c;
                    float3 axis = args.xyz / max(angle, 1e-6);
                    sincos(angle, s, c);
                    ray = ray * c + cross(axis, ray) * s + axis * dot(axis, ray) * (1 - c);
                    float2 course = ray.xy / ray.z * args.w - p;
                    uint w, h;
                    courseFlow.GetDimensions(w, h);
                    flowOut[id.xy] = float4(course, w > 0 ? course - courseFlow[id.xy].xy : 0);
                }

                #define QUADS 8
                #define RADIUS 8
                #define SPAN 17
                #define STEP_COST 0.0015
                #define SMOOTH_COST 0.001
                #define COURSE_COST 0.008
                #define COURSE_REACH 6.0
                #define COURSE_ROUGH 0.25
                #define LIKELY_SHARE 0.2
                #define ROUGH 0.09
                #define LEAST_EASED 0.017
                #define MOST_EASED 0.333

                static float4 refQuads[QUADS];
                static float refMean;
                static float refRough;

                int2 quad(int i)
                {
                    return int2((i & 1) * 2 + ((i >> 1) & 1), i >> 1) * 2;
                }

                void loadReference(int2 corner)
                {
                    float4 sum = 0, rough = 0;
                    [unroll] for (int i = 0; i < QUADS; i++)
                    {
                        refQuads[i] = refLuma.GatherRed(lin, (corner + quad(i) + 1) * level.zw);
                        sum += refQuads[i];
                        rough += abs(refQuads[i] - refQuads[i].yzwx);
                    }
                    refMean = dot(sum, 0.25 / QUADS);
                    refRough = dot(rough, 0.25 / QUADS);
                }

                float eased(float faint)
                {
                    return lerp(1, clamp(refRough / ROUGH, LEAST_EASED, MOST_EASED), faint);
                }

                float difference(float4 other[QUADS])
                {
                    float4 sum = 0, diff = 0;
                    [unroll] for (int i = 0; i < QUADS; i++) sum += other[i];
                    float shift = (refMean - dot(sum, 0.25 / QUADS)) * 0.75;
                    [unroll] for (int k = 0; k < QUADS; k++) diff += abs(refQuads[k] - other[k] - shift);
                    return dot(diff, 0.25 / QUADS) + abs(shift) * 0.0833;
                }

                float match(int2 corner)
                {
                    float4 other[QUADS];
                    [unroll] for (int i = 0; i < QUADS; i++) other[i] = otherLuma.GatherRed(lin, (corner + quad(i) + 1) * level.zw);
                    return difference(other);
                }

                groupshared uint topBest;

                [numthreads(SPAN, SPAN, 1)]
                void CSFlowTop(uint3 cell : SV_GroupID, uint3 thread : SV_GroupThreadID, uint index : SV_GroupIndex)
                {
                    if (index == 0) topBest = 0xffffffff;
                    GroupMemoryBarrierWithGroupSync();
                    int2 corner = int2(cell.xy) * 4 - 2;
                    loadReference(corner);
                    int2 course = args.z > 0 ? int2(round(courseFlow.SampleLevel(lin, (cell.xy + 0.5) * grid.zw, 0).xy / args.x)) : 0;
                    int2 d = int2(thread.xy) - RADIUS;
                    float cost = match(corner + course + d) + STEP_COST * eased(args.w) * l1(d);
                    InterlockedMin(topBest, (uint(min(cost, 0.99) * 1048576.0) << 11) | index);
                    GroupMemoryBarrierWithGroupSync();
                    if (index == 0)
                    {
                        uint k = topBest & 2047;
                        int2 found = int2(k % SPAN, k / SPAN) - RADIUS;
                        float error = (topBest >> 11) / 1048576.0 - STEP_COST * eased(args.w) * l1(found);
                        flowOut[cell.xy] = float4((found + course) * args.x, error, 0);
                    }
                }

                static float2 guide;
                static float2 course;
                static float2 likely;

                float stray(float2 d)
                {
                    float far = l1(d - guide), known = min(l1(d - course), l1(d)), carried = l1(d - likely);
                    if (args.z == 0) return STEP_COST * eased(args.w) * far;
                    float strange = min(saturate(known * args.x / COURSE_REACH), saturate(carried * args.x / COURSE_REACH + LIKELY_SHARE));
                    return STEP_COST * min(far, min(known, carried)) + (COURSE_COST + COURSE_ROUGH * refRough) * strange;
                }

                float4 refine(int2 corner, int2 start)
                {
                    float w[100];
                    [unroll] for (int j = 0; j < 5; j++)
                        [unroll] for (int i = 0; i < 5; i++)
                        {
                            float4 g = otherLuma.GatherRed(lin, (corner + start + int2(i, j) * 2) * level.zw);
                            w[j * 20 + i * 2 + 10] = g.x;
                            w[j * 20 + i * 2 + 11] = g.y;
                            w[j * 20 + i * 2 + 1] = g.z;
                            w[j * 20 + i * 2] = g.w;
                        }
                    float s[9];
                    float best = 1e9, error = 0;
                    int pick = 4;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        float4 other[QUADS];
                        [unroll] for (int n = 0; n < QUADS; n++)
                        {
                            int p = (quad(n).y + k / 3) * 10 + quad(n).x + k % 3;
                            other[n] = float4(w[p + 10], w[p + 11], w[p + 1], w[p]);
                        }
                        s[k] = difference(other);
                        float cost = s[k] + stray(start + int2(k % 3 - 1, k / 3 - 1));
                        if (cost < best)
                        {
                            best = cost;
                            error = s[k];
                            pick = k;
                        }
                    }
                    float2 sub = 0;
                    if (pick == 4)
                    {
                        float dx = s[3] + s[5] - 2 * s[4], dy = s[1] + s[7] - 2 * s[4];
                        if (dx > 1e-5) sub.x = clamp(0.5 * (s[3] - s[5]) / dx, -0.5, 0.5);
                        if (dy > 1e-5) sub.y = clamp(0.5 * (s[1] - s[7]) / dy, -0.5, 0.5);
                    }
                    return float4(start + int2(pick % 3 - 1, pick / 3 - 1) + sub, error, 0);
                }

                [numthreads(8, 8, 1)]
                void CSFlow(uint3 id : SV_DispatchThreadID)
                {
                    int2 corner = int2(id.xy) * 4 - 2;
                    loadReference(corner);
                    float inv = 1.0 / args.x;
                    int2 parent = int2(id.xy) >> 1;
                    int2 side = int2(id.xy & 1) * 2 - 1;
                    float2 options[7];
                    [unroll] for (int k = 0; k < 4; k++)
                        options[k] = guideFlow.Load(int3(parent + side * int2(k & 1, k >> 1), 0)).xy * inv;
                    options[4] = 0;
                    float4 ahead = args.z > 0 ? courseFlow.SampleLevel(lin, (id.xy + 0.5) * grid.zw, 0) : 0;
                    options[5] = args.y > 0 ? (oldFlow.SampleLevel(lin, (id.xy + 0.5) * grid.zw, 0).xy + ahead.zw) * inv : ahead.xy * inv;
                    options[6] = ahead.xy * inv;
                    guide = options[0];
                    likely = options[5];
                    course = options[6];
                    float best = 1e9;
                    int2 start = 0, moved = 1;
                    uint left = args.z > 0 ? 127 : args.y > 0 ? 63 : 31;
                    [unroll] for (int i = 1; i < 7; i++)
                        [unroll] for (int j = 0; j < i; j++)
                            if (all(round(options[i]) == round(options[j]))) left &= ~(1u << i);
                    [loop] while (left != 0)
                    {
                        uint n = firstbitlow(left);
                        left &= left - 1;
                        int2 d = 0;
                        [unroll] for (uint o = 0; o < 7; o++)
                            if (o == n) d = int2(round(options[o]));
                        float cost = match(corner + d) + stray(d);
                        if (cost < best)
                        {
                            best = cost;
                            start = d;
                        }
                    }
                    float4 r = 0;
                    int rounds = args.x > 1 ? 2 : 1;
                    [loop] for (int m = 0; m < rounds && any(moved != 0); m++)
                    {
                        r = refine(corner, start);
                        moved = int2(round(r.xy)) - start;
                        start += moved;
                    }
                    flowOut[id.xy] = float4(r.xy * args.x, r.z, 0);
                }

                [numthreads(8, 8, 1)]
                void CSSmooth(uint3 id : SV_DispatchThreadID)
                {
                    int2 corner = int2(id.xy) * 4 - 2;
                    loadReference(corner);
                    float2 near[9];
                    int2 whole[9];
                    float spread[9];
                    float centre = 0;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        float4 f = guideFlow.Load(int3(clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, int2(grid.xy) - 1), 0));
                        near[k] = f.xy / args.x;
                        whole[k] = int2(round(near[k]));
                        if (k == 4) centre = f.z;
                    }
                    uint left = 511 - 16;
                    float best = 1e9, error = centre;
                    float2 pick = near[4];
                    [unroll] for (int m = 0; m < 9; m++)
                    {
                        spread[m] = 0;
                        [unroll] for (int j = 0; j < 9; j++) spread[m] += min(l1(near[m] - near[j]), 8.0);
                        [unroll] for (int e = 0; e < m; e++)
                            if (all(whole[m] == whole[e])) left &= ~(1u << m);
                        if (all(whole[m] == whole[4]))
                        {
                            left &= ~(1u << m);
                            if (spread[m] < best)
                            {
                                best = spread[m];
                                pick = near[m];
                            }
                        }
                    }
                    best = centre + SMOOTH_COST * best;
                    [loop] while (left != 0)
                    {
                        uint n = firstbitlow(left);
                        left &= left - 1;
                        int2 d = 0;
                        [unroll] for (uint o = 0; o < 9; o++)
                            if (o == n) d = whole[o];
                        float s = match(corner + d);
                        [unroll] for (int q = 0; q < 9; q++)
                        {
                            float cost = s + SMOOTH_COST * spread[q];
                            if (all(whole[q] == d) && cost < best)
                            {
                                best = cost;
                                pick = near[q];
                                error = s;
                            }
                        }
                    }
                    flowOut[id.xy] = float4(pick * args.x, error, 0);
                }
                """;
    }
}
