#pragma once

#include <cstdint>

namespace vkBasalt
{
    inline constexpr uint32_t cas_frag[] = {
#include "cas.frag.h"
    };

    inline constexpr uint32_t deband_frag[] = {
#include "deband.frag.h"
    };

    inline constexpr uint32_t dls_frag[] = {
#include "dls.frag.h"
    };

    inline constexpr uint32_t depth_resolve_ms_frag[] = {
#include "depth_resolve_ms.frag.h"
    };

    inline constexpr uint32_t depth_resolve_ss_frag[] = {
#include "depth_resolve_ss.frag.h"
    };

    inline constexpr uint32_t full_screen_triangle_vert[] = {
#include "full_screen_triangle.vert.h"
    };

    inline constexpr uint32_t fxaa_frag[] = {
#include "fxaa.frag.h"
    };

    inline constexpr uint32_t lut_frag[] = {
#include "lut.frag.h"
    };

    inline constexpr uint32_t smaa_blend_frag[] = {
#include "smaa_blend.frag.h"
    };

    inline constexpr uint32_t smaa_blend_vert[] = {
#include "smaa_blend.vert.h"
    };

    inline constexpr uint32_t smaa_edge_color_frag[] = {
#include "smaa_edge_color.frag.h"
    };

    inline constexpr uint32_t smaa_edge_luma_frag[] = {
#include "smaa_edge_luma.frag.h"
    };

    inline constexpr uint32_t smaa_edge_vert[] = {
#include "smaa_edge.vert.h"
    };

    inline constexpr uint32_t smaa_neighbor_frag[] = {
#include "smaa_neighbor.frag.h"
    };

    inline constexpr uint32_t smaa_neighbor_vert[] = {
#include "smaa_neighbor.vert.h"
    };
} // namespace vkBasalt
