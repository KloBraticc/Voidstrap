Texture2D<float4> course : register(t1);
Texture2D<float4> kept : register(t2);

static const float NEWEST = 0.5;
static const float FASTER = 0.25;
static const float STRANGE = 4;

float3 recall(float2 at)
{
    float2 spot = at * screen.xy, base = floor(spot - 0.5) + 0.5, f = spot - base;
    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f)), w1 = 1 + f * f * (-2.5 + 1.5 * f), w2 = f * (0.5 + f * (2 - 1.5 * f)), w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2, p0 = (base - 1) * screen.zw, p3 = (base + 2) * screen.zw, p12 = (base + w2 / w12) * screen.zw;
    float4 sum = float4(kept.SampleLevel(lin, float2(p12.x, p0.y), 0).rgb, 1) * (w12.x * w0.y);
    sum += float4(kept.SampleLevel(lin, float2(p0.x, p12.y), 0).rgb, 1) * (w0.x * w12.y);
    sum += float4(kept.SampleLevel(lin, p12, 0).rgb, 1) * (w12.x * w12.y);
    sum += float4(kept.SampleLevel(lin, float2(p3.x, p12.y), 0).rgb, 1) * (w3.x * w12.y);
    sum += float4(kept.SampleLevel(lin, float2(p12.x, p3.y), 0).rgb, 1) * (w12.x * w3.y);
    return sum.rgb / sum.w;
}

float3 cleaned(float2 spot)
{
#if SMOOTH == 0
    return exact(int2(spot));
#else
    Near near = around(int2(spot));
    float3 color = near.m;
    [branch] if (!flat(spot, near))
    {
        color = smoothed(place(spot), near);
#if SMOOTH == 2
        [branch] if (args.x > 0)
        {
            float2 here = spot * screen.zw, shift = course.SampleLevel(lin, here * reach.zw, 0).xy * reach.xy;
            float3 low = min(near.m, min(min(near.n, near.s), min(near.w, near.e))), high = max(near.m, max(max(near.n, near.s), max(near.w, near.e)));
            float3 moved = recall(here + shift * screen.zw), still = kept.Load(int3(spot, 0)).rgb;
            float3 past = gap(still, color) <= gap(moved, color) ? still : moved;
            float3 fitting = clamp(past, low, high);
            float fresh = NEWEST + FASTER * saturate(length(shift) / 3);
            color = shade(lerp(light(fitting), light(color), lerp(fresh, 1, saturate(gap(past, fitting) * STRANGE))));
        }
#endif
    }
    return color;
#endif
}

#if TWICE
struct Pair
{
    float4 kept : SV_Target0;
    float4 shown : SV_Target1;
};

Pair first(Spot spot)
{
    Pair pair;
    pair.kept = pair.shown = float4(cleaned(spot.place.xy), 1);
    return pair;
}
#else
float4 first(Spot spot) : SV_Target
{
    return float4(cleaned(spot.place.xy), 1);
}
#endif
