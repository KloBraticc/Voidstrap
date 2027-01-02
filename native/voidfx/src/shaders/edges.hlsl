struct Near
{
    float3 m;
    float3 n;
    float3 s;
    float3 w;
    float3 e;
};

float3 exact(int2 spot)
{
    return picture.Load(int3(spot + int2(origin.xy), 0)).rgb;
}

Near around(int2 spot)
{
    Near near;
    int3 at = int3(spot + int2(origin.xy), 0);
    near.m = picture.Load(at).rgb;
    near.n = picture.Load(at, int2(0, -1)).rgb;
    near.s = picture.Load(at, int2(0, 1)).rgb;
    near.w = picture.Load(at, int2(-1, 0)).rgb;
    near.e = picture.Load(at, int2(1, 0)).rgb;
    return near;
}

float gap(float3 a, float3 b)
{
    return dot(abs(a - b), float3(0.34, 0.5, 0.16));
}

bool flat(float2 spot, Near near)
{
    float most = max(max(gap(near.m, near.n), gap(near.m, near.s)), max(gap(near.m, near.w), gap(near.m, near.e)));
    return most < edge.x * (0.45 + 0.55 * luma(near.m)) || any(abs(spot - screen.xy * 0.5) > screen.xy * 0.5 - 1);
}

static const float TILT = 1.0 / 3.0;

float along(float3 color, float3 middle, float3 axis)
{
    return dot(color - middle, axis);
}

float2 seek(float2 at, float2 hop, float2 side, float3 middle, float3 axis)
{
    float done = 0, next = 2, hit = 0;
    float2 rail = at + side * TILT;
    [loop] for (int i = 0; i < (int)edge.y; i++)
    {
        [branch] if (abs(along(look(rail + hop * (next - 0.5)), middle, axis) - TILT) > 0.12)
        {
            hit = 1;
            break;
        }
        done = next;
        next += i < 3 ? 2 : i < 6 ? 4 : 8;
    }
    float last = hit > 0 ? next : done + 1;
    [loop] while (last - done > 1)
    {
        float halfway = floor((done + last) * 0.5);
        if (abs(along(look(rail + hop * halfway), middle, axis) - TILT) > 0.2) last = halfway;
        else done = halfway;
    }
    return float2(done, hit);
}

float pull(float2 there, float2 side, float3 middle, float3 axis)
{
    float row = clamp(along(look(there), middle, axis), -1, 1);
    float inner = along(look(there - side), middle, axis), outer = along(look(there + side), middle, axis);
    return row * lerp(1, saturate(1.35 - 1.5 * min(abs(inner), abs(outer))), edge.w);
}

float ramp(float from, float width)
{
    float until = min(from + 1, width);
    return from >= width ? 0 : (1 - (from + until) * 0.5 / width) * 0.5 * (until - from);
}

float3 smoothed(float2 at, Near near)
{
    float2 px = source.zw;
    float m = luma(near.m), n = luma(near.n), s = luma(near.s), w = luma(near.w), e = luma(near.e);
    int3 spot = int3(at * source.xy, 0);
    float a = luma(picture.Load(spot, int2(-1, -1)).rgb), b = luma(picture.Load(spot, int2(1, -1)).rgb);
    float c = luma(picture.Load(spot, int2(-1, 1)).rgb), d = luma(picture.Load(spot, int2(1, 1)).rgb);
    bool lying = abs(n + s - 2 * m) * 2 + abs(a + c - 2 * w) + abs(b + d - 2 * e) >= abs(w + e - 2 * m) * 2 + abs(a + b - 2 * n) + abs(c + d - 2 * s);
    float3 one = lying ? near.n : near.w, two = lying ? near.s : near.e;
    bool first = gap(one, near.m) >= gap(two, near.m);
    float3 other = first ? one : two, axis = other - near.m;
    float2 side = (lying ? float2(0, px.y) : float2(px.x, 0)) * (first ? -1 : 1), hop = lying ? float2(px.x, 0) : float2(0, px.y);
    axis /= max(dot(axis, axis), 1e-5);
    float2 back = seek(at, -hop, side, near.m, axis), ahead = seek(at, hop, side, near.m, axis);
    float width = (back.x + ahead.x + 1) * 0.5, share = 0;
    float2 ramps = float2(ramp(back.x, width), ramp(ahead.x, width)) * float2(back.y, ahead.y);
    [branch] if (ramps.x > 0)
        share += ramps.x * pull(at - hop * (back.x + 1), side, near.m, axis);
    [branch] if (ramps.y > 0)
        share += ramps.y * pull(at + hop * (ahead.x + 1), side, near.m, axis);
    float low = (2 * (n + s + w + e) + a + b + c + d) / 12;
    float least = min(m, min(min(n, s), min(w, e))), most = max(m, max(max(n, s), max(w, e)));
    float lone = saturate(saturate(abs(low - m) / max(most - least, 1e-4)) * 1.5 - 0.5);
    lone = lone * lone * (3 - 2 * lone);
    share = max(abs(share), lone * edge.z) * (share < 0 ? -1 : 1);
    return shade(light(near.m) + (light(other) - light(near.m)) * share);
}
