Texture2D<float4> smear : register(t1);
Texture2D<float4> ways : register(t3);

static const float NEAR = 6;
static const float BAND = 4;
static const float STILL = 0.5;
static const float HELD = 0.25;
static const float FREE = 0.55;

float2 believed(int2 cell)
{
    float4 motion = course.Load(int3(clamp(cell, 0, int2(grid.xy) - 1), 0));
    return motion.xy * motion.z;
}

float4 spread(Spot spot) : SV_Target
{
    int2 cell = int2(spot.place.xy);
    float2 own = believed(cell);
    float scale = reach.x * blur.x;
    float moving = saturate(length(own) * scale - 0.5);
    float2 sum = 0;
    float weight = 0;
    [loop] for (int y = -2; y <= 2; y++)
        [loop] for (int x = -2; x <= 2; x++)
        {
            float2 other = believed(cell + int2(x, y));
            float share = saturate(length(other) * scale - 0.5) / (1 + 2 * (x * x + y * y));
            sum += other * share;
            weight += share;
        }
    float2 way = clamp(lerp(weight > 0 ? sum / weight : 0, own, moving) * reach.xy * screen.w, -1, 1);
    return float4(sqrt(abs(way)) * sign(way) * 0.5 + 0.5, moving, 1);
}

float3 route(float2 here)
{
    float3 seen = ways.SampleLevel(lin, here * reach.zw, 0).xyz;
    float2 way = seen.xy * 2.004 - 1.002;
    way -= clamp(way, -0.002, 0.002);
    return float3(way * abs(way) * screen.y, seen.z);
}

struct Wide
{
    float4 place : SV_Position;
    nointerpolation float front : TEXCOORD0;
};

Wide survey(uint id : SV_VertexID)
{
    Wide wide;
    wide.place = cover(id);
    float moving = 0;
    [loop] for (int y = 0; y < 8; y++)
        [loop] for (int x = 0; x < 12; x++)
            moving += ways.SampleLevel(lin, (float2(x, y) + 0.5) / float2(12, 8), 0).z;
    wide.front = smoothstep(0.3, 0.5, moving / 96);
    return wide;
}

float held(float2 here, int2 spot, float3 color, float front)
{
    float3 motion = route(here);
    float4 still = kept.Load(int3(spot, 0));
    float stay = gap(still.rgb, color), share = still.a * args.x * 0.5;
    [branch] if (args.x * length(motion.xy) * blur.x >= 0.75)
    {
        share = 1;
        [branch] if (still.a < 0.9 || stay < 0.02)
        {
            float2 there = here + motion.xy * screen.zw;
            float3 low = 1, high = 0;
            [unroll] for (int i = 0; i < 4; i++)
            {
                float3 seen = kept.SampleLevel(lin, there + level.zw * (float2(i & 1, i >> 1) * 2 - 1) * args.y, 0).rgb;
                low = min(low, seen);
                high = max(high, seen);
            }
            float move = gap(clamp(color, low, high), color), proof = (move - stay) / (0.015 + 0.7 * min(stay, move));
            float next = proof > 0 ? 0 : 1;
            [branch] if (abs(proof) < 1)
            {
                float2 flat = float2(kept.SampleLevel(pnt, here, 0, int2(-2, 0)).a, kept.SampleLevel(pnt, here, 0, int2(2, 0)).a);
                float2 tall = float2(kept.SampleLevel(pnt, here, 0, int2(0, -2)).a, kept.SampleLevel(pnt, here, 0, int2(0, 2)).a);
                float beside = min(min(flat.x, flat.y), min(tall.x, tall.y));
                float calm = min(still.a, beside + 0.05), usual = gap(low, high) > 0.08 ? calm : lerp(calm, motion.z, 0.2);
                next = lerp(usual, next, abs(proof));
            }
            share = max(next, still.a - lerp(STILL, args.w, front));
        }
    }
    return share;
}

float4 hold(Wide wide) : SV_Target
{
    float2 here = wide.place.xy * level.zw;
    float3 color = picture.SampleLevel(lin, place(here * screen.xy), 0).rgb;
    return float4(color, held(here, int2(wide.place.xy), color, wide.front));
}

float4 smooth_hold(Wide wide) : SV_Target
{
    float3 color = cleaned(wide.place.xy);
    return float4(color, held(wide.place.xy * screen.zw, int2(wide.place.xy), color, wide.front));
}

float loose(float share)
{
    return saturate((share - HELD) / (FREE - HELD));
}

float2 travel(float2 here)
{
    float2 way = route(here).xy * blur.x;
    return way * min(1, blur.y / max(length(way), 1e-4));
}

