namespace Voidstrap.Integrations.Overlays;

internal static class HomepageShader
{
    public const int VoteColumns = 16;
    public const int VoteRows = 9;

    public const string Core = """
        float homeDistance(float3 a, float3 b)
        {
            float3 d = abs(a - b) * 255.0;
            return max(d.r, max(d.g, d.b));
        }

        float homeKeyScale(float3 color, float3 key)
        {
            float scale = dot(color, key) / dot(key, key);
            return scale >= 0.28 && scale <= 1.2 && homeDistance(color, key * scale) <= 0.6 ? min(scale, 1.0) : 0.0;
        }

        float homeScale(float3 color)
        {
            if (color.b * 255.0 < max(color.r, color.g) * 255.0 + 0.5)
                return 0.0;
            return max(homeKeyScale(color, float3(18.0, 18.0, 21.0) / 255.0), homeKeyScale(color, float3(18.0, 18.0, 24.0) / 255.0));
        }

        float homeShare(float4 tile)
        {
            return floor(floor(tile.a * 255.0 + 0.5) / 16.0) / 15.0;
        }

        float homeRange(float4 tile)
        {
            float code = floor(tile.a * 255.0 + 0.5);
            return code - floor(code / 16.0) * 16.0;
        }

        float4 homeTile(float2 cell)
        {
            float2 origin = cell * HOME_TILE;
            float edge = HOME_TILE - 1.0;
            float3 c0 = HOME_SOURCE(origin);
            float3 c1 = HOME_SOURCE(origin + float2(edge, 0.0));
            float3 c2 = HOME_SOURCE(origin + float2(0.0, edge));
            float3 c3 = HOME_SOURCE(origin + float2(edge, edge));
            float4 count = float4(0.0, 0.0, 0.0, 0.0);
            float4 range = float4(0.0, 0.0, 0.0, 0.0);
            for (float y = 0.0; y < HOME_TILE; y += 1.0)
            {
                for (float x = 0.0; x < HOME_TILE; x += 1.0)
                {
                    float3 p = HOME_SOURCE(origin + float2(x, y));
                    float4 d = float4(homeDistance(p, c0), homeDistance(p, c1), homeDistance(p, c2), homeDistance(p, c3));
                    count += step(d, float4(0.5, 0.5, 0.5, 0.5));
                    range = max(range, d);
                }
            }
            if (range.x < 0.5)
                return float4(c0, 240.0 / 255.0);
            count *= float4(step(0.1, homeScale(c0)), step(0.1, homeScale(c1)), step(0.1, homeScale(c2)), step(0.1, homeScale(c3)));
            float3 color = c0;
            float best = count.x;
            float spread = range.x;
            if (count.y > best) { best = count.y; color = c1; spread = range.y; }
            if (count.z > best) { best = count.z; color = c2; spread = range.z; }
            if (count.w > best) { best = count.w; color = c3; spread = range.w; }
            float share = min(floor(best / (HOME_TILE * HOME_TILE) * 15.0), 14.0);
            return float4(color, (share * 16.0 + min(floor(spread + 0.5), 15.0)) / 255.0);
        }

        float2 homeSampleCell(float2 slot)
        {
            return floor((slot + 0.5) / float2(16.0, 9.0) * HOME_CELLS);
        }

        float4 homeVote(float2 slot)
        {
            float4 tile = HOME_TILES(homeSampleCell(slot));
            if (homeShare(tile) < 0.99 || homeScale(tile.rgb) <= 0.0)
                return float4(0.0, 0.0, 0.0, 0.0);
            float votes = 0.0;
            for (float y = 0.0; y < 9.0; y += 1.0)
            {
                for (float x = 0.0; x < 16.0; x += 1.0)
                {
                    float4 other = HOME_TILES(homeSampleCell(float2(x, y)));
                    if (homeShare(other) > 0.99 && homeDistance(other.rgb, tile.rgb) < 0.5)
                        votes += 1.0;
                }
            }
            return float4(tile.rgb, votes / 144.0);
        }

        float4 homePage(float slot)
        {
            float4 page = float4(0.0, 0.0, 0.0, 0.0);
            float4 bright = float4(0.0, 0.0, 0.0, 0.0);
            for (float y = 0.0; y < 9.0; y += 1.0)
            {
                for (float x = 0.0; x < 16.0; x += 1.0)
                {
                    float4 vote = HOME_VOTES(float2(x, y));
                    if (vote.a > page.a)
                        page = vote;
                    if (vote.a > bright.a && homeScale(vote.rgb) > 0.95)
                        bright = vote;
                }
            }
            float weight = smoothstep(0.10, 0.18, page.a);
            return slot < 0.5 ? float4(page.rgb, weight) : float4(bright.rgb, weight * smoothstep(0.02, 0.05, bright.a));
        }

        float3 homeFadeRow(float row)
        {
            float4 page = HOME_PAGES(0.0);
            float limit = 14.0 * homeScale(page.rgb);
            float fading = 0.0;
            float first = 100000.0;
            float last = -1.0;
            for (float x = 0.0; x < HOME_CELLS.x; x += 1.0)
            {
                float4 tile = HOME_TILES(float2(x, row));
                if (homeShare(tile) <= 0.5 && homeRange(tile) <= limit && homeDistance(tile.rgb, page.rgb) <= limit)
                {
                    fading += 1.0;
                    first = min(first, x);
                    last = x;
                }
            }
            return float3(smoothstep(0.2, 0.4, fading / HOME_CELLS.x), first, last);
        }

        float4 homeFade(float row)
        {
            float3 fade = homeFadeRow(row);
            float height = 0.0;
            for (float n = -4.0; n <= 4.0; n += 1.0)
            {
                if (row + n >= 0.0 && row + n < HOME_CELLS.y)
                    height += homeFadeRow(row + n).x;
            }
            return float4(fade.x * smoothstep(2.5, 4.5, height), fade.yz, 0.0);
        }

        float2 homeOwner(float4 tile)
        {
            float share = smoothstep(0.1, 0.3, homeShare(tile));
            float4 page = HOME_PAGES(0.0);
            if (homeDistance(page.rgb, tile.rgb) < 0.5)
                return float2(0.0, page.a * share);
            page = HOME_PAGES(1.0);
            return float2(1.0, homeDistance(page.rgb, tile.rgb) < 0.5 ? page.a * share : 0.0);
        }

        float4 homePatch(float2 cell)
        {
            float2 owner = homeOwner(HOME_TILES(cell));
            float own = owner.y;
            for (float y = -1.0; y <= 1.0; y += 1.0)
            {
                for (float x = -1.0; x <= 1.0; x += 1.0)
                {
                    float2 around = homeOwner(HOME_TILES(cell + float2(x, y)));
                    if (around.y > owner.y)
                        owner = float2(own > 0.0 ? owner.x : around.x, around.y);
                }
            }
            float shade = 0.0;
            for (float n = 0.0; n < 12.0; n += 1.0)
            {
                if (cell.y - n >= 0.0)
                {
                    float4 fall = HOME_FADES(cell.y - n);
                    if (cell.x >= fall.y && cell.x <= fall.z)
                        shade = max(shade, fall.x * (1.0 - n / 12.0));
                }
            }
            return float4(owner.x, own, owner.y, shade);
        }

        float homeOwnedNearby(float2 cell, float slot)
        {
            float found = 0.0;
            for (float y = -1.0; y <= 1.0; y += 1.0)
            {
                for (float x = -1.0; x <= 1.0; x += 1.0)
                {
                    float4 around = HOME_PATCHES(cell + float2(x, y));
                    if (around.g > 0.0 && abs(around.r - slot) < 0.5)
                        found = 1.0;
                }
            }
            return found;
        }

        float3 homeUncover(float3 color, float2 position, float3 page)
        {
            float support = 0.0;
            float solid = 0.0;
            float farthest = 0.0;
            float3 outer = page;
            for (float y = -2.0; y <= 2.0; y += 1.0)
            {
                for (float x = -2.0; x <= 2.0; x += 1.0)
                {
                    float3 around = HOME_SOURCE(position + float2(x, y));
                    float d = homeDistance(around, page);
                    support += step(d, 0.5);
                    if (abs(x) < 1.5 && abs(y) < 1.5)
                        solid += step(homeDistance(around, color), 0.5);
                    if (d > farthest)
                    {
                        farthest = d;
                        outer = around;
                    }
                }
            }
            float3 toFar = outer - page;
            float3 toColor = color - page;
            float brightest = max(toFar.r, max(toFar.g, toFar.b));
            float darkest = min(toFar.r, min(toFar.g, toFar.b));
            bool neutral = darkest > 0.0 && brightest - darkest < brightest * 0.2;
            bool text = neutral && farthest > 90.0;
            if (homeDistance(color, page) < 0.5)
                return support > 2.5 || text ? float3(1.0, 1.0, 1.0) : float3(0.0, 0.0, 0.0);
            if (support < 0.5 || solid > 4.5 && !text)
                return float3(0.0, 0.0, 0.0);
            if (neutral)
                return saturate(1.0 - toColor / toFar);
            float amount = saturate(dot(toColor, toFar) / dot(toFar, toFar));
            float uncovered = (1.0 - amount) * (1.0 - smoothstep(4.0, 16.0, homeDistance(toColor, toFar * amount)));
            return float3(uncovered, uncovered, uncovered);
        }

        float3 homeCompose(float2 position, float3 background)
        {
            float3 color = HOME_SOURCE(position);
            float2 cell = floor(position / HOME_TILE);
            float4 area = HOME_PATCHES(cell);
            if (area.b <= 0.0)
                return color;
            float4 page = HOME_PAGES(area.r);
            float3 cover = float3(1.0, 1.0, 1.0);
            if (homeDistance(color, page.rgb) >= 0.5 || area.g <= 0.0)
            {
                float4 other = HOME_PAGES(1.0 - area.r);
                if (other.a > 0.0 && homeDistance(color, other.rgb) < 0.5 && homeOwnedNearby(cell, 1.0 - area.r) > 0.5)
                    page = other;
                cover = homeUncover(color, position, page.rgb);
            }
            cover *= page.a * (1.0 - HOME_SHADE((position + 0.5) / HOME_TILE / HOME_CELLS));
            return saturate(color + cover * (background * homeScale(page.rgb) - page.rgb));
        }

        float3 homeGradient(float2 position, float2 uv, float3 first, float3 second, float2 direction)
        {
            float amount = saturate(dot(uv - 0.5, direction) / max(abs(direction.x) + abs(direction.y), 0.0001) + 0.5);
            float grain = frac(52.9829189 * frac(dot(position, float2(0.06711056, 0.00583715)))) - 0.5;
            return lerp(first, second, amount) + grain / 255.0;
        }

        """;

