namespace Voidstrap.Integrations.FrameGeneration
{
    internal static class BlendShaders
    {
        public const string Blend =
            MotionShaders.Common
            + """
                #define SURE_ERROR 0.0244
                #define SURE_FLOW 3.9
                #define LEAST_SURE 0.001
                #define FIXED 1024.0
                #define FIXED_FLOW 64.0
                #define HOLE 0.0937
                #define EVEN_TRUST 4.8
                #define EVEN_LEAST 0.015
                #define PICK 0.00882
                #define PICK_LEAST 0.02
                #define PICK_EASE 0.5
                #define OWN_FLOW 25.6
                #define KEEP 0.32
                #define DRAG 0.98
                #define SAME 0.152
                #define FLOOR 0.009
                #define STILL 0.1176
                #define HELD 6.0
                #define STILL_LEAST 0.12
                #define STILL_FULL 0.3
                #define LIKE 0.6
                #define LIKE_SHARE 0.03
                #define SMEAR 1.04
                #define LITTLE 0.004
                #define LOST 3.0
                #define LOST_SHARE 0.1
                #define CUT 0.88
                #define HOLD_REACH 6
                #define HOLD_CONTRAST 0.15
                #define HOLD_CAMERA 0.2
                #define HOLD_RISE 0.25
                #define HOLD_FALL 0.0625

                Texture2D<float4> forwardFlow : register(t0);
                Texture2D<float4> backwardFlow : register(t1);

                float moment(uint k)
                {
                    return moments[k >> 2][k & 3];
                }

                float2 cellUv(float2 p)
                {
                    return p * 0.5 * grid.zw;
                }

                float2 flowAt(Texture2D<float4> flow, float2 p)
                {
                    return flow.SampleLevel(lin, cellUv(p), 0).xy;
                }

                RWTexture2D<float2> sceneOut : register(u0);

                [numthreads(1, 1, 1)]
                void CSScene(uint3 id : SV_DispatchThreadID)
                {
                    float2 sum = 0;
                    [loop] for (uint k = 0; k < 256; k++)
                    {
                        int2 cell = (uint2(k & 15, k >> 4) * 2 + 1) * uint2(grid.xy) / 32;
                        float2 b = backwardFlow[cell].xy, back = flowAt(forwardFlow, cell * 2 + 1 + b);
                        sum += float2(l1(b + back) > LOST + LOST_SHARE * l1(b) ? 1 : 0, l1(b) > 1 ? 1 : 0);
                    }
                    sceneOut[id.xy] = sum / 256.0;
                }

                Texture2D<float4> pastPicture : register(t2);
                Texture2D<float4> nextPicture : register(t3);
                Texture2D<float> oldHeld : register(t4);
                Texture2D<float2> scene : register(t5);
                RWTexture2D<float> heldOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSHold(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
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
                    [unroll] for (int i = 0; i < 4; i++)
                    {
                        float2 p = (id.xy + (int2(i & 1, i >> 1) + args.xy * 0.5 + 0.25) * 0.5) * 2.0;
                        float4 before = pastPicture.GatherGreen(lin, p * work.zw), after = nextPicture.GatherGreen(lin, p * work.zw);
                        float4 same = abs(before - after) < 0.002;
                        float moved = pastPicture.SampleLevel(lin, (p + around) * work.zw, 0).g;
                        still += dot(same, 1);
                        proof += dot(same * (abs(after - moved) > HOLD_CONTRAST), 1);
                    }
                    float old = oldHeld[id.xy];
                    bool known = moving > 0 && scene[uint2(0, 0)].y > HOLD_CAMERA;
                    heldOut[id.xy] = known && proof > 0 ? lerp(old, 1, HOLD_RISE) : still < 16 && moving > 0 ? lerp(old, 0, HOLD_FALL) : old;
                }

                RWTexture2DArray<int> sumOut : register(u0);

                void add(int2 q, uint layer, float2 v, float w, float share)
                {
                    if (any(q < 0) || any(q >= int2(grid.xy))) return;
                    int4 s = int4(round(float4(v * w * share * FIXED_FLOW, w * share * FIXED, share * FIXED)));
                    InterlockedAdd(sumOut[uint3(q, layer)], s.x);
                    InterlockedAdd(sumOut[uint3(q, layer + 1)], s.y);
                    InterlockedAdd(sumOut[uint3(q, layer + 2)], s.z);
                    InterlockedAdd(sumOut[uint3(q, layer + 3)], s.w);
                }

                void send(float2 cell, float3 f, float2 back, float share, uint layer)
                {
                    float apart = l1(f.xy + back) / (1 + 0.1 * l1(f.xy));
                    float w = exp(-f.z / SURE_ERROR - apart / SURE_FLOW) + LEAST_SURE;
                    float2 p = cell + f.xy * share * 0.5, r = p - floor(p);
                    int2 q = int2(floor(p));
                    add(q, layer, f.xy, w, (1 - r.x) * (1 - r.y));
                    add(q + int2(1, 0), layer, f.xy, w, r.x * (1 - r.y));
                    add(q + int2(0, 1), layer, f.xy, w, (1 - r.x) * r.y);
                    add(q + 1, layer, f.xy, w, r.x * r.y);
                }

                [numthreads(8, 8, 1)]
                void CSSend(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    float t = moment(id.z);
                    float2 x = id.xy * 2.0 + 1.0;
                    float3 f = forwardFlow[id.xy].xyz, b = backwardFlow[id.xy].xyz;
                    send(id.xy, f, flowAt(backwardFlow, x + f.xy), t, id.z * 8);
                    send(id.xy, b, flowAt(forwardFlow, x + b.xy), 1 - t, id.z * 8 + 4);
                }

                Texture2DArray<int> sums : register(t2);
                RWTexture2DArray<float4> fieldOut : register(u0);

                float4 landed(uint2 cell, uint layer, float2 other)
                {
                    float4 s = float4(sums[uint3(cell, layer)], sums[uint3(cell, layer + 1)], sums[uint3(cell, layer + 2)], sums[uint3(cell, layer + 3)]);
                    s /= float4(FIXED_FLOW, FIXED_FLOW, FIXED, FIXED);
                    float full = s.z > 0 ? saturate(s.w / HOLE) : 0;
                    return float4(lerp(other, s.xy / max(s.z, 1e-5), full), full * s.z / max(s.w, 0.001), 0);
                }

                [numthreads(8, 8, 1)]
                void CSLand(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    float t = moment(id.z);
                    float2 x = id.xy * 2.0 + 1.0, a = x, c = x;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        a = x - t * flowAt(forwardFlow, a);
                        c = x - (1 - t) * flowAt(backwardFlow, c);
                    }
                    fieldOut[uint3(id.xy, id.z * 2)] = landed(id.xy, id.z * 8, flowAt(forwardFlow, a));
                    fieldOut[uint3(id.xy, id.z * 2 + 1)] = landed(id.xy, id.z * 8 + 4, flowAt(backwardFlow, c)) * float4(-1, -1, 1, 1);
                }

                Texture2DArray<float4> field : register(t2);

                [numthreads(8, 8, 1)]
                void CSEven(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    float4 own = field[id], sum = 0;
                    float total = 0;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        float4 n = field[uint3(clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, int2(grid.xy) - 1), id.z)];
                        float w = (n.z + EVEN_LEAST) * (k == 4 ? 4 : (k & 1) ? 2 : 1);
                        sum += n * w;
                        total += w;
                    }
                    fieldOut[id] = lerp(sum / total, own, saturate(own.z * EVEN_TRUST));
                }

                Texture2D<float4> pastColor : register(t3);
                Texture2D<float4> nextColor : register(t4);
                Texture2D<float> held : register(t5);
                RWTexture2DArray<float4> judgedOut : register(u0);
                RWTexture2DArray<float4> pathOut : register(u1);

                float differ(float2 a, float2 c)
                {
                    return dot(abs(pastColor.SampleLevel(lin, a * work.zw, 0).rgb - nextColor.SampleLevel(lin, c * work.zw, 0).rgb), 1.0 / 3);
                }

                float3 choose(float2 x, float t, uint layer)
                {
                    float2 cell = x * 0.5 - 0.5, base = floor(cell), f = cell - base;
                    float3 v[4], sum = 0;
                    float apart[4], least = 1, total = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        v[k] = field[uint3(clamp(int2(base) + int2(k & 1, k >> 1), 0, int2(grid.xy) - 1), layer)].xyz;
                        apart[k] = differ(x - t * v[k].xy, x + (1 - t) * v[k].xy);
                        least = min(least, apart[k]);
                    }
                    [unroll] for (int m = 0; m < 4; m++)
                    {
                        float near = ((m & 1) ? f.x : 1 - f.x) * ((m >> 1) ? f.y : 1 - f.y) + PICK_LEAST;
                        float w = near * (v[m].z + PICK_LEAST) * exp((least - apart[m]) / (PICK + PICK_EASE * least));
                        sum += v[m] * w;
                        total += w;
                    }
                    return sum / total;
                }

                float reaches(Texture2D<float4> flow, float2 p, float2 v, float ease)
                {
                    float kept = all(p > 0) && all(p < work.xy) ? 1 - DRAG * held.SampleLevel(lin, cellUv(p), 0) : 0;
                    return exp(-l1(flowAt(flow, p) - v) * ease) * kept + KEEP;
                }

                float2 judge(float2 x, float2 v, float t)
                {
                    float2 a = x - t * v, c = x + (1 - t) * v;
                    float ease = 1 / (OWN_FLOW * (1 + 0.1 * l1(v)));
                    float2 w = float2((1 - t) * reaches(forwardFlow, a, v, ease), t * reaches(backwardFlow, c, -v, ease));
                    return float2(w.x / (w.x + w.y), differ(a, c));
                }

                [numthreads(8, 8, 1)]
                void CSJudge(uint3 id : SV_DispatchThreadID)
                {
                    float t = moment(id.z);
                    float2 x = id.xy + 0.5;
                    float3 one = choose(x, t, id.z * 2), two = choose(x, t, id.z * 2 + 1);
                    float2 first = judge(x, one.xy, t), second = judge(x, two.xy, t);
                    float still = dot(abs(pastColor[id.xy].rgb - nextColor[id.xy].rgb), 1.0 / 3);
                    judgedOut[uint3(id.xy, id.z * 2)] = float4(first.x, second.x, one.z, two.z);
                    judgedOut[uint3(id.xy, id.z * 2 + 1)] = float4(first.y, second.y, still, held.SampleLevel(lin, cellUv(x), 0));
                    pathOut[id] = float4(one.xy, two.xy);
                }

                Texture2DArray<float4> judged : register(t2);
                Texture2DArray<float4> chosen : register(t3);
                RWTexture2DArray<unorm float4> shareOut : register(u1);

                [numthreads(8, 8, 1)]
                void CSShare(uint3 id : SV_DispatchThreadID)
                {
                    float t = moment(id.z);
                    float2 uv = (id.xy + 0.5) * work.zw;
                    float4 e = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                        e += judged.SampleLevel(lin, float3(uv + (float2(k & 1, k >> 1) - 0.5) * SMEAR * work.zw, id.z * 2 + 1), 0) * 0.25;
                    float4 c = judged[uint3(id.xy, id.z * 2)], path = chosen[id];
                    float3 w = float3(c.zw + LEAST_SURE, STILL + HELD * e.w) * exp(-e.xyz / SAME) + float3(FLOOR, FLOOR, 0);
                    w /= w.x + w.y + w.z;
                    float still = w.z * smoothstep(STILL_LEAST, STILL_FULL, w.z);
                    float4 share = float4(w.x * c.x, w.x * (1 - c.x), w.y * c.y, w.y * (1 - c.y)) * ((1 - still) / max(w.x + w.y, 1e-4));
                    if (l1(path.xy - path.zw) < LIKE + LIKE_SHARE * l1(path.xy))
                    {
                        float2 both = share.xy + share.zw;
                        path.xy = lerp(path.xy, path.zw, (share.z + share.w) / max(both.x + both.y, 1e-4));
                        path.zw = path.xy;
                        share = float4(both, 0, 0);
                    }
                    if (scene[uint2(0, 0)].x > CUT)
                    {
                        path = 0;
                        still = 0;
                        share = t < 0.5 ? float4(1, 0, 0, 0) : float4(0, 1, 0, 0);
                    }
                    fieldOut[id] = path;
                    shareOut[uint3(id.xy, id.z * 2)] = share;
                    shareOut[uint3(id.xy, id.z * 2 + 1)] = float4(still, 0, 0, 0);
                }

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

                Texture2D<float4> past : register(t0);
                Texture2D<float4> next : register(t1);
                Texture2DArray<float4> paths : register(t2);
                Texture2DArray<float4> shares : register(t3);

                struct Mix
                {
                    float4 path;
                    float4 share;
                    float still;
                };

                Mix mixAt(float2 uv, uint layer)
                {
                    Mix m;
                    m.path = paths.SampleLevel(lin, float3(uv, layer), 0);
                    m.share = shares.SampleLevel(lin, float3(uv, layer * 2), 0);
                    m.still = shares.SampleLevel(lin, float3(uv, layer * 2 + 1), 0).x;
                    return m;
                }

                float3 generated(float2 uv, Mix m, float t)
                {
                    float2 from = m.path.xy * work.zw, other = m.path.zw * work.zw;
                    float3 c = past.SampleLevel(lin, uv - t * from, 0).rgb * m.share.x + next.SampleLevel(lin, uv + (1 - t) * from, 0).rgb * m.share.y;
                    [branch] if (m.share.z + m.share.w > LITTLE)
                        c += past.SampleLevel(lin, uv - t * other, 0).rgb * m.share.z + next.SampleLevel(lin, uv + (1 - t) * other, 0).rgb * m.share.w;
                    [branch] if (m.still > LITTLE)
                        c += lerp(past.SampleLevel(lin, uv, 0).rgb, next.SampleLevel(lin, uv, 0).rgb, t) * m.still;
                    return c / max(dot(m.share, 1) + m.still, 0.01);
                }

                float4 PSBlend(VSOut inp) : SV_Target
                {
                    return float4(generated(inp.uv, mixAt(inp.uv, 0), moment(0)), 1);
                }

                float4 PSMerge(VSOut inp) : SV_Target
                {
                    uint count = uint(args.x), keys = uint(args.z), k = 0;
                    float3 sum = 0;
                    [loop] for (uint layer = 0; layer < keys; layer++)
                    {
                        Mix m = mixAt(inp.uv, layer);
                        uint until = (layer + 1) * count / keys;
                        [loop] for (; k < until; k++)
                        {
                            float3 c = generated(inp.uv, m, moment(k));
                            sum += c * c;
                        }
                    }
                    return float4(sqrt(sum / args.x), args.y);
                }
                """;
    }
}
