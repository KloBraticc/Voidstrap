// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_WEATHER_H_
#define RISHADE_GRAPHICS_VULKAN_WEATHER_H_

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

#include "graphics/vulkan/last_pass.h"

namespace rishade::vulkan {

enum class WeatherKind { kNone, kRain, kStorm, kSnow };
enum class WeatherDepth { kNone = 0, kPlain = 1, kManySampled = 2 };

inline constexpr std::size_t kWeatherSheets = 4;
inline constexpr std::size_t kWeatherBytes = 768;
inline constexpr std::size_t kWeatherUsedBytes = 592;
inline constexpr std::size_t kSceneLightBytes = 328;
inline constexpr double kWeatherWrapSeconds = 3600.0;

WeatherKind WeatherKindFor(std::string_view sky);
const char* WeatherName(WeatherKind kind);

struct WeatherCode {
  const std::uint32_t* words = nullptr;
  std::size_t count = 0;
};

WeatherCode WeatherShader(WeatherKind kind, WeatherDepth depth);

struct WeatherView {
  double eye[3] = {0.0, 0.0, 0.0};
  double corner[3] = {0.0, 0.0, 0.0};
  double across[3] = {0.0, 0.0, 0.0};
  double down[3] = {0.0, 0.0, 0.0};
  double axis[3] = {0.0, 0.0, 0.0};
  double depth_scale = 0.0;
  double depth_offset = 0.0;
};

bool ReadWeatherView(const float view_projection[16], WeatherView* view, std::string* why);
void WeatherRay(const WeatherView& view, double u, double v, double ray[3]);
double WeatherReach(const WeatherView& view, double device_depth);

struct WeatherSheet {
  double radius = 0.0;
  double half_width = 0.0;
  double cell = 0.0;
  double period = 0.0;
  double length = 0.0;
  double speed = 0.0;
  double lean[2] = {0.0, 0.0};
  double drift[2] = {0.0, 0.0};
  double turn = 0.0;
  double alpha = 0.0;
  double keep = 0.0;
  double sway = 0.0;
};

void WeatherSheets(WeatherKind kind, const WeatherView& view, std::uint32_t height, WeatherSheet sheets[kWeatherSheets]);

struct SceneLight {
  bool known = false;
  float to_sun[3] = {0.0f, 1.0f, 0.0f};
  float sun[3] = {0.0f, 0.0f, 0.0f};
  float ambient[3] = {0.0f, 0.0f, 0.0f};
  float fog[3] = {0.0f, 0.0f, 0.0f};
  bool fog_used = false;
  float exposure = 0.25f;
};

SceneLight ReadSceneLight(const unsigned char block[kSceneLightBytes]);
bool WeatherPlace(const WeatherView& view, const float direction[3], float place[2]);

struct SceneAir {
  bool known = false;
  float colour[3] = {0.0f, 0.0f, 0.0f};
};

void FillWeatherValues(WeatherKind kind, const WeatherView& view, double seconds, std::uint32_t width,
                       std::uint32_t height, const ShaderLook& look, const SceneLight& light, const SceneAir& air,
                       unsigned char values[kWeatherBytes], float enlarged = 0.0f);

}

#endif
