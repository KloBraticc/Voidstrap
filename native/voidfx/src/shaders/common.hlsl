cbuffer Frame : register(b0)
{
    float4 screen;
    float4 source;
    float4 work;
    float4 level;
    float4 grid;
    float4 reach;
    float4 args;
    float4 edge;
    float4 blur;
    float4 origin;
    float4 inside;
};

SamplerState lin : register(s0);
SamplerState pnt : register(s1);
Texture2D<float4> picture : register(t0);

static const float3 LUMA = float3(0.299, 0.587, 0.114);

struct Spot
{
    float4 place : SV_Position;
};

float4 cover(uint id)
{
    return float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1);
}

Spot corner(uint id : SV_VertexID)
{
    Spot spot;
    spot.place = cover(id);
    return spot;
}

float3 look(float2 at)
{
    return picture.SampleLevel(lin, clamp(at, inside.xy, inside.zw), 0).rgb;
}

float2 place(float2 spot)
{
    return (spot + origin.xy) * source.zw;
}

float luma(float3 color)
{
    return dot(color, LUMA);
}

float3 light(float3 color)
{
    return color * color;
}

float3 shade(float3 color)
{
    return sqrt(max(color, 0));
}
