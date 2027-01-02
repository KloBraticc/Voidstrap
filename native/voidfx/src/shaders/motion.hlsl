Texture2D<float> now : register(t0);
Texture2D<float> old : register(t1);
Texture2D<float4> above : register(t2);
Texture2D<float4> before : register(t3);
Texture2D<float4> flow : register(t0);
Texture2D<float4> past : register(t1);

static const float CELL = 4;

float measure(Spot spot) : SV_Target
{
    float2 at = place(spot.place.xy * screen.xy * work.zw), far = reach.xy * 0.25 * source.zw;
    float3 sum = look(at - far) + look(at + far) + look(at + float2(far.x, -far.y)) + look(at + float2(-far.x, far.y));
    return sqrt(luma(sum * 0.25));
}

float soften(Spot spot) : SV_Target
{
    float2 at = spot.place.xy * args.xy, far = args.zw;
    float sum = now.SampleLevel(lin, at - far, 0) + now.SampleLevel(lin, at + far, 0);
    sum += now.SampleLevel(lin, at + float2(far.x, -far.y), 0) + now.SampleLevel(lin, at + float2(-far.x, far.y), 0);
    return sum * 0.25;
}

static float4 pattern[4];
static float4 slopeX[4];
static float4 slopeY[4];
static float3 inverse;
static float rough;

float4 stripe(Texture2D<float> image, float2 at)
{
    float2 hop = float2(2 * level.z, 0);
    return float4(image.SampleLevel(lin, at, 0), image.SampleLevel(lin, at + hop, 0), image.SampleLevel(lin, at + 2 * hop, 0), image.SampleLevel(lin, at + 3 * hop, 0));
}

float total(float4 a, float4 b, float4 c, float4 d)
{
    return dot(a + b + c + d, 1);
}

float2 first(float2 centre, int row)
{
    return (centre + float2(-3, row * 2 - 3)) * level.zw;
}

void study(float2 centre)
{
    float4 rows[5];
    float2 px = level.zw;
    [unroll] for (int j = 0; j < 4; j++)
    {
        pattern[j] = stripe(now, first(centre, j));
        float4 left = stripe(now, first(centre, j) - float2(px.x, 0));
        float right = now.SampleLevel(lin, first(centre, j) + float2(7 * px.x, 0), 0);
        slopeX[j] = (float4(left.yzw, right) - left) * 0.5;
    }
    [unroll] for (int k = 0; k < 5; k++) rows[k] = stripe(now, first(centre, k) - float2(0, px.y));
    [unroll] for (int m = 0; m < 4; m++) slopeY[m] = (rows[m + 1] - rows[m]) * 0.5;
    float mean = total(pattern[0], pattern[1], pattern[2], pattern[3]) / 16;
    float meanX = total(slopeX[0], slopeX[1], slopeX[2], slopeX[3]) / 16;
    float meanY = total(slopeY[0], slopeY[1], slopeY[2], slopeY[3]) / 16;
    float a = 0, b = 0, c = 0;
    rough = 0;
    [unroll] for (int n = 0; n < 4; n++)
    {
        pattern[n] -= mean;
        slopeX[n] -= meanX;
        slopeY[n] -= meanY;
        rough += dot(abs(pattern[n]), 1) / 16;
        a += dot(slopeX[n], slopeX[n]);
        b += dot(slopeX[n], slopeY[n]);
        c += dot(slopeY[n], slopeY[n]);
    }
    float calm = 0.00001;
    a += calm;
    c += calm;
    inverse = float3(c, -b, a) / (a * c - b * b);
}

float differ(float2 centre, float2 shift, out float2 pull)
{
    float4 seen[4];
    [unroll] for (int j = 0; j < 4; j++) seen[j] = stripe(old, first(centre, j) + shift * level.zw);
    float mean = total(seen[0], seen[1], seen[2], seen[3]) / 16, error = 0;
    float2 b = 0;
    float spread = total(abs(seen[0] - mean), abs(seen[1] - mean), abs(seen[2] - mean), abs(seen[3] - mean)) / 16;
    float gain = clamp(rough / max(spread, 0.0001), 0.7, 1.4);
    [unroll] for (int k = 0; k < 4; k++)
    {
        float4 rest = (seen[k] - mean) * gain - pattern[k];
        error += dot(rest, rest) / 16;
        b += float2(dot(slopeX[k], rest), dot(slopeY[k], rest));
    }
    pull = -float2(inverse.x * b.x + inverse.y * b.y, inverse.y * b.x + inverse.z * b.y);
    pull *= min(1, 1.5 / max(length(pull), 1e-5));
    return sqrt(error);
}

