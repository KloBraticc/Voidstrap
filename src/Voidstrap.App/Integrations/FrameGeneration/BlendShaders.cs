namespace Voidstrap.Integrations.FrameGeneration
{
    internal static class BlendShaders
    {
        public const string Blend =
            MotionShaders.Common
            + """
                #define KEEP 0.1
                #define DRAG 0.98
                #define OWN_FLOW 25.6
                #define SAME 0.152
                #define FLOOR 0.009
                #define STILL 0.1176
                #define HELD 6.0
                #define STILL_LEAST 0.12
                #define STILL_FULL 0.3
                #define LIKE 0.6
                #define LIKE_SHARE 0.03
                #define LITTLE 0.012
                #define LOST_ERROR 0.05
                #define CUT 0.3
                #define HOLD_REACH 6
                #define HOLD_CONTRAST 0.15
                #define HOLD_CAMERA 0.2
                #define HOLD_RISE 0.25
                #define HOLD_FALL 0.0625

                #define BACK 0
                #define AHEAD 1

                Texture2DArray<float4> flow : register(t0);

                float moment(uint k)
                {
                    return moments[k >> 2][k & 3];
                }

                float2 flowAt(float2 p, uint way)
                {
                    return flow.SampleLevel(lin, float3(p * 0.5 * grid.zw, way), 0).xy;
                }

                RWTexture2D<float2> sceneOut : register(u0);

                [numthreads(1, 1, 1)]
                void CSScene(uint3 id : SV_DispatchThreadID)
                {
                    float2 sum = 0;
                    [loop] for (uint k = 0; k < 256; k++)
                    {
                        float4 f = flow[uint3((uint2(k & 15, k >> 4) * 2 + 1) * uint2(grid.xy) / 32, BACK)];
                        sum += float2(f.z > LOST_ERROR ? 1 : 0, l1(f.xy) > 1 ? 1 : 0);
                    }
                    sceneOut[id.xy] = sum / 256.0;
                }

                Texture2D<float4> pastPicture : register(t1);
                Texture2D<float4> nextPicture : register(t2);
                Texture2D<float> oldHeld : register(t3);
                Texture2D<float2> scene : register(t4);
                RWTexture2D<float> heldOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSHold(uint3 id : SV_DispatchThreadID)
                {
                    if (any(id.xy >= uint2(grid.xy))) return;
                    float2 near[9], around = 0;
                    float least = 1e9, moving = 0;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        near[k] = flow[uint3(clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1) * HOLD_REACH, 0, int2(grid.xy) - 1), BACK)].xy;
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

                Texture2D<float4> pastColor : register(t1);
                Texture2D<float4> nextColor : register(t2);
                Texture2D<float> held : register(t3);
                RWTexture2DArray<float4> pathOut : register(u0);
                RWTexture2DArray<unorm float4> shareOut : register(u1);

                float reaches(float2 p, float2 v, uint way, float ease)
                {
                    float kept = all(p > 0) && all(p < work.xy) ? 1 - DRAG * held.SampleLevel(lin, p * 0.5 * grid.zw, 0) : 0;
                    return exp(-l1(flowAt(p, way) - v) * ease) * kept + KEEP;
                }

                float3 judge(float2 x, float2 v, float t)
                {
                    float2 a = x - t * v, c = x + (1 - t) * v;
                    float ease = 1 / (OWN_FLOW * (1 + 0.1 * l1(v)));
                    float past = (1 - t) * reaches(a, v, AHEAD, ease), next = t * reaches(c, -v, BACK, ease);
                    float apart = dot(abs(pastColor.SampleLevel(lin, a * work.zw, 0).rgb - nextColor.SampleLevel(lin, c * work.zw, 0).rgb), 1.0 / 3);
                    return float3(past / (past + next), apart, past + next);
                }

                [numthreads(8, 8, 1)]
                void CSPath(uint3 id : SV_DispatchThreadID)
                {
                    float t = moment(id.z);
                    float2 x = id.xy + 0.5, a = x, c = x;
                    [unroll] for (int k = 0; k < 2; k++)
                    {
                        a = x - t * flowAt(a, AHEAD);
                        c = x - (1 - t) * flowAt(c, BACK);
                    }
                    float2 one = flowAt(a, AHEAD), two = -flowAt(c, BACK);
                    float3 first = judge(x, one, t), second = judge(x, two, t);
                    float same = dot(abs(pastColor[id.xy].rgb - nextColor[id.xy].rgb), 1.0 / 3);
                    float3 w = float3(first.z, second.z, STILL + HELD * held.SampleLevel(lin, x * 0.5 * grid.zw, 0)) * exp(-float3(first.y, second.y, same) / SAME) + float3(FLOOR, FLOOR, 0);
                    w /= w.x + w.y + w.z;
                    float still = w.z * smoothstep(STILL_LEAST, STILL_FULL, w.z);
                    float2 both = w.xy * ((1 - still) / max(w.x + w.y, 1e-4));
                    float4 share = float4(both.x * first.x, both.x * (1 - first.x), both.y * second.x, both.y * (1 - second.x)), path = float4(one, two);
                    if (l1(one - two) < LIKE + LIKE_SHARE * l1(one))
                    {
                        path = lerp(one, two, both.y / max(both.x + both.y, 1e-4)).xyxy;
                        share = float4(share.xy + share.zw, 0, 0);
                    }
                    if (scene[uint2(0, 0)].x > CUT)
                    {
                        path = 0;
                        share = t < 0.5 ? float4(1, 0, 0, 0) : float4(0, 1, 0, 0);
                    }
                    pathOut[id] = path;
                    shareOut[id] = share;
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

                float3 generated(float2 uv, float4 path, float4 share, float t)
                {
                    path *= work.zwzw;
                    float3 c = past.SampleLevel(lin, uv - t * path.xy, 0).rgb * share.x + next.SampleLevel(lin, uv + (1 - t) * path.xy, 0).rgb * share.y;
                    float total = dot(share, 1), still = 1 - total;
                    [branch] if (share.z + share.w > LITTLE)
                        c += past.SampleLevel(lin, uv - t * path.zw, 0).rgb * share.z + next.SampleLevel(lin, uv + (1 - t) * path.zw, 0).rgb * share.w;
                    [branch] if (still > LITTLE)
                    {
                        c += lerp(past.SampleLevel(lin, uv, 0).rgb, next.SampleLevel(lin, uv, 0).rgb, t) * still;
                        total = 1;
                    }
                    return c / max(total, 0.01);
                }

                float4 PSBlend(VSOut inp) : SV_Target
                {
                    float3 at = float3(inp.uv, 0);
                    return float4(generated(inp.uv, paths.SampleLevel(lin, at, 0), shares.SampleLevel(lin, at, 0), moment(0)), 1);
                }

                float4 PSMerge(VSOut inp) : SV_Target
                {
                    uint count = uint(args.x), keys = uint(args.z), k = 0;
                    float3 sum = 0;
                    [loop] for (uint layer = 0; layer < keys; layer++)
                    {
                        float3 at = float3(inp.uv, layer);
                        float4 path = paths.SampleLevel(lin, at, 0), share = shares.SampleLevel(lin, at, 0);
                        uint until = (layer + 1) * count / keys;
                        [loop] for (; k < until; k++)
                        {
                            float3 c = generated(inp.uv, path, share, moment(k));
                            sum += c * c;
                        }
                    }
                    return float4(sqrt(sum / args.x), args.y);
                }
                """;
    }
}
