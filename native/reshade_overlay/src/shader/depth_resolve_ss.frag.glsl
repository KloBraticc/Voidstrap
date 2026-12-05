#version 450

// Copies the game's depth buffer into a
// single sampled R32F image that ReShade effects read as their DEPTH texture.
// Roblox stores its depth upside down relative to the final image, so rows are
// flipped here once and every effect sees upright depth.
layout(constant_id = 0) const bool FLIP_Y = true;

layout(set = 0, binding = 0) uniform sampler2D depthTexture;

layout(location = 0) out float outDepth;

void main()
{
    ivec2 size = textureSize(depthTexture, 0);
    ivec2 coord = ivec2(gl_FragCoord.xy);
    if (FLIP_Y)
        coord.y = size.y - 1 - coord.y;
    outDepth = texelFetch(depthTexture, coord, 0).r;
}