float4 settle(float2 centre, float2 start)
{
    float2 best = start, shift = start, pull;
    float least = 1e9;
    [unroll] for (int i = 0; i < 4; i++)
    {
        float error = differ(centre, shift, pull);
        if (error < least)
        {
            least = error;
            best = shift;
        }
        shift += pull;
    }
    return float4(best * args.x, least, rough);
}

float4 scan(Spot spot) : SV_Target
{
    float2 centre = floor(spot.place.xy) * CELL + CELL * 0.5, pull, best = 0;
    study(centre);
    float least = 1e9, range = args.z;
    [loop] for (float y = -range; y <= range; y++)
        [loop] for (float x = -range; x <= range; x++)
        {
            float error = differ(centre, float2(x, y), pull) + 0.0006 * length(float2(x, y));
            if (error < least)
            {
                least = error;
                best = float2(x, y);
            }
        }
    return settle(centre, best);
}

float4 follow(Spot spot) : SV_Target
{
    float2 cell = floor(spot.place.xy), centre = cell * CELL + CELL * 0.5, pull;
    study(centre);
    int2 parent = int2(cell) >> 1, side = (int2(cell) & 1) * 2 - 1, most = int2(ceil(grid.xy * 0.5)) - 1;
    float2 guess[6];
    [unroll] for (int k = 0; k < 4; k++) guess[k] = above.Load(int3(clamp(parent + side * int2(k & 1, k >> 1), 0, most), 0)).xy / args.x;
    guess[4] = 0;
    guess[5] = args.y > 0 ? before.SampleLevel(lin, spot.place.xy * grid.zw, 0).xy / args.x : guess[0];
    float2 best = guess[0];
    float least = 1e9;
    [unroll] for (int i = 0; i < 6; i++)
    {
        float doubt = 0.001 * min(length(guess[i] - guess[0]), 4);
        float error = differ(centre, guess[i], pull) + (i == 4 ? doubt * saturate(1 - 50 * rough) : doubt + 0.0005);
        if (error < least)
        {
            least = error;
            best = guess[i];
        }
    }
    return settle(centre, best);
}

float4 agree(Spot spot) : SV_Target
{
    int2 cell = int2(spot.place.xy), most = int2(grid.xy) - 1;
    float4 near[9];
    [unroll] for (int k = 0; k < 9; k++) near[k] = flow.Load(int3(clamp(cell + int2(k % 3, k / 3) - 1, 0, most), 0));
    float least = 1e9;
    float4 best = near[4];
    [unroll] for (int i = 0; i < 9; i++)
    {
        float sum = i == 4 ? -0.5 : 0;
        [unroll] for (int j = 0; j < 9; j++) sum += min(length(near[i].xy - near[j].xy), 6) * saturate(near[j].w * 30 + 0.05);
        if (sum < least)
        {
            least = sum;
            best = near[i];
        }
    }
    float wide = 0.35 + 0.03 * length(best.xy), reached = 1e-6, alike = 0;
    float2 mean = 0;
    [loop] for (int y = -2; y <= 2; y++)
        [loop] for (int x = -2; x <= 2; x++)
        {
            float4 other = flow.Load(int3(clamp(cell + int2(x, y), 0, most), 0));
            float2 apart = other.xy - best.xy;
            float trust = other.w * other.w / (other.z * other.z + 0.00002) + 0.01;
            float close = exp2(-dot(apart, apart) / (wide * wide)), weight = close * exp2(-0.3 * (x * x + y * y)) * min(trust, 30);
            alike += exp2(-dot(apart, apart) / (4 * wide * wide));
            mean += other.xy * weight;
            reached += weight;
        }
    float sure = saturate(2 - 2.5 * near[4].z / (near[4].w + 0.006)) * saturate((alike - args.w) / 3);
    mean /= reached;
    [branch] if (args.y > 0)
    {
        float2 older = past.SampleLevel(lin, (spot.place.xy + mean / CELL) * grid.zw, 0).xy, apart = older - mean;
        mean = lerp(mean, older, args.z * exp2(-dot(apart, apart) / (wide * wide)));
    }
    return float4(mean, sure, near[4].w);
}
