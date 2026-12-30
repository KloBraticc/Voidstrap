namespace Voidstrap.Integrations.FrameWarp
{
    internal static class PaintShaders
    {
        public const string Source = """
            cbuffer Paint : register(b0)
            {
                float4 size;
                float4 place;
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
                float4 lagX;
                float4 lagY;
                float4 lagZ;
                float4 lagSlide;
                float4 lagEdge;
            };

            #define WIDEST 1.5
            #define USUAL 0.17
            #define BENT 0.03
            #define VEILED 0.03
            #define RIM 0.03
            #define EDGE 0.96
            #define SOFTER 0.5
            #define SOFTEST 0.12

            SamplerState lin : register(s0);
            Texture2D<float4> now : register(t0);
            Texture2D<float4> then : register(t1);
            Texture2D<float2> matteNow : register(t2);
            Texture2D<float2> matteThen : register(t3);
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

            float visible(Texture2D<float2> matte, float2 p)
            {
                float2 uv = p * size.zw, o = cells.zw;
                float a = max(matte.SampleLevel(lin, uv + o, 0).y, matte.SampleLevel(lin, uv - o, 0).y);
                float b = max(matte.SampleLevel(lin, uv + float2(o.x, -o.y), 0).y, matte.SampleLevel(lin, uv + float2(-o.x, o.y), 0).y);
                return 1 - smoothstep(0.05, 0.4, max(a, b));
            }

            float2 known(float2 at, float side)
            {
                return float2(around.SampleLevel(lin, float2(at.x, side), 0), around.SampleLevel(lin, float2(at.y, side + 0.25), 0)) * cells.zw * size.xy / 1.5;
            }

            float3 seenBefore(float2 u, float near)
            {
                return lagX.xyz * u.x + lagY.xyz * u.y + lagZ.xyz + near * lagSlide.xyz;
            }

            float4 continued(float2 p, float2 middle, float far)
            {
                float2 away = (p - middle) / middle, reach = abs(away);
                float2 e = middle + (p - middle) * EDGE / max(max(reach.x, reach.y), 1);
                float2 along = (reach.x > reach.y ? float2(0, 1) : float2(1, 0)) * (min(far * SOFTER, SOFTEST * size.y) + 2);
                float4 sum = 0;
                [unroll] for (int k = -4; k <= 4; k++)
                {
                    float4 c = fill.SampleLevel(lin, clamp(e + along * k * 0.5, 2, size.xy - 2) * beyond.xy + beyond.zw, 0);
                    if (all(isfinite(c))) sum += float4(c.rgb * c.a, c.a) * (5 - abs(k));
                }
                return sum.a > 0.5 ? float4(sum.rgb / sum.a, 1) : 0;
            }

            float2 given(float2 over, float2 across)
            {
                return over <= 0 ? 1e6 : 1 / max(over, min(over * WIDEST, across * USUAL));
            }

            float4 PSPaint(float4 pos : SV_Position) : SV_Target
            {
                float focal = view.x, share = view.y, margin = view.z;
                bool both = view.w > 0, late = lagX.w > 0;
                float2 q = pos.xy - margin, middle = size.xy * 0.5;
                float2 u = (q - middle) / (focal * backX.w);
                float3 a = backX.xyz * u.x + backY.xyz * u.y + backZ.xyz;
                float2 along = saturate(q * size.zw), high = max(size.xy - q, 0) + 0.001, low = max(q, 0) + 0.001;
                float2 behindLow = known(along.yx, 0.125), behindHigh = known(along.yx, 0.625);
                float2 p = q, held = q;
                float near = 0, own = 0;
                [unroll] for (int k = 0; k < 3; k++)
                {
                    float deep = 1;
                    [branch] if (late)
                    {
                        float3 v = seenBefore((p - middle) / focal, near);
                        deep = max(v.z, 0.05);
                        held = middle + focal * v.xy / deep;
                    }
                    else held = p;
                    own = nearNow.SampleLevel(lin, clamp(held, 0, size.xy) * cells.xy, 0).x;
                    near = own * deep;
                    float3 b = near * slide.xyz;
                    float mu = (1 + b.z) / max(a.z, 0.05);
                    float2 wish = middle + focal * (mu * a.xy - b.xy) - q;
                    float2 give = (1 - exp(-min(low * given(-wish - behindLow, size.xy), 30))) * (1 - exp(-min(high * given(wish - behindHigh, size.xy), 30)));
                    float2 past = max(max(-wish - behindLow, wish - behindHigh), 0);
                    p = q + (1 - (1 - give) * min(1, BENT * size.x / max(past, 1))) * wish;
                }

                if (!all(isfinite(p))) p = q;
                held = p;
                [branch] if (late)
                {
                    float3 v = seenBefore((p - middle) / focal, near);
                    held = middle + focal * v.xy / max(v.z, 0.05);
                    if (!all(isfinite(held))) held = p;
                }
                float2 inner = min(p, size.xy - p), turned = clamp(size.xy - abs(size.xy - abs(p)), 0.5, size.xy - 0.5);
                float2 past = max(-inner, 0), ray = (p - middle) / focal;
                float beyondEdge = length(past) * (1 + dot(u, u)) / (1 + dot(ray, ray)), veil = smoothstep(0, VEILED * size.x, beyondEdge);
                float clear = visible(matteNow, turned);
                if (!isfinite(clear)) clear = 0;
                float seen = clear * saturate(min(inner.x, inner.y) * 0.25);
                float3 c = sharp(now, float4(0, 0, size.zw), turned);
                if (!all(isfinite(c))) c = picture(now, float4(0, 0, size.zw), q);
                float2 before = 0;
                float hidden = 1 - seen;
                [branch] if (both && (share < 1 || seen < 1))
                {
                    float3 r = rotated(float3((held - middle) / focal, 1), turnThen.xyz) + own * stepThen.xyz;
                    before = middle + focal * (1 + turnThen.w) * r.xy / max(r.z, 0.05);
                    float saw = all(before > 0) && all(before < size.xy) ? visible(matteThen, before) : 0;
                    if (!isfinite(saw)) saw = 0;
                    if (saw > 0)
                    {
                        float3 old = picture(then, float4(0, 0, size.zw), before), off = abs(old - c);
                        if (all(isfinite(old)))
                        {
                            float alike = 1 - saturate(max(off.x, max(off.y, off.z)) * 12 - 0.4);
                            float mine = seen * lerp(share >= 0.5 ? 1 : 0.0001, max(share, 0.0001), alike), other = saw * lerp(share >= 0.5 ? 0.0001 : 1, max(1 - share, 0.0001), alike);
                            c = lerp(c, old, other / max(mine + other, 1e-6));
                            hidden *= 1 - saw;
                        }
                    }
                }
                [branch] if (hidden > 0)
                {
                    float2 uv = held * beyond.xy + beyond.zw;
                    float4 behind = plate.SampleLevel(lin, uv, 0), filled = fill.SampleLevel(lin, uv, 0);
                    float2 rim = saturate(min(uv, 1 - uv) / RIM);
                    float known = isfinite(behind.a) && all(isfinite(behind.rgb)) ? smoothstep(0.1, 0.2, behind.a) * rim.x * rim.y : 0;
                    float filledKnown = isfinite(filled.a) && all(isfinite(filled.rgb)) ? smoothstep(0.05, 0.2, filled.a) : 0;
                    float3 background = c;
                    if (filledKnown > 0) background = lerp(background, filled.rgb, filledKnown * (1 - clear));
                    [branch] if (veil > 0)
                    {
                        float4 further = continued(p, middle, beyondEdge);
                        background = lerp(background, further.rgb, further.a * veil);
                    }
                    if (known > 0) background = lerp(background, behind.rgb / max(behind.a, 0.01), known);
                    c = lerp(c, background, hidden);
                }

                return all(isfinite(c)) ? float4(c, 1) : float4(0, 0, 0, 0);
            }

            float4 PSFront(float4 pos : SV_Position) : SV_Target
            {
                float4 clean = then.SampleLevel(lin, pos.xy * size.zw, 0);
                float through = clean.a * (1 - smoothstep(0.25, 0.75, matteNow.SampleLevel(lin, pos.xy * size.zw, 0).x));
                return float4(clamp(picture(now, place, pos.xy) - through * clean.rgb, 0, 1 - through), 1 - through);
            }
            """;
    }
}
