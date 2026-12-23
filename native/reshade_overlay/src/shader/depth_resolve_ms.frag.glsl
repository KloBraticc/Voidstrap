#version 450

// Copies the game's depth buffer (sample 0 of the multisampled buffer) into a single
// sampled R32F image that ReShade effects read as their DEPTH texture.
//
// Roblox stores its depth upside down relative to the final image, so rows
// are flipped here once and every effect sees upright depth.
//
// Roblox also uses an infinite reversed-Z projection (depth = near / distance).
// ReShade.fxh linearizes depth for a regular reversed projection with its near
// plane at 1 and RESHADE_DEPTH_LINEARIZATION_FAR_PLANE as the far plane, which
// would put everything at the wrong distance and make depth effects like SSR
// slide around as the camera tilts. So the depth is rewritten to the value that
// ReShade's linearization turns back into distance / far plane.
layout(constant_id = 0) const bool FLIP_Y = true;
layout(constant_id = 1) const bool CONVERT = true;
layout(constant_id = 2) const float NEAR_PLANE = 0.1;
layout(constant_id = 3) const float FAR_PLANE = 1000.0;
layout(constant_id = 4) const float OUTPUT_WIDTH = 1.0;
layout(constant_id = 5) const float OUTPUT_HEIGHT = 1.0;

layout(set = 0, binding = 0) uniform sampler2DMS depthTexture;

layout(location = 0) out float outDepth;

void main()
{
    ivec2 size = textureSize(depthTexture);
    ivec2 coord = min(ivec2(gl_FragCoord.xy * vec2(size) / vec2(OUTPUT_WIDTH, OUTPUT_HEIGHT)), size - 1);
    if (FLIP_Y)
        coord.y = size.y - 1 - coord.y;
    float depth = texelFetch(depthTexture, coord, 0).r;
    if (CONVERT)
    {
        // Distance as a fraction of the far plane, 1 for the sky
        float linear = depth > 0.0 ? clamp(NEAR_PLANE / (depth * FAR_PLANE), 0.0, 1.0) : 1.0;
        // Inverse of ReShade's: d = 1 - raw; linear = d / (FAR - d * (FAR - 1))
        float d = linear * FAR_PLANE / (1.0 + linear * (FAR_PLANE - 1.0));
        depth = 1.0 - d;
    }
    outDepth = depth;
}
