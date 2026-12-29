namespace Voidstrap.Integrations.FrameWarp
{
    internal static class PaintShaders
    {
        public const string Source = """
            cbuffer Paint : register(b0)
            {
                float4 size;
                float4 placeNow;
                float4 placeThen;
                float4 view;
                float4 backX;
                float4 backY;
                float4 backZ;
                float4 slide;
                float4 turnThen;
                float4 stepThen;
                float4 edge;
                float4 cells;
                float4 beyond;
            };

            #define WIDEST 1.5
            #define USUAL 0.17

            SamplerState lin : register(s0);
            Texture2D<float4> now : register(t0);
            Texture2D<float4> then : register(t1);
            Texture2D<float> matteNow : register(t2);
            Texture2D<float> matteThen : register(t3);
            Texture2D<float2> nearNow : register(t4);
            Texture2D<float4> plate : register(t5);
            Texture2D<float4> fill : register(t6);
            Texture2D<float> around : register(t7);

            float4 VSMain(uint id : SV_VertexID) : SV_Position
            {
                float2 uv = float2((id << 1) & 2, id & 2);
                return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            }

            float3 rotated(float3 r, float3 w)
            {
                float a2 = dot(w, w), a = sqrt(a2);
                float s = a > 1e-3 ? sin(a) / a : 1 - a2 / 6;
                float c = a > 1e-3 ? (1 - cos(a)) / a2 : 0.5 - a2 / 24;
                float3 k = cross(w, r);
                return r + s * k + c * cross(w, k);
            }

            float3 picture(Texture2D<float4> image, float4 place, float2 p)
            {
                return image.SampleLevel(lin, (clamp(p, 0.5, size.xy - 0.5) + place.xy) * place.zw, 0).rgb;
            }

            float3 sharp(Texture2D<float4> image, float4 place, float2 p)
            {
                p = clamp(p, 0.5, size.xy - 0.5);
                float2 c = floor(p - 0.5) + 0.5, f = p - c;
                if (all(abs(f) < 0.002)) return image.SampleLevel(lin, (c + place.xy) * place.zw, 0).rgb;
                float2 w0 = f * (-0.5 + f * (1 - 0.5 * f)), w1 = 1 + f * f * (-2.5 + 1.5 * f);
                float2 w2 = f * (0.5 + f * (2 - 1.5 * f)), w3 = f * f * (-0.5 + 0.5 * f);
                float2 w12 = w1 + w2, t12 = c + w2 / w12, t0 = max(c - 1, 0.5), t3 = min(c + 2, size.xy - 0.5);
                float2 o = place.xy, k = place.zw;
                float3 r = image.SampleLevel(lin, (t12 + o) * k, 0).rgb * (w12.x * w12.y);
                r += image.SampleLevel(lin, (float2(t0.x, t12.y) + o) * k, 0).rgb * (w0.x * w12.y);
                r += image.SampleLevel(lin, (float2(t3.x, t12.y) + o) * k, 0).rgb * (w3.x * w12.y);
                r += image.SampleLevel(lin, (float2(t12.x, t0.y) + o) * k, 0).rgb * (w12.x * w0.y);
                r += image.SampleLevel(lin, (float2(t12.x, t3.y) + o) * k, 0).rgb * (w12.x * w3.y);
                return saturate(r / (w12.x * w12.y + (w0.x + w3.x) * w12.y + w12.x * (w0.y + w3.y)));
            }

            float visible(Texture2D<float> matte, float2 p)
            {
                float2 uv = p * size.zw, o = cells.zw;
                float a = max(matte.SampleLevel(lin, uv + o, 0), matte.SampleLevel(lin, uv - o, 0));
                float b = max(matte.SampleLevel(lin, uv + float2(o.x, -o.y), 0), matte.SampleLevel(lin, uv + float2(-o.x, o.y), 0));
                return 1 - smoothstep(0.05, 0.4, max(a, b));
            }

            float2 known(float2 at, float side)
            {
                return float2(around.SampleLevel(lin, float2(at.x, side), 0), around.SampleLevel(lin, float2(at.y, side + 0.25), 0)) * cells.zw * size.xy / 1.5;
            }

            float2 given(float2 over, float2 across)
            {
                return over <= 0 ? 1e6 : 1 / max(over, min(over * WIDEST, across * USUAL));
            }

            struct Layers
            {
                float4 world : SV_Target0;
                float4 front : SV_Target1;
            };

            Layers PSPaint(float4 pos : SV_Position)
            {
                float focal = view.x, share = view.y, margin = view.z;
                bool both = view.w > 0;
                float2 q = pos.xy - margin, middle = size.xy * 0.5;
                float2 u = (q - middle) / (focal * backX.w);
                float3 a = backX.xyz * u.x + backY.xyz * u.y + backZ.xyz;
                float2 along = saturate(q * size.zw), high = max(size.xy - q, 0) + 0.001, low = max(q, 0) + 0.001;
                low *= given(edge.xy - known(along.yx, 0.125), size.xy);
                high *= given(edge.zw - known(along.yx, 0.625), size.xy);
                float2 give = (1 - exp(-min(low, 30))) * (1 - exp(-min(high, 30)));
                float2 p = q;
                float near = 0;
                [unroll] for (int k = 0; k < 3; k++)
                {
                    near = nearNow.SampleLevel(lin, clamp(p, 0, size.xy) * cells.xy, 0).x;
                    float3 b = near * slide.xyz;
                    float mu = (1 + b.z) / max(a.z, 0.05);
                    p = q + give * (middle + focal * (mu * a.xy - b.xy) - q);
                }

                if (!all(isfinite(p))) p = q;
                float2 inner = min(p, size.xy - p);
                float seen = visible(matteNow, p) * saturate(min(inner.x, inner.y) * 0.25);
                if (!isfinite(seen)) seen = 0;
                float3 c = sharp(now, placeNow, p);
                float3 fallback = picture(now, placeNow, q);
                if (!all(isfinite(c))) c = fallback;
                float2 before = 0;
                float hidden = 1 - seen;
                if (both)
                {
                    float3 r = rotated(float3((p - middle) / focal, 1), turnThen.xyz) + near * stepThen.xyz;
                    before = middle + focal * (1 + turnThen.w) * r.xy / max(r.z, 0.05);
                    float saw = all(before > 0) && all(before < size.xy) ? visible(matteThen, before) : 0;
                    if (!isfinite(saw)) saw = 0;
                    if (saw > 0)
                    {
                        float3 old = picture(then, placeThen, before), off = abs(old - c);
                        if (all(isfinite(old)))
                        {
                            float alike = 1 - saturate(max(off.x, max(off.y, off.z)) * 12 - 0.4);
                            float mine = seen * lerp(share >= 0.5 ? 1 : 0.0001, max(share, 0.0001), alike), other = saw * lerp(share >= 0.5 ? 0.0001 : 1, max(1 - share, 0.0001), alike);
                            c = lerp(c, old, other / max(mine + other, 1e-6));
                            hidden *= 1 - saw;
                        }
                    }
                }
                if (hidden > 0)
                {
                    float2 uv = p * beyond.xy + beyond.zw;
                    float4 behind = plate.SampleLevel(lin, uv, 0), filled = fill.SampleLevel(lin, uv, 0);
                    float known = isfinite(behind.a) && all(isfinite(behind.rgb)) ? smoothstep(0.1, 0.2, behind.a) : 0;
                    float filledKnown = isfinite(filled.a) && all(isfinite(filled.rgb)) ? smoothstep(0.05, 0.2, filled.a) : 0;
                    float3 background = c;
                    if (filledKnown > 0) background = lerp(background, filled.rgb, filledKnown);
                    if (known > 0) background = lerp(background, behind.rgb / max(behind.a, 0.01), known);
                    c = lerp(c, background, hidden);
                }

                Layers o;
                o.world = all(isfinite(c)) ? float4(c, 1) : float4(0, 0, 0, 0);
                bool newer = !both || share >= 0.5;
                float2 at = clamp(pos.xy, 0.5, size.xy - 0.5);
                float front = newer ? matteNow.SampleLevel(lin, at * size.zw, 0) : matteThen.SampleLevel(lin, at * size.zw, 0);
                float3 own = newer ? picture(now, placeNow, at) : picture(then, placeThen, at);
                front = any(pos.xy < 0) || any(pos.xy > size.xy) ? 0 : smoothstep(0.25, 0.75, front);
                o.front = float4(own * front, front);
                return o;
            }
            """;
    }
}
