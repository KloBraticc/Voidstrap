// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_SKY_NAMES_H_
#define RISHADE_GRAPHICS_SKY_NAMES_H_

#include <array>
#include <string_view>

namespace rishade {

inline constexpr std::array<std::string_view, 8> kSkyNames = {"clear", "clouds", "sunset", "dusk",
                                                             "rain",  "storm",  "snow",   "aurora"};

constexpr bool IsKnownSkyName(std::string_view name) {
  for (const std::string_view known : kSkyNames) {
    if (known == name) return true;
  }
  return false;
}

}

#endif
