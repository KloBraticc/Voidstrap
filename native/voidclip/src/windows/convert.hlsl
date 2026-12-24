Texture2D<float4> picture : register(t0);
SamplerState smooth : register(s0);

cbuffer Settings : register(b0)
{
    float4 turn;
    float2 shift;
    float2 spread;
    float gain;
};

struct Corner
{
    float4 position : SV_Position;
    float2 at : TEXCOORD;
};

Corner corner(uint id : SV_VertexID)
{
    Corner corner;
    corner.at = float2((id << 1) & 2, id & 2);
    corner.position = float4(corner.at * float2(2, -2) + float2(-1, 1), 0, 1);
    return corner;
}

float3 read(float2 at)
{
    at -= 0.5;
    return picture.SampleLevel(smooth, float2(dot(turn.xy, at), dot(turn.zw, at)) + 0.5, 0).rgb;
}

float3 color(float2 at)
{
    at -= shift;
    float2 other = spread * float2(1, -1);
    float3 average = (read(at - spread) + read(at + spread) + read(at - other) + read(at + other)) / 4;
    if (gain > 0)
    {
        average = saturate(average * gain);
        average = average <= 0.0031308 ? average * 12.92 : 1.055 * pow(average, 1 / 2.4) - 0.055;
    }
    return average;
}

float luma(Corner corner) : SV_Target
{
    return dot(color(corner.at), float3(0.18259, 0.61423, 0.06201)) + 16 / 255.0;
}

float2 chroma(Corner corner) : SV_Target
{
    float3 value = color(corner.at);
    return float2(dot(value, float3(-0.10064, -0.33857, 0.43922)), dot(value, float3(0.43922, -0.39894, -0.04027))) + 128 / 255.0;
}
