// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_SKY_MAPS_H_
#define RISHADE_GRAPHICS_VULKAN_SKY_MAPS_H_

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace rishade::vulkan {

inline constexpr std::uint32_t kSkyMapSize = 1024;
inline constexpr std::uint32_t kSkyMapLayers = 3;
inline constexpr std::uint32_t kSkyMapClouds = 0;
inline constexpr std::uint32_t kSkyMapWeather = 1;
inline constexpr std::uint32_t kSkyMapStars = 2;

struct SkyMaps {
  std::uint32_t size = 0;
  std::uint32_t layers = 0;
  std::uint32_t levels = 0;
  std::vector<std::uint8_t> pixels;

  std::uint32_t LevelSize(std::uint32_t level) const { return std::max<std::uint32_t>(1, size >> level); }
  std::size_t LevelBytes(std::uint32_t level) const {
    return static_cast<std::size_t>(LevelSize(level)) * LevelSize(level) * 4;
  }
  std::size_t Offset(std::uint32_t level, std::uint32_t layer) const {
    std::size_t offset = 0;
    for (std::uint32_t l = 0; l < level; ++l) offset += LevelBytes(l) * layers;
    return offset + LevelBytes(level) * layer;
  }
  const std::uint8_t* Pixel(std::uint32_t level, std::uint32_t layer, std::uint32_t x, std::uint32_t y) const {
    return pixels.data() + Offset(level, layer) + (static_cast<std::size_t>(y) * LevelSize(level) + x) * 4;
  }
};

SkyMaps GenerateSkyMaps(std::uint32_t size);

}

#endif
