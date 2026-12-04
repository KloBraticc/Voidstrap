// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_SHADER_GRAFT_H_
#define RISHADE_GRAPHICS_VULKAN_SHADER_GRAFT_H_

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

#include "graphics/vulkan/spirv_edit.h"

namespace rishade::vulkan {

inline constexpr std::size_t kGraftMostLocations = 4;

struct GraftedShader {
  std::vector<std::uint32_t> annotations;
  std::vector<std::uint32_t> functions;
  std::uint32_t entry = 0;
  bool fine_derivatives = false;
  std::uint32_t inputs[kGraftMostLocations] = {};
  std::uint32_t input_types[kGraftMostLocations] = {};
  std::uint32_t outputs[kGraftMostLocations] = {};
  std::uint32_t output_types[kGraftMostLocations] = {};
};

bool GraftShader(const std::uint32_t* library, std::size_t count, std::uint32_t host_version, std::uint32_t host_ext,
                 std::uint32_t set, spirv::Globals* globals, GraftedShader* grafted, std::string* why);

}

#endif