float4 drag(Wide wide) : SV_Target
{
    float2 here = wide.place.xy * grid.zw, way = travel(here);
    float3 shown = kept.SampleLevel(pnt, here, 0).rgb;
    float size = length(way), part = 0;
    [branch] if (size >= NEAR - 1)
    {
        float3 sum = 0;
        float2 weight = 0;
        int taps = (int)clamp(ceil(size / blur.w), 4, blur.z);
        float phase = frac(dot(wide.place.xy, way / size) * (1.0 / 3 - 2 * taps / size));
        [loop] for (int i = 0; i < taps; i++)
        {
            float t = (i + phase) / taps - 0.5;
            float4 seen = kept.SampleLevel(lin, here + way * t * screen.zw, 0);
            float share = loose(seen.a);
            sum += light(seen.rgb) * share;
            weight += t < 0 ? float2(share, 0) : float2(0, share);
        }
        float total = weight.x + weight.y, both = min(weight.x, weight.y) * 2 / taps;
        shown = shade(lerp(light(shown), sum / max(total, 1e-4), saturate(total * 4)));
        part = total / taps * (1 - smoothstep(0.35, 0.75, both));
    }
    return float4(shown, part);
}

float freed(float2 here, float2 spot)
{
    float free;
    [branch] if (args.z == 0)
    {
        free = loose(kept.SampleLevel(pnt, here, 0).a);
        [branch] if (free < 1)
        {
            float2 flat = float2(kept.SampleLevel(pnt, here, 0, int2(-1, 0)).a, kept.SampleLevel(pnt, here, 0, int2(1, 0)).a);
            float2 tall = float2(kept.SampleLevel(pnt, here, 0, int2(0, -1)).a, kept.SampleLevel(pnt, here, 0, int2(0, 1)).a);
            free = max(free, loose(min(min(flat.x, flat.y), min(tall.x, tall.y))));
        }
    }
    else
    {
        float whole = kept.SampleLevel(lin, here, 0).a;
        free = round(whole);
        [branch] if (whole > HELD / 16 && whole < 1 - (1 - FREE) / 16)
        {
            float3 color = exact(int2(spot));
            float2 at = here * level.xy - 0.5, base = floor(at), f = at - base, sum = float2(loose(whole), 1) * 3e-2;
            [unroll] for (int i = 0; i < 4; i++)
            {
                float2 side = float2(i & 1, i >> 1), share = lerp(1 - f, f, side);
                float4 seen = kept.SampleLevel(pnt, (base + side + 0.5) * level.zw, 0);
                float weight = (share.x * share.y + 0.02) * exp2(-24 * gap(seen.rgb, color));
                sum += float2(loose(seen.a), 1) * weight;
            }
            free = sum.x / sum.y;
        }
    }
    return free;
}

float4 show(Wide wide) : SV_Target
{
    float2 spot = wide.place.xy, here = spot * screen.zw, way = travel(here);
    float size = length(way), share = 0;
    float4 blurred = 0;
    [branch] if (size >= 0.75)
    {
        float mixed = saturate((size - NEAR) / BAND);
        [branch] if (mixed < 1)
        {
            float2 at = place(spot), quarter = way * 0.25 * screen.zw, hop = way * 0.125 * source.zw;
            float2 sides = float2(loose(kept.SampleLevel(lin, here - quarter, 0).a), loose(kept.SampleLevel(lin, here + quarter, 0).a));
            float3 back = light(look(at - 3 * hop)) + light(look(at - hop));
            float3 ahead = light(look(at + 3 * hop)) + light(look(at + hop));
            float weight = sides.x + sides.y;
            blurred.rgb = lerp(light(exact(int2(spot))), (back * sides.x + ahead * sides.y) / max(2 * weight, 1e-4), saturate(weight * 4));
            blurred.a = weight * 0.5 * (1 - smoothstep(0.35, 0.75, min(sides.x, sides.y)));
        }
        [branch] if (mixed > 0)
        {
            float2 hop = way / size * 2 * screen.zw;
            float4 far = 0;
            [unroll] for (int i = -1; i <= 1; i++)
            {
                float4 seen = smear.SampleLevel(lin, here + hop * i, 0);
                far += float4(light(seen.rgb), seen.a) / 3;
            }
            blurred = lerp(blurred, far, mixed);
        }
        float free = freed(here, spot);
        share = free + (1 - free) * (1 - wide.front) * blurred.a;
    }
    float3 color = 0;
    [branch] if (share < 1)
        color = cleaned(spot);
    return float4(shade(lerp(light(color), blurred.rgb, share)), 1);
}