    public const string Direct3D =
        """
            struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

            cbuffer HomepageParams : register(b0)
            {
                float4 frame;
                float4 grid;
                float4 first;
                float4 second;
                float4 layout;
            };

            Texture2D sourceImage : register(t0);
            Texture2D tileImage : register(t1);
            Texture2D voteImage : register(t2);
            Texture2D pageImage : register(t3);
            Texture2D fadeImage : register(t4);
            Texture2D patchImage : register(t5);
            Texture2D mediaImage : register(t6);
            SamplerState smooth : register(s0);

            #define HOME_TILE grid.z
            #define HOME_CELLS grid.xy
            #define HOME_SOURCE(p) sourceImage.Load(int3(clamp(p, 0.0, frame.xy - 1.0), 0)).rgb
            #define HOME_TILES(p) tileImage.Load(int3(clamp(p, 0.0, grid.xy - 1.0), 0))
            #define HOME_VOTES(p) voteImage.Load(int3(p, 0))
            #define HOME_PAGES(i) pageImage.Load(int3(i, 0, 0))
            #define HOME_FADES(i) fadeImage.Load(int3(0, i, 0))
            #define HOME_PATCHES(p) patchImage.Load(int3(clamp(p, 0.0, grid.xy - 1.0), 0))
            #define HOME_SHADE(uv) patchImage.SampleLevel(smooth, uv, 0).a

            """
        + Core
        + """
            float4 PSTiles(VSOut inp) : SV_Target { return homeTile(floor(inp.pos.xy)); }
            float4 PSVotes(VSOut inp) : SV_Target { return homeVote(floor(inp.pos.xy)); }
            float4 PSPages(VSOut inp) : SV_Target { return homePage(floor(inp.pos.x)); }
            float4 PSFades(VSOut inp) : SV_Target { return homeFade(floor(inp.pos.y)); }
            float4 PSPatches(VSOut inp) : SV_Target { return homePatch(floor(inp.pos.xy)); }

            float3 mediaSample(float2 uv)
            {
                float2 texel = layout.zw;
                float2 p = uv / texel - 0.5;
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
                float4 a = mediaImage.SampleLevel(smooth, float2(h0.x, h0.y), 0);
                float4 b = mediaImage.SampleLevel(smooth, float2(h1.x, h0.y), 0);
                float4 c = mediaImage.SampleLevel(smooth, float2(h0.x, h1.y), 0);
                float4 d = mediaImage.SampleLevel(smooth, float2(h1.x, h1.y), 0);
                float4 color = saturate(lerp(lerp(a, b, g1.x), lerp(c, d, g1.x), g1.y));
                return lerp(first.rgb, color.rgb, max(color.a, second.a));
            }

            float4 PSCompose(VSOut inp) : SV_Target
            {
                float2 position = floor(inp.pos.xy);
                float2 uv = (position + 0.5) / frame.xy;
                float3 background = first.rgb;
                if (first.a > 1.5)
                    background = mediaSample((uv - 0.5) * layout.xy + 0.5);
                else if (first.a > 0.5)
                    background = homeGradient(position, uv, first.rgb, second.rgb, layout.xy);
                return float4(homeCompose(position, background), 1.0);
            }
            """;
}
