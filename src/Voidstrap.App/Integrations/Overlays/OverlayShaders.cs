namespace Voidstrap.Integrations.Overlays
{
    internal static class OverlayShaders
    {
        public const string Source = """
            struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

            VSOut VSMain(uint id : SV_VertexID)
            {
                VSOut o;
                o.uv = float2((id << 1) & 2, id & 2);
                o.pos = float4(o.uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
                return o;
            }

            cbuffer OverlayParams : register(b0)
            {
                float4 dims;
                float4 srcRect;
                float4 interp;
                float4 extra;
                float4 extra2;
            };

            Texture2D tex0 : register(t0);
            Texture2D tex1 : register(t1);
            SamplerState smp : register(s0);

            float4 PSPass(VSOut inp) : SV_Target
            {
                return float4(tex0.Sample(smp, inp.uv).rgb, 1.0);
            }

            float4 PSOverlay(VSOut inp) : SV_Target
            {
                return tex0.Sample(smp, inp.uv);
            }

            float4 sampleBicubic(Texture2D source, float2 uv, float2 texel)
            {
                float2 size = 1.0 / texel;
                float2 p = uv * size - 0.5;
                float2 f = frac(p);
                p -= f;
                float2 f2 = f * f;
                float2 f3 = f2 * f;
                float2 w0 = -0.5 * f3 + f2 - 0.5 * f;
                float2 w1 = 1.5 * f3 - 2.5 * f2 + 1.0;
                float2 w2 = -1.5 * f3 + 2.0 * f2 + 0.5 * f;
                float2 w3 = 0.5 * f3 - 0.5 * f2;
                float2 g0 = w0 + w1;
                float2 g1 = w2 + w3;
                float2 h0 = (p + w1 / g0 - 0.5) * texel;
                float2 h1 = (p + w3 / g1 + 1.5) * texel;
                float4 a = source.Sample(smp, float2(h0.x, h0.y));
                float4 b = source.Sample(smp, float2(h1.x, h0.y));
                float4 c = source.Sample(smp, float2(h0.x, h1.y));
                float4 d = source.Sample(smp, float2(h1.x, h1.y));
                return lerp(lerp(a, b, g1.x), lerp(c, d, g1.x), g1.y);
            }

            float pageBackgroundWeight(float3 p, float3 source)
            {
                float d = max(abs(p.r - source.r), max(abs(p.g - source.g), abs(p.b - source.b)));
                return 1.0 - smoothstep(1.0 / 255.0, 10.0 / 255.0, d);
            }

            float3 nearestPageBackground(float3 color)
            {
                float3 nearest = float3(18.0, 18.0, 21.0) / 255.0;
                float distance = max(abs(color.r - nearest.r), max(abs(color.g - nearest.g), abs(color.b - nearest.b)));
                float3 candidate = float3(18.0, 18.0, 24.0) / 255.0;
                float candidateDistance = max(abs(color.r - candidate.r), max(abs(color.g - candidate.g), abs(color.b - candidate.b)));
                if (candidateDistance < distance)
                {
                    distance = candidateDistance;
                    nearest = candidate;
                }
                candidate = extra.rgb;
                candidateDistance = max(abs(color.r - candidate.r), max(abs(color.g - candidate.g), abs(color.b - candidate.b)));
                if (candidateDistance < distance)
                {
                    distance = candidateDistance;
                    nearest = candidate;
                }
                candidate = extra2.rgb;
                candidateDistance = max(abs(color.r - candidate.r), max(abs(color.g - candidate.g), abs(color.b - candidate.b)));
                if (candidateDistance < distance)
                {
                    nearest = candidate;
                }
                return nearest;
            }

            float4 PSHomeBackground(VSOut inp) : SV_Target
            {
                float3 c = tex0.Sample(smp, inp.uv).rgb;
                float3 source = nearestPageBackground(c);

                float own = pageBackgroundWeight(c, source);

                float2 step = float2(abs(ddx(inp.uv.x)), abs(ddy(inp.uv.y))) * 2.0;
                float support = 0.0;
                [unroll] for (int oy = -1; oy <= 1; oy++)
                {
                    [unroll] for (int ox = -1; ox <= 1; ox++)
                    {
                        float3 nearby = tex0.Sample(smp, inp.uv + float2(ox, oy) * step).rgb;
                        support += pageBackgroundWeight(nearby, nearestPageBackground(nearby));
                    }
                }
                support /= 9.0;

                float region = smoothstep(0.30, 0.55, support);
                float replace = saturate(own * region);

                float2 mediaUv = (inp.uv - 0.5) * srcRect.xy + 0.5;
                float directionLength = max(abs(srcRect.x) + abs(srcRect.y), 0.0001);
                float gradientPosition = saturate(dot(inp.uv - 0.5, srcRect.xy) / directionLength + 0.5);
                float3 gradient = lerp(interp.rgb, dims.rgb, gradientPosition);
                float3 flatOrGradient = dims.a > 0.5 ? gradient : interp.rgb;
                float3 background = interp.a > 0.5 ? sampleBicubic(tex1, mediaUv, srcRect.zw).rgb : flatOrGradient;

                return float4(saturate(c + replace * (background - source)), 1.0);
            }

            float4 PSCropSrgb(VSOut inp) : SV_Target
            {
                float3 c = tex0.Sample(smp, srcRect.xy + inp.uv * srcRect.zw).rgb;
                c = saturate(c);
                c = pow(c, 1.0 / 2.2);
                return float4(c, 1.0);
            }
            """;
    }
}
