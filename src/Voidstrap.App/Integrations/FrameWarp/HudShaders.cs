namespace Voidstrap.Integrations.FrameWarp
{
    internal static class HudShaders
    {
        public const string Source =
            WarpShaders.Common
            + """
                #define MEMORY 90
                #define GRAIN 0.0004
                #define SOFT 0.006
                #define LEAST 0.003
                #define PLAIN 150
                #define KEPT 0.25
                #define FAINT 0.6
                #define STALE 0.2
                #define CALM 0.05
                #define TOLERANCE 0.03
                #define UNSURE 0.1
                #define SHARE 25
                #define VAGUE 0.05
                #define ODD 0.06
                #define ALIKE 0.015
                #define SURE 4
                #define PROVEN 12
                #define FADE 0.03
                #define FADING 0.1
                #define LEAK 0.05
                #define WASTE 3
                #define SAME 0.01
                #define WAKE 0.015
                #define BLOCK 8
                #define TRIES 4

                cbuffer Hud : register(b2)
                {
                    float4 shape;
                    float4 place;
                    float4 finer;
                };

                struct Learned
                {
                    uint3 middle;
                    uint3 rest;
                };

                Texture2D<float4> shown : register(t0);
                Texture2D<float4> plateThen : register(t1);
                Texture2D<float2> nearCells : register(t2);
                Texture2D<float4> fitNow : register(t3);
                Texture2D<float4> lowPlate : register(t4);
                Texture2D<float4> highPlate : register(t5);
                Texture2D<float4> cleanThen : register(t6);
                Texture2D<float2> enclosed : register(t7);
                RWStructuredBuffer<Learned> learned : register(u0);
                RWTexture2D<unorm float4> cleanOut : register(u1);
                RWTexture2D<unorm float> openOut : register(u2);
                RWTexture2D<uint> awake : register(u3);
                groupshared uint stir;

                uint pair(float2 v)
                {
                    uint2 k = uint2(saturate(v) * 65535 + 0.5);
                    return k.x | k.y << 16;
                }

                float2 unpair(uint k)
                {
                    return float2(k & 65535, k >> 16) / 65535;
                }

                uint halves(float2 v)
                {
                    return f32tof16(v.x) | f32tof16(v.y) << 16;
                }

                float2 unhalved(uint k)
                {
                    return float2(f16tof32(k), f16tof32(k >> 16));
                }

                uint slot(uint2 at)
                {
                    uint2 block = at / BLOCK, inside = at % BLOCK;
                    return (block.y * uint(place.z) + block.x) * BLOCK * BLOCK + inside.y * BLOCK + inside.x;
                }

                float most(float3 v)
                {
                    return max(v.x, max(v.y, v.z));
                }

                struct Sums
                {
                    float3 world, seen;
                    float count, lead, spread, both, doubt;
                };

                Sums unpacked(Learned l)
                {
                    float2 a = unpair(l.middle.x), b = unpair(l.middle.y), c = unpair(l.middle.z), d = unpair(l.rest.x);
                    float4 e = sound(float4(unhalved(l.rest.y), unhalved(l.rest.z)));
                    Sums s;
                    s.world = float3(a, b.x);
                    s.seen = float3(b.y, c);
                    s.count = d.x * 128;
                    s.lead = d.y * 16;
                    s.spread = e.x;
                    s.both = e.y;
                    s.doubt = e.z;
                    return s;
                }

                Learned packed(Sums s)
                {
                    Learned l;
                    l.middle = uint3(pair(s.world.xy), pair(float2(s.world.z, s.seen.x)), pair(s.seen.yz));
                    l.rest = uint3(pair(float2(s.count / 128, s.lead / 16)), halves(float2(s.spread, s.both)), halves(float2(s.doubt, 0)));
                    return l;
                }

                float4 solved(Sums s)
                {
                    float3 top = min(s.seen / max(s.world, 0.02), (1 - s.seen) / max(1 - s.world, 0.02));
                    float soft = SOFT / max(s.count, 0.2) + LEAST;
                    float through = saturate((s.both + soft * saturate(min(top.x, min(top.y, top.z)))) / (s.spread + soft));
                    if (through < 0.06) through = 0;
                    return float4(clamp(s.seen - through * s.world, 0, 1 - through), through);
                }

                float3 outside(float4 sign_, float3 c, float3 low, float3 high)
                {
                    return max(max(sign_.rgb + sign_.a * low - c, c - sign_.rgb - sign_.a * high), 0);
                }

                float bodily(float2 p)
                {
                    float2 from = (p - full.xy * 0.5) * full.w - float2(0, 0.08);
                    return dot(orbit.xyz, orbit.xyz) > 0.01 ? 1 - smoothstep(0.8, 1.1, length(from / float2(0.26, 0.34))) : 0;
                }

                float3 seen(uint2 at)
                {
                    return shown.SampleLevel(lin, ((at + 0.5) * finer.x + place.xy) * finer.zw, 0).rgb;
                }

                [numthreads(BLOCK, BLOCK, 1)]
                void CSLearn(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
                {
                    static const int2 ways[4] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
                    if (thread == 0) stir = 0;
                    GroupMemoryBarrierWithGroupSync();
                    bool rested = awake[group.xy] == 0, idle = true;
                    uint own = slot(id.xy);
                    [branch] if (all(id.xy < uint2(shape.xy)))
                    {
                        float3 c = seen(id.xy);
                        float2 p = (id.xy + 0.5) * shape.zw * full.xy;
                        float2 q = placedFull(p, fitNow[uint2(0, 0)], fitNow[uint2(1, 0)].xyz, nearCells.SampleLevel(lin, cellUvFull(p), 0).x);
                        float2 uv = (q + beyond.xy) * beyond.zw, at = q * full.zw;
                        float4 behind = sound(plateThen.SampleLevel(lin, uv, 0)), low = lowPlate.SampleLevel(lin, at, 0), high = highPlate.SampleLevel(lin, at, 0);
                        float3 w = saturate(lerp((low.rgb + high.rgb) * 0.5, behind.rgb / max(behind.a, 0.01), smoothstep(0.1, 0.4, behind.a)));
                        if (any(at < 0) || any(at > 1))
                        {
                            low = float4(w - TOLERANCE, behind.a);
                            high = float4(w + TOLERANCE, 1);
                        }
                        float3 awayWorld = outside(float4(0, 0, 0, 1), c, low.rgb, high.rgb);
                        float4 g = float4(0, 0, 0, 1);
                        float offWorld = most(awayWorld), belief = 0, through = 1, open = 1, vague = 0;
                        idle = rested && offWorld < WAKE;
                        [branch] if (!idle)
                        {
                            Sums s = (Sums)0;
                            [branch] if (!rested) s = unpacked(learned[own]);
                            bool held = s.lead >= SURE;
                            float2 panel = enclosed.SampleLevel(lin, p * full.zw, 0);
                            float body = bodily(p);
                            [branch] if (panel.y < 0.3 && all(at > 0) && all(at < 1))
                            {
                                float3 lower = low.rgb, higher = high.rgb;
                                [unroll] for (int k = 0; k < 4; k++)
                                {
                                    lower = min(lower, lowPlate.SampleLevel(lin, at + ways[k] * full.zw, 0).rgb);
                                    higher = max(higher, highPlate.SampleLevel(lin, at + ways[k] * full.zw, 0).rgb);
                                }
                                awayWorld = outside(float4(0, 0, 0, 1), c, lower, higher);
                                offWorld = most(awayWorld);
                            }

                            float known = all(uv > 0) && all(uv < 1) ? min(low.a, behind.a) : 0, trust = smoothstep(0.1, KEPT, known) * lerp(held ? FAINT : STALE, 1, saturate((known - KEPT) / (1 - KEPT)));
                            float moved = length((q - p) * shape.xy * full.zw), span = most(high.rgb - low.rgb);
                            float sure = trust * fairness(fitNow[uint2(2, 0)].x) * saturate(moved * 0.5 - 0.5);
                            g = solved(s);
                            float3 awaySign = outside(g, c, low.rgb, high.rgb);
                            float calm = max(body, saturate(1 - panel.y * 3) * smoothstep(0.5, 0.3, g.a));
                            float offSign = s.count > 0 ? most(awaySign) : 1;
                            float solid = smoothstep(SURE, SURE * 2, s.lead) * smoothstep(0.4, 0.15, g.a), firm = max(sure, solid);
                            uint round = uint(place.w);
                            [branch] if (calm < 0.5 && (!held || s.doubt > 0.4) && offWorld > ODD && offSign > ODD)
                            {
                                [loop] for (uint k = 0; k < TRIES; k++)
                                {
                                    int2 n = int2(id.xy) + ways[(round / 5 + round + k) % 4] * (1 << ((round + k * 2) % 5));
                                    [branch] if (all(n >= 0) && all(n < int2(shape.xy)) && awake[uint2(n) / BLOCK] > 0)
                                    {
                                        Sums other = unpacked(learned[slot(n)]);
                                        float4 o = solved(other);
                                        float3 awayOther = outside(o, c, low.rgb, high.rgb);
                                        if (other.lead > SURE * 1.5 && other.doubt < 0.3 && most(awayOther) < ALIKE)
                                        {
                                            s = other;
                                            s.count = min(s.count, 6);
                                            s.doubt = 0;
                                            s.lead = SURE * 1.5;
                                            g = o;
                                            awaySign = awayOther;
                                            offSign = most(awayOther);
                                            break;
                                        }
                                    }
                                }
                            }

                            held = s.lead >= SURE;
                            [branch] if (held && panel.y < 0.3)
                            {
                                uint2 n = clamp(int2(id.xy) + ways[(round / 4 + round) % 4] * (1 << (round % 4)), 0, int2(shape.xy) - 1);
                                if (awake[n / BLOCK] == 0 || unpacked(learned[slot(n)]).lead < 1) s.lead -= WASTE * sure * saturate(2 - most(abs(seen(n) - c)) / SAME);
                            }

                            float wrongSign = saturate((offSign - ODD) / ODD), wrongWorld = saturate((offWorld - ODD) / ODD);
                            float gain = s.count > 0 ? (dot(awayWorld, awayWorld) - dot(awaySign, awaySign)) / (2 * GRAIN) : 0;
                            float visible = smoothstep(ALIKE, ODD, most(abs(g.rgb + (g.a - 1) * w)));
                            gain = clamp(gain - lerp(FADE, FADING, g.a) * visible, -SURE, SURE * 0.75);
                            s.lead = clamp(s.lead + sure * (gain > 0 ? gain * lerp(1, CALM, calm) : gain), 0, calm > 0.5 && offSign > ALIKE ? 0 : PROVEN);
                            float odd = held ? wrongSign * firm : wrongWorld * wrongSign * sure;
                            s.doubt = lerp(s.doubt, held ? wrongSign : wrongWorld, (held ? 0.5 : 0.25) * firm);
                            if (odd > 0.3 && (!held || s.doubt > 0.6)) s.count = 0;
                            float weight = sure * max(1 / (1 + span * span * PLAIN), s.count > 0 ? 0 : 0.5) * (held && s.doubt < 0.6 ? 1 - odd : 1);
                            if (weight > 0.01)
                            {
                                bool first = s.count <= 0;
                                float share = weight / (s.count + weight);
                                float3 dw = first ? w : w - s.world, dc = first ? c : c - s.seen;
                                s.world = (first ? 0 : s.world) + share * dw;
                                s.seen = (first ? 0 : s.seen) + share * dc;
                                s.spread = first ? 0 : (1 - share) * (s.spread + share * dot(dw, dw));
                                s.both = first ? 0 : (1 - share) * (s.both + share * dot(dw, dc));
                                s.count = min(s.count + weight, MEMORY);
                            }
                            learned[own] = packed(s);
                            if (s.lead > 0 || s.doubt > 0.02 || offWorld > WAKE) InterlockedOr(stir, 1);

                            g = solved(s);
                            belief = smoothstep(SURE * 0.75, SURE * 1.25, s.lead);
                            [branch] if (wrongSign > 0.5)
                            {
                                if (offWorld < ODD && trust > 0.3) belief = 0;
                                else if (belief > 0.3 && g.a < 0.25) g = float4(c, 0);
                                else if (!held && body < 0.5 && wrongWorld > 0.5 && trust > 0.1 && s.doubt < 0.8)
                                {
                                    float beside = 1;
                                    [unroll] for (int k = 0; k < 8; k++) beside = min(beside, cleanThen[clamp(int2(id.xy) + ways[k & 3] * (k < 4 ? 3 : 7), 0, int2(shape.xy) - 1) * int(finer.x)].a);
                                    if (beside < 0.5)
                                    {
                                        g = float4(c, 0);
                                        belief = 1;
                                    }
                                }
                            }

                            panel.x *= smoothstep(0.1, 0.35, s.doubt) * (1 - body);
                            if (panel.x > belief)
                            {
                                g = float4(lerp(c, g.rgb, belief / panel.x), g.a * belief / panel.x);
                                belief = panel.x;
                            }

                            through = lerp(1, g.a, belief);
                            float3 apart = w - s.world;
                            vague = (VAGUE + dot(apart, apart) * GRAIN / (s.count * s.spread + GRAIN / UNSURE) * SHARE) * saturate(trust * 4) + 0.00001;
                            open = through * (held ? 1 : min(1 - wrongWorld * saturate(trust * 4) * (1 - LEAK), 1 - smoothstep(1, 3.5, s.lead)));
                        }

                        openOut[id.xy] = open;
                        [loop] for (uint k = 0; k < uint(finer.y); k++)
                        {
                            uint2 to = id.xy * uint(finer.x) + uint2(k & 1, k >> 1);
                            float3 own_ = shown[to + uint2(place.xy)].rgb, bare = own_;
                            [branch] if (belief > 0)
                            {
                                float3 raw = (own_ - g.rgb) / max(g.a, 0.02);
                                float clear = g.a * g.a / (g.a * g.a + vague) * (1 - smoothstep(0.02, 0.1, most(max(raw - 1, -raw))) * saturate(vague * 1000));
                                bare = lerp(own_, lerp(w, saturate(raw), clear), belief);
                                if (through > 0.02) bare = clamp(bare, saturate((own_ - 1 + through) / through), saturate(own_ / through));
                            }
                            cleanOut[to] = float4(bare, through);
                        }
                    }

                    GroupMemoryBarrierWithGroupSync();
                    if (rested && idle && stir > 0) learned[own] = (Learned)0;
                    if (thread == 0) awake[group.xy] = stir;
                }

                Texture2D<float2> found : register(t0);
                Texture2D<float4> cleanNow : register(t1);
                RWTexture2D<float2> leftOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSLeft(uint3 id : SV_DispatchThreadID)
                {
                    float2 p = id.xy + 0.5, from = (p - full.xy * 0.5) * full.w;
                    float held = dot(orbit.xyz, orbit.xyz) > 0.01 ? 0 : smoothstep(-0.1, 0, from.y) * (1 - smoothstep(0.65, 0.8, abs(from.x)));
                    leftOut[id.xy] = found[id.xy] * max(bodily(p), held) * smoothstep(0.85, 0.97, cleanNow.SampleLevel(lin, p * full.zw, 0).a);
                }

                Texture2D<float> openNow : register(t1);

                float4 VSMain(uint id : SV_VertexID) : SV_Position
                {
                    float2 uv = float2((id << 1) & 2, id & 2);
                    return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
                }

                float4 PSSettle(float4 pos : SV_Position) : SV_Target
                {
                    float2 step = shape.xy * full.zw, corner = (pos.xy - 0.5) * step;
                    int2 taps = max((int2)ceil(step * 0.5 - 0.01), 1);
                    step /= taps;
                    float4 sum = 0;
                    [loop] for (int k = 0; k < taps.x * taps.y; k++)
                    {
                        float2 uv = (corner + (float2(k % taps.x, k / taps.x) + 0.5) * step) * shape.zw;
                        sum += float4(shown.SampleLevel(lin, uv, 0).rgb, openNow.SampleLevel(lin, uv, 0));
                    }
                    return sum / (taps.x * taps.y);
                }
                """;
    }
}
