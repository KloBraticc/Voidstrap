namespace Voidstrap.Integrations.FrameGeneration
{
    internal static class MotionShaders
    {
        private const string Common = """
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

        public const string Interpolation =
            Common
            + """
                struct VSOut
                {
                    float4 pos : SV_Position;
                    float2 uv : TEXCOORD0;
                };

                VSOut VSMain(uint id : SV_VertexID)
                {
                    VSOut o;
                    o.uv = float2((id << 1) & 2, id & 2);
                    o.pos = float4(o.uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
                    return o;
                }

                Texture2D<float4> forwardFlow : register(t0);
                Texture2D<float4> backwardFlow : register(t1);
                RWTexture2DArray<uint> splatOut : register(u0);

                float moment(uint k)
                {
                    return moments[k >> 2][k & 3];
                }

                float2 cellUv(float2 p)
                {
                    return p * 0.25 * grid.zw;
                }

                void splat(float2 p, float error, uint3 source, uint shift)
                {
                    int2 c = int2(floor(p));
                    if (all(c >= 0) && all(c < int2(grid.xy)))
                        InterlockedMin(splatOut[uint3(c.x + shift, c.y, source.z)], (uint(min(error, 1.0) * 4000.0) << 20) | (source.y << 10) | source.x);
                }

                [numthreads(8, 8, 1)]
                void CSProject(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy)))
                        return;
                    float t = moment(id.z);
                    float4 f = forwardFlow[id.xy], b = backwardFlow[id.xy];
                    splat(id.xy + 0.5 + f.xy * t * 0.25, f.z, id, 0);
                    splat(id.xy + 0.5 + b.xy * (1 - t) * 0.25, b.z, id, uint(grid.x));
                }

                Texture2D<float> prevLuma : register(t2);
                Texture2D<float> currLuma : register(t3);
                Texture2DArray<uint> splats : register(t4);
                RWTexture2DArray<float4> pairOut : register(u0);
                RWTexture2DArray<float> leadOut : register(u1);

                #define CANDIDATES 13

                bool inside(float2 p)
                {
                    return all(p >= 0) && all(p <= work.xy);
                }

                float squash(float v, float k)
                {
                    return v / (v + k);
                }

                float patch(Texture2D<float> A, Texture2D<float> B, float2 a, float2 b)
                {
                    float s = abs(A.SampleLevel(lin, a * level.zw, 0) - B.SampleLevel(lin, b * level.zw, 0));
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float2 o = float2(k & 1, k >> 1) * 2 - 1;
                        s += abs(A.SampleLevel(lin, (a + o) * level.zw, 0) - B.SampleLevel(lin, (b + o) * level.zw, 0));
                    }
                    return squash(s * 0.2, 0.05);
                }

                float2 candidate(int2 cell, uint layer, uint k)
                {
                    static const int2 near[5] = { int2(0, 0), int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
                    if (k == 12) return 0;
                    if (k == 11) return -backwardFlow[cell].xy;
                    if (k == 10) return forwardFlow[cell].xy;
                    bool back = k >= 5;
                    int2 q = clamp(cell + near[k % 5], 0, int2(grid.xy) - 1);
                    uint e = splats[uint3(q.x + (back ? uint(grid.x) : 0), q.y, layer)];
                    if (e != 0xffffffff) q = int2(e & 1023, (e >> 10) & 1023);
                    return back ? -backwardFlow[q].xy : forwardFlow[q].xy;
                }

                void describe(float2 x, float2 v, float t, float still, float2 fx, float2 bx, out float4 F[4])
                {
                    float2 a = x - t * v, c = x + (1 - t) * v, p0 = x + v, p1 = x - v;
                    bool ia = inside(a), ic = inside(c), i0 = inside(p0), i1 = inside(p1);
                    float len = l1(v);
                    float rel = 1.0 / (1.0 + 0.1 * len);
                    float2 fa = forwardFlow.SampleLevel(pnt, cellUv(a), 0).xy, ba = backwardFlow.SampleLevel(pnt, cellUv(a), 0).xy;
                    float2 fc = forwardFlow.SampleLevel(pnt, cellUv(c), 0).xy, bc = backwardFlow.SampleLevel(pnt, cellUv(c), 0).xy;
                    float da = ia ? squash(l1(fa - v) * rel, 1) : 1;
                    float dc = ic ? squash(l1(bc + v) * rel, 1) : 1;
                    float e0 = i0 ? squash(l1(backwardFlow.SampleLevel(pnt, cellUv(p0), 0).xy + v) * rel, 1) : 1;
                    float e1 = i1 ? squash(l1(forwardFlow.SampleLevel(pnt, cellUv(p1), 0).xy - v) * rel, 1) : 1;
                    float m0 = i0 ? patch(prevLuma, currLuma, x, p0) : 0;
                    float m1 = i1 ? patch(currLuma, prevLuma, x, p1) : 0;
                    float g0 = ia ? squash(l1(ba) * 0.5, 1) : 1;
                    float g1 = ic ? squash(l1(fc) * 0.5, 1) : 1;
                    float n0 = squash(l1(fx - v) * rel, 1), n1 = squash(l1(bx + v) * rel, 1);
                    F[0] = float4(ia && ic ? patch(prevLuma, currLuma, a, c) : 0, min(da, dc), max(da, dc), da * (1 - t) + dc * t);
                    F[1] = float4(min(m0, m1), max(m0, m1), m0 * (1 - t) + m1 * t, min(e0, e1));
                    F[2] = float4(max(e0, e1), squash(len, 8), still, min(g0, g1));
                    F[3] = float4(max(g0, g1), min(n0, n1), max(n0, n1), (ia ? 0 : 0.5) + (ic ? 0 : 0.5));
                }

                static const float4x4 hidden[8] =
                {
                    float4x4(
                        -1.788, -1.852, 0.210, 0.161,
                        -0.465, 1.033, -1.594, 0.985,
                        0.079, -0.302, -0.203, -0.075,
                        1.208, 0.154, -0.952, 0.579),
                    float4x4(
                        -0.614, -0.368, -1.302, -1.826,
                        0.438, -0.885, -2.022, 0.023,
                        0.115, -0.144, 0.003, -0.181,
                        0.190, 1.405, 1.225, 0.500),
                    float4x4(
                        0.719, 2.235, 0.232, 0.565,
                        -0.511, 0.473, -0.166, 3.560,
                        0.177, -0.165, 0.092, -0.066,
                        -0.601, 1.319, 0.204, 2.726),
                    float4x4(
                        -0.021, 0.263, 0.320, 0.414,
                        0.107, 0.404, 0.347, -0.023,
                        -0.212, 0.061, -0.119, 0.073,
                        0.235, 0.364, 0.027, -0.049),
                    float4x4(
                        2.633, -2.075, 1.846, 0.457,
                        -0.068, -0.841, -0.119, -0.387,
                        1.104, -1.042, 0.288, 1.841,
                        0.388, -0.398, -0.030, -0.437),
                    float4x4(
                        0.896, 0.048, 1.334, -0.076,
                        1.170, -0.777, 0.193, -3.878,
                        1.047, 0.089, 1.188, 1.010,
                        1.267, 2.549, 2.162, 1.247),
                    float4x4(
                        2.604, -0.564, -1.175, -0.920,
                        -0.369, 0.476, -0.635, 0.381,
                        1.372, 0.924, -0.375, -2.270,
                        -0.259, -1.345, 1.187, -1.965),
                    float4x4(
                        -1.711, 0.852, 1.917, 1.157,
                        -0.271, 0.309, 0.943, 2.874,
                        0.488, -0.149, -0.267, 3.926,
                        0.692, 0.538, 0.380, -4.383)
                };
                static const float4 bias[2] = { float4(1.370, 0.322, -0.248, 1.403), float4(-1.992, 0.516, -3.711, 0.852) };
                static const float4 gain[2] = { float4(3.717, 2.833, -0.156, -2.353), float4(-3.550, -4.377, -5.570, 3.640) };
                static const float4 direct[4] =
                {
                    float4(-0.683, -0.115, 0.342, -0.272),
                    float4(0.106, -1.005, -0.323, -0.448),
                    float4(0.311, -0.860, 1.151, -2.065),
                    float4(-0.724, -0.078, -0.045, 0.477)
                };

                float score(float4 F[4])
                {
                    float s = 0;
                    [unroll] for (int i = 0; i < 4; i++) s += dot(direct[i], F[i]);
                    [unroll] for (int h = 0; h < 2; h++)
                    {
                        float4 n = bias[h];
                        [unroll] for (int k = 0; k < 4; k++) n += mul(hidden[h * 4 + k], F[k]);
                        s += dot(gain[h], max(n, 0));
                    }
                    return s;
                }

                bool distinct(float2 a, float2 b)
                {
                    return l1(a - b) > 2 + 0.05 * (l1(a) + l1(b));
                }

                [numthreads(8, 8, 1)]
                void CSSelect(uint3 id : SV_DispatchThreadID)
                {
                    float t = moment(id.z);
                    float2 x = (id.xy + 0.5) * 4.0;
                    float still = patch(prevLuma, currLuma, x, x);
                    float2 fx = forwardFlow[id.xy].xy, bx = backwardFlow[id.xy].xy;
                    float s1 = -1e9, s2 = -1e9;
                    float2 v1 = 0, v2 = 0;
                    float2 motions[CANDIDATES];
                    uint left = (1u << CANDIDATES) - 1;
                    [unroll] for (uint i = 0; i < CANDIDATES; i++)
                    {
                        motions[i] = candidate(int2(id.xy), id.z, i);
                        [unroll] for (uint j = 0; j < i; j++)
                            if (all(motions[i] == motions[j])) left &= ~(1u << i);
                    }
                    [loop] while (left != 0)
                    {
                        uint k = firstbitlow(left);
                        left &= left - 1;
                        float2 v = 0;
                        [unroll] for (uint o = 0; o < CANDIDATES; o++)
                            if (o == k) v = motions[o];
                        float4 F[4];
                        describe(x, v, t, still, fx, bx, F);
                        float s = score(F);
                        bool other = distinct(v, v1);
                        if (s > s1)
                        {
                            if (other) { s2 = s1; v2 = v1; }
                            s1 = s;
                            v1 = v;
                        }
                        else if (other && s > s2)
                        {
                            s2 = s;
                            v2 = v;
                        }
                    }
                    if (s2 < -1e8) { v2 = v1; s2 = s1; }
                    pairOut[id] = float4(v1, v2);
                    leadOut[id] = s1 - s2;
                }

                Texture2DArray<float4> pairs : register(t0);
                Texture2DArray<float> leads : register(t1);
                RWTexture2DArray<float2> motionOut : register(u0);

                float alike(float2 a, float2 b)
                {
                    return saturate(1.5 - l1(a - b) / (1.5 + 0.05 * (l1(a) + l1(b))));
                }

                [numthreads(8, 8, 1)]
                void CSVote(uint3 id : SV_DispatchThreadID)
                {
                    float4 c = pairs[id];
                    float lead = leads[id];
                    if (distinct(c.xy, c.zw))
                    {
                        [unroll] for (int k = 0; k < 9; k++)
                        {
                            if (k == 4) continue;
                            uint3 q = uint3(clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, int2(grid.xy) - 1), id.z);
                            float4 n = pairs[q];
                            float p = 1.0 / (1.0 + exp(-leads[q]));
                            float w = (k & 1) ? 1.0 : 0.7;
                            lead += w * (p * (alike(n.xy, c.xy) - alike(n.xy, c.zw)) + (1 - p) * (alike(n.zw, c.xy) - alike(n.zw, c.zw)));
                        }
                    }
                    motionOut[id] = lead >= 0 ? c.xy : c.zw;
                }

                RWTexture2D<float2> sceneOut : register(u0);

                [numthreads(1, 1, 1)]
                void CSScene(uint3 id : SV_DispatchThreadID)
                {
                    float error = 0, moving = 0;
                    [loop] for (uint k = 0; k < 256; k++)
                    {
                        float4 b = backwardFlow.Load(int3((uint2(k & 15, k >> 4) * 2 + 1) * uint2(grid.xy) / 32, 0));
                        error += b.z;
                        moving += l1(b.xy) > 1 ? 1 : 0;
                    }
                    sceneOut[id.xy] = float2(error / 256.0 > 0.03 ? 1 : 0, moving / 256.0);
                }

                #define HOLD_REACH 3
                #define HOLD_CONTRAST 0.1
                #define HOLD_PROOF 2
                #define HOLD_MOVING 1
                #define HOLD_CAMERA 0.2
                #define HOLD_RISE 0.25
                #define HOLD_FALL 0.0625

                Texture2D<float4> prevColor : register(t2);
                Texture2D<float4> currColor : register(t3);
                Texture2DArray<float2> motion : register(t4);
                Texture2DArray<float4> plan : register(t4);
                Texture2D<float> held : register(t5);
                Texture2D<float2> scene : register(t6);
                Texture2D<float> oldHeld : register(t4);
                RWTexture2DArray<float4> planOut : register(u0);
                RWTexture2D<float> heldOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSHold(uint3 id : SV_DispatchThreadID)
                {
                    float2 near[9], around = 0;
                    float least = 1e9, moving = 0;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        near[k] = backwardFlow[clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1) * HOLD_REACH, 0, int2(grid.xy) - 1)].xy;
                        moving += l1(near[k]) > 1 ? 1 : 0;
                    }
                    [unroll] for (int m = 0; m < 9; m++)
                    {
                        float apart = 0;
                        [unroll] for (int j = 0; j < 9; j++) apart += min(l1(near[m] - near[j]), 16.0);
                        if (l1(near[m]) > 1 && apart < least)
                        {
                            least = apart;
                            around = near[m];
                        }
                    }
                    float still = 0, proof = 0;
                    [unroll] for (int i = 0; i < 16; i++)
                    {
                        float2 p = (id.xy + (int2(i & 3, i >> 2) + args.xy * 0.5 + 0.25) * 0.25) * 4.0;
                        float4 before = prevColor.GatherGreen(lin, p * work.zw), after = currColor.GatherGreen(lin, p * work.zw);
                        float4 same = abs(before - after) < 0.002;
                        float moved = prevColor.SampleLevel(lin, (p + around) * work.zw, 0).g;
                        still += dot(same, 1);
                        proof += dot(same * (abs(after - moved) > HOLD_CONTRAST), 1);
                    }
                    float held = oldHeld[id.xy];
                    bool known = moving >= HOLD_MOVING && scene[uint2(0, 0)].y > HOLD_CAMERA;
                    heldOut[id.xy] = known && proof >= HOLD_PROOF ? lerp(held, 1, HOLD_RISE) : still < 64 && moving > 0 ? lerp(held, 0, HOLD_FALL) : held;
                }

                #define SPREAD_LIMIT 1.5
                #define HOLD_LEVEL 0.25

                float beyond(float2 p)
                {
                    float2 o = max(-p, p - work.xy);
                    return max(o.x, o.y);
                }

                float2 weights(float2 a, float2 c, float2 v, float t)
                {
                    float da = l1(forwardFlow.SampleLevel(lin, cellUv(a), 0).xy - v);
                    float dc = l1(backwardFlow.SampleLevel(lin, cellUv(c), 0).xy + v);
                    float rel = -0.5 / (1.0 + 0.2 * l1(v));
                    return float2(1 - t, t) * (exp(float2(da, dc) * rel) + 0.02);
                }

                [numthreads(8, 8, 1)]
                void CSPlan(uint3 id : SV_DispatchThreadID)
                {
                    float t = moment(id.z);
                    if (scene[uint2(0, 0)].x > 0.5)
                    {
                        planOut[id] = float4(0, 0, t < 0.5 ? 1 : 0, 0);
                        return;
                    }
                    float2 v = motion[id];
                    float2 x = (id.xy + 0.5) * 4.0;
                    float2 w = weights(x - t * v, x + (1 - t) * v, v, t);
                    float2 n[4], low = v, high = v;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        n[k] = motion[uint3(min(id.xy + uint2(k & 1, k >> 1), uint2(grid.xy) - 1), id.z)];
                        low = min(low, n[k]);
                        high = max(high, n[k]);
                    }
                    float detail = l1(high - low) > SPREAD_LIMIT + 0.05 * l1(v) ? 1 : 0;
                    bool careful = false;
                    x += 2.0;
                    [unroll] for (int m = 0; m < 4; m++)
                    {
                        float2 a = x - t * n[m], c = x + (1 - t) * n[m];
                        if (max(beyond(a), beyond(c)) > -2.5 && l1(n[m]) > 0.1) careful = true;
                        float4 h = max(held.GatherRed(lin, cellUv(a)), held.GatherRed(lin, cellUv(c)));
                        if (max(max(h.x, h.y), max(h.z, h.w)) > HOLD_LEVEL) careful = true;
                    }
                    float4 h = held.GatherRed(lin, cellUv(x));
                    if (max(max(h.x, h.y), max(h.z, h.w)) > HOLD_LEVEL) careful = true;
                    planOut[id] = float4(v, w.x / (w.x + w.y), careful ? 2 : detail);
                }

                bool fixedAt(float2 p)
                {
                    float3 d = abs(prevColor.SampleLevel(pnt, p * work.zw, 0).rgb - currColor.SampleLevel(pnt, p * work.zw, 0).rgb);
                    return max(d.r, max(d.g, d.b)) < 0.006;
                }

                float fixedAround(float2 p)
                {
                    float2 pixels;
                    currColor.GetDimensions(pixels.x, pixels.y);
                    float4 size = float4(pixels, 1 / pixels);
                    float4 near = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float2 at = (floor(p * size.xy) + int2(k & 1, k >> 1) * 2) * size.zw;
                        near = max(near, abs(prevColor.GatherGreen(lin, at) - currColor.GatherGreen(lin, at)) < 0.002);
                    }
                    return max(max(near.x, near.y), max(near.z, near.w));
                }

                float3 crossfade(float2 x, float t)
                {
                    return lerp(prevColor.SampleLevel(pnt, x * work.zw, 0).rgb, currColor.SampleLevel(pnt, x * work.zw, 0).rgb, t);
                }

                float3 blend(float2 x, float2 v, float share, float t, bool careful)
                {
                    float2 a = x - t * v, c = x + (1 - t) * v;
                    float2 w = float2(share, 1 - share);
                    [branch] if (careful)
                    {
                        w *= 1.0 - saturate(2 * float2(beyond(a), beyond(c)));
                        if (held.SampleLevel(lin, cellUv(a), 0) > HOLD_LEVEL && fixedAt(a)) w.x *= 0.001;
                        if (held.SampleLevel(lin, cellUv(c), 0) > HOLD_LEVEL && fixedAt(c)) w.y *= 0.001;
                        if (w.x + w.y < 0.002) return crossfade(x, t);
                        w /= w.x + w.y;
                    }
                    return prevColor.SampleLevel(lin, a * work.zw, 0).rgb * w.x + currColor.SampleLevel(lin, c * work.zw, 0).rgb * w.y;
                }

                float mismatch(float2 x, float2 v, float t)
                {
                    float2 a = x - t * v, c = x + (1 - t) * v;
                    if (max(beyond(a), beyond(c)) > 0)
                        return 0.06;
                    float3 s = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float2 o = (float2(k & 1, k >> 1) * 2 - 1) * 0.375;
                        s += abs(prevColor.SampleLevel(lin, (a + o) * work.zw, 0).rgb - currColor.SampleLevel(lin, (c + o) * work.zw, 0).rgb);
                    }
                    return dot(s, 1.0 / 12.0);
                }

                bool holds(float2 uv)
                {
                    return held.SampleLevel(lin, cellUv(uv * work.xy), 0) > HOLD_LEVEL && fixedAround(uv) > 0;
                }

                float3 generated(float2 uv, uint layer, bool moving)
                {
                    float t = moment(layer);
                    float2 x = uv * work.xy;
                    float2 cell = x * 0.25 - 0.5;
                    int2 base = int2(floor(cell));
                    float mode = plan.Load(int4(max(base, 0), layer, 0)).w;
                    [branch] if (mode == 0)
                    {
                        float3 p = plan.SampleLevel(lin, float3(cellUv(x), layer), 0).xyz;
                        return blend(x, p.xy, p.z, t, false);
                    }
                    [branch] if (!moving && mode > 1 && holds(uv))
                        return crossfade(x, t);
                    float2 f = cell - base;
                    float3 v[4], one = 0, two = 0, mean = 0;
                    float w[4], top = -1, far = -1, share = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        int2 o = int2(k & 1, k >> 1);
                        v[k] = plan.Load(int4(clamp(base + o, 0, int2(grid.xy) - 1), layer, 0)).xyz;
                        w[k] = (o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y);
                        mean += v[k] * w[k];
                        if (w[k] > top)
                        {
                            top = w[k];
                            one = v[k];
                        }
                    }
                    [unroll] for (int j = 0; j < 4; j++)
                    {
                        float d = l1(v[j].xy - one.xy);
                        if (d > far)
                        {
                            far = d;
                            two = v[j];
                        }
                    }
                    [branch] if (far < SPREAD_LIMIT + 0.05 * l1(mean.xy))
                        return blend(x, mean.xy, mean.z, t, mode > 1);
                    [unroll] for (int m = 0; m < 4; m++)
                        share += l1(v[m].xy - one.xy) < l1(v[m].xy - two.xy) ? w[m] : 0;
                    float2 q = float2(share + 0.02, 1.02 - share) * exp(-32.0 * float2(mismatch(x, one.xy, t), mismatch(x, two.xy, t)));
                    return (blend(x, one.xy, one.z, t, mode > 1) * q.x + blend(x, two.xy, two.z, t, mode > 1) * q.y) / (q.x + q.y);
                }

                float4 PSInterpolate(VSOut inp) : SV_Target
                {
                    return float4(generated(inp.uv, 0, false), 1);
                }

                float4 PSMerge(VSOut inp) : SV_Target
                {
                    [branch] if (holds(inp.uv))
                        return float4(crossfade(inp.uv * work.xy, args.z), args.y);
                    float3 sum = 0;
                    [loop] for (uint k = 0; k < uint(args.x); k++)
                    {
                        float3 c = generated(inp.uv, k, true);
                        sum += c * c;
                    }
                    return float4(sqrt(sum / args.x), args.y);
                }
                """;
    }
}
