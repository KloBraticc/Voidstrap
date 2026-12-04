// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_SHADER_NAMES_H_
#define RISHADE_GRAPHICS_SHADER_NAMES_H_

#include <algorithm>
#include <array>
#include <cstddef>
#include <string>
#include <string_view>

namespace rishade {

inline constexpr std::size_t kShaderCount = 16;
inline constexpr std::array<std::string_view, kShaderCount> kShaderNames = {
    "sharpen",     "vibrance",           "contrast",    "warmth",  "vignette",       "bloom",
    "motionblur",  "ambientocclusion",   "reflections", "globalillumination",
    "tonemapping", "godrays",            "contactshadows", "depthoffield", "lensflare", "fog"};
inline constexpr std::size_t kReflectionsShader = 8;
static_assert(kShaderNames[kReflectionsShader] == "reflections");
inline constexpr int kShaderStrengthMax = 100;
inline constexpr int kShaderStrengthDefault = 50;

using ShaderStrengths = std::array<int, kShaderCount>;

inline bool ParseShaderSpec(std::string_view text, ShaderStrengths* out) {
  ShaderStrengths made{};
  std::size_t at = 0;
  for (;;) {
    const std::size_t comma = std::min(text.find(',', at), text.size());
    const std::string_view part = text.substr(at, comma - at);
    const std::size_t equals = part.find('=');
    if (equals == std::string_view::npos || equals == 0) return false;
    const std::string_view digits = part.substr(equals + 1);
    if (digits.empty() || digits.size() > 3) return false;
    int value = 0;
    for (const char c : digits) {
      if (c < '0' || c > '9') return false;
      value = value * 10 + (c - '0');
    }
    if (value < 1 || value > kShaderStrengthMax) return false;
    std::size_t index = kShaderCount;
    for (std::size_t i = 0; i < kShaderCount; ++i) {
      if (kShaderNames[i] == part.substr(0, equals)) index = i;
    }
    if (index == kShaderCount || made[index] != 0) return false;
    made[index] = value;
    if (comma == text.size()) break;
    at = comma + 1;
  }
  if (out != nullptr) *out = made;
  return true;
}

inline std::string ShaderSpec(const ShaderStrengths& strengths) {
  std::string spec;
  for (std::size_t i = 0; i < kShaderCount; ++i) {
    if (strengths[i] <= 0) continue;
    if (!spec.empty()) spec += ',';
    spec += kShaderNames[i];
    spec += '=';
    spec += std::to_string(std::min(strengths[i], kShaderStrengthMax));
  }
  return spec;
}

}

#endif
