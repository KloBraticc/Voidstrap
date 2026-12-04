// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#include "graphics/vulkan/weather.h"

#include <algorithm>
#include <cmath>
#include <cstring>
#include <iterator>

namespace rishade::vulkan {

namespace {

#include "graphics/vulkan/generated/weather_shaders.inc"

struct Shape {
  double radius;
  double half_pixels;
  double period;
  double length;
  double speed;
  double lean;
  double turn;
  double alpha;
  double keep;
  double sway;
};

constexpr double kRainCellsAcross = 4.5;
constexpr double kSnowCellsAcross = 8.0;
constexpr double kThinnest = 0.0007;
constexpr double kWidest = 0.0045;
constexpr double kSplashCell = 0.9;
constexpr double kPoolCell = 7.0;
constexpr double kSplashShare = 0.36;
constexpr double kGroundReach = 220.0;
constexpr double kCells = 65536.0;
constexpr std::size_t kAmbientAt = 208;
constexpr std::size_t kSkyAmbientAt = 224;
constexpr std::size_t kLampColourAt = 240;
constexpr std::size_t kLampWayAt = 256;
constexpr std::size_t kFogParamsAt = 288;
constexpr std::size_t kFogColourAt = 304;
constexpr std::size_t kExposureAt = 324;
constexpr float kBrightest = 64.0f;

constexpr Shape kRainShapes[kWeatherSheets] = {{2.2, 1.50, 2.6, 0.80, 36.0, 0.11, 0.37, 0.17, 0.35, 0.0},
                                               {5.0, 1.25, 3.0, 0.85, 38.0, 0.12, 1.21, 0.21, 0.50, 0.0},
                                               {11.0, 1.00, 3.4, 0.95, 40.0, 0.13, 2.05, 0.25, 0.75, 0.0},
                                               {24.0, 0.80, 4.0, 1.10, 42.0, 0.14, 2.83, 0.24, 0.90, 0.0}};

constexpr Shape kSnowShapes[kWeatherSheets] = {{1.6, 2.40, 0.0, 0.0, 2.2, 0.30, 0.37, 0.90, 0.55, 0.12},
                                               {3.5, 1.90, 0.0, 0.0, 2.5, 0.34, 1.21, 0.86, 0.55, 0.12},
                                               {7.5, 1.45, 0.0, 0.0, 2.8, 0.38, 2.05, 0.80, 0.55, 0.12},
                                               {16.0, 1.10, 0.0, 0.0, 3.1, 0.42, 2.83, 0.72, 0.55, 0.12}};

bool Fail(std::string* why, const char* reason) {
  if (why != nullptr) *why = reason;
  return false;
}

double Dot(const double a[3], const double b[3]) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

void Cross(const double a[3], const double b[3], double out[3]) {
  out[0] = a[1] * b[2] - a[2] * b[1];
  out[1] = a[2] * b[0] - a[0] * b[2];
  out[2] = a[0] * b[1] - a[1] * b[0];
}

double Determinant3(const double a[3], const double b[3], const double c[3]) {
  double crossed[3];
  Cross(b, c, crossed);
  return Dot(a, crossed);
}

bool Invert(const double m[16], double out[16]) {
  double work[4][8];
  for (int row = 0; row < 4; ++row) {
    for (int column = 0; column < 4; ++column) {
      work[row][column] = m[row * 4 + column];
      work[row][column + 4] = row == column ? 1.0 : 0.0;
    }
  }
  for (int column = 0; column < 4; ++column) {
    int best = column;
    for (int row = column + 1; row < 4; ++row) {
      if (std::fabs(work[row][column]) > std::fabs(work[best][column])) best = row;
    }
    if (std::fabs(work[best][column]) < 1.0e-30) return false;
    if (best != column) std::swap_ranges(std::begin(work[best]), std::end(work[best]), std::begin(work[column]));
    const double pivot = work[column][column];
    for (double& value : work[column]) value /= pivot;
    for (int row = 0; row < 4; ++row) {
      if (row == column) continue;
      const double factor = work[row][column];
      if (factor == 0.0) continue;
      for (int i = 0; i < 8; ++i) work[row][i] -= factor * work[column][i];
    }
  }
  for (int row = 0; row < 4; ++row) {
    for (int column = 0; column < 4; ++column) out[row * 4 + column] = work[row][column + 4];
  }
  return true;
}

bool Unproject(const double inverse[16], double x, double y, double z, double out[3]) {
  const double clip[4] = {x, y, z, 1.0};
  double world[4];
  for (int row = 0; row < 4; ++row) {
    world[row] = 0.0;
    for (int column = 0; column < 4; ++column) world[row] += inverse[row * 4 + column] * clip[column];
  }
  if (!(std::fabs(world[3]) > 1.0e-30)) return false;
  for (int i = 0; i < 3; ++i) {
    out[i] = world[i] / world[3];
    if (!std::isfinite(out[i])) return false;
  }
  return true;
}

double Wrapped(double value, double* whole) {
  const double floor = std::floor(value);
  *whole = floor - kCells * std::floor(floor / kCells);
  return value - floor;
}

void PutFloats(unsigned char* values, std::size_t offset, const float four[4]) {
  std::memcpy(values + offset, four, 4 * sizeof(float));
}

void PutWholes(unsigned char* values, std::size_t offset, const std::int32_t four[4]) {
  std::memcpy(values + offset, four, 4 * sizeof(std::int32_t));
}

}

WeatherKind WeatherKindFor(std::string_view sky) {
  if (sky == "rain") return WeatherKind::kRain;
  if (sky == "storm") return WeatherKind::kStorm;
  if (sky == "snow") return WeatherKind::kSnow;
  return WeatherKind::kNone;
}

const char* WeatherName(WeatherKind kind) {
  switch (kind) {
    case WeatherKind::kRain:
      return "rain";
    case WeatherKind::kStorm:
      return "a storm's rain";
    case WeatherKind::kSnow:
      return "snow";
    default:
      return "the scene's shading";
  }
}

WeatherCode WeatherShader(WeatherKind kind, WeatherDepth depth) {
  if (kind == WeatherKind::kNone) {
    switch (depth) {
      case WeatherDepth::kPlain:
        return WeatherCode{kWeatherNoneDepth, std::size(kWeatherNoneDepth)};
      case WeatherDepth::kManySampled:
        return WeatherCode{kWeatherNoneDepthMany, std::size(kWeatherNoneDepthMany)};
      default:
        return WeatherCode{kWeatherNoneAlone, std::size(kWeatherNoneAlone)};
    }
  }
  const bool snow = kind == WeatherKind::kSnow;
  switch (depth) {
    case WeatherDepth::kPlain:
      return snow ? WeatherCode{kWeatherSnowDepth, std::size(kWeatherSnowDepth)}
                  : WeatherCode{kWeatherRainDepth, std::size(kWeatherRainDepth)};
    case WeatherDepth::kManySampled:
      return snow ? WeatherCode{kWeatherSnowDepthMany, std::size(kWeatherSnowDepthMany)}
                  : WeatherCode{kWeatherRainDepthMany, std::size(kWeatherRainDepthMany)};
    default:
      return snow ? WeatherCode{kWeatherSnowAlone, std::size(kWeatherSnowAlone)}
                  : WeatherCode{kWeatherRainAlone, std::size(kWeatherRainAlone)};
  }
}

bool ReadWeatherView(const float view_projection[16], WeatherView* view, std::string* why) {
  if (view_projection == nullptr || view == nullptr) return Fail(why, "there is no camera to read");
  double m[16];
  double largest = 0.0;
  for (int i = 0; i < 16; ++i) {
    m[i] = view_projection[i];
    if (!std::isfinite(m[i])) return Fail(why, "the camera's values are not numbers");
    largest = std::max(largest, std::fabs(m[i]));
  }
  if (!(largest > 0.0)) return Fail(why, "the camera's values are empty");
  const double* r0 = m;
  const double* r1 = m + 4;
  const double* r3 = m + 12;
  const double determinant = Determinant3(r0, r1, r3);
  const double scale = std::sqrt(Dot(r0, r0) * Dot(r1, r1) * Dot(r3, r3));
  if (!(std::fabs(determinant) > 1.0e-9 * scale) || !(scale > 0.0)) {
    return Fail(why, "the view is not seen from one point");
  }
  const double right[3] = {-r0[3], -r1[3], -r3[3]};
  const double columns[3][3] = {{r0[0], r1[0], r3[0]}, {r0[1], r1[1], r3[1]}, {r0[2], r1[2], r3[2]}};
  WeatherView made;
  made.eye[0] = Determinant3(right, columns[1], columns[2]) / determinant;
  made.eye[1] = Determinant3(columns[0], right, columns[2]) / determinant;
  made.eye[2] = Determinant3(columns[0], columns[1], right) / determinant;
  double inverse[16];
  if (!Invert(m, inverse)) return Fail(why, "the camera's values cannot be turned around");

  const double kDepth = 0.5;
  double middle[3];
  double left[3];
  double far_right[3];
  double top[3];
  double bottom[3];
  double first[3];
  double beside[3];
  double below[3];
  if (!Unproject(inverse, 0.0, 0.0, kDepth, middle) || !Unproject(inverse, -1.0, 0.0, kDepth, left) ||
      !Unproject(inverse, 1.0, 0.0, kDepth, far_right) || !Unproject(inverse, 0.0, 1.0, kDepth, top) ||
      !Unproject(inverse, 0.0, -1.0, kDepth, bottom) || !Unproject(inverse, -1.0, 1.0, kDepth, first) ||
      !Unproject(inverse, 1.0, 1.0, kDepth, beside) || !Unproject(inverse, -1.0, -1.0, kDepth, below)) {
    return Fail(why, "the camera's values do not lead back into the world");
  }
  const double sideways[3] = {far_right[0] - left[0], far_right[1] - left[1], far_right[2] - left[2]};
  const double downward[3] = {bottom[0] - top[0], bottom[1] - top[1], bottom[2] - top[2]};
  double axis[3];
  Cross(sideways, downward, axis);
  const double axis_length = std::sqrt(Dot(axis, axis));
  if (!(axis_length > 0.0) || !std::isfinite(axis_length)) return Fail(why, "the view has no width or height");
  for (double& part : axis) part /= axis_length;
  const double forward[3] = {middle[0] - made.eye[0], middle[1] - made.eye[1], middle[2] - made.eye[2]};
  if (Dot(forward, axis) < 0.0) {
    for (double& part : axis) part = -part;
  }
  const double ahead = Dot(forward, axis);
  if (!(ahead > 0.0) || !std::isfinite(ahead)) return Fail(why, "the view does not look away from its eye");
  const auto ray = [&made, &axis](const double point[3], double out[3]) {
    const double from_eye[3] = {point[0] - made.eye[0], point[1] - made.eye[1], point[2] - made.eye[2]};
    const double along = Dot(from_eye, axis);
    for (int i = 0; i < 3; ++i) out[i] = from_eye[i] / along;
  };
  double corner[3];
  double across[3];
  double down[3];
  ray(first, corner);
  ray(beside, across);
  ray(below, down);
  for (int i = 0; i < 3; ++i) {
    made.corner[i] = corner[i];
    made.across[i] = across[i] - corner[i];
    made.down[i] = down[i] - corner[i];
    made.axis[i] = axis[i];
  }
  const double wide = std::sqrt(Dot(made.across, made.across));
  const double tall = std::sqrt(Dot(made.down, made.down));
  if (!(wide > 0.002 && wide < 60.0 && tall > 0.002 && tall < 60.0)) return Fail(why, "the view has an unusual width");

  const double depths[2] = {0.25, 0.75};
  double reach[2];
  for (int i = 0; i < 2; ++i) {
    double point[3];
    if (!Unproject(inverse, 0.0, 0.0, depths[i], point)) return Fail(why, "the view's depth cannot be read");
    const double from_eye[3] = {point[0] - made.eye[0], point[1] - made.eye[1], point[2] - made.eye[2]};
    reach[i] = Dot(from_eye, axis);
    if (!(reach[i] > 0.0) || !std::isfinite(reach[i])) return Fail(why, "the view's depth runs an unusual way");
  }
  made.depth_scale = (1.0 / reach[1] - 1.0 / reach[0]) / (depths[1] - depths[0]);
  made.depth_offset = 1.0 / reach[0] - made.depth_scale * depths[0];
  if (!std::isfinite(made.depth_scale) || !std::isfinite(made.depth_offset) || made.depth_scale == 0.0) {
    return Fail(why, "the view's depth runs an unusual way");
  }
  for (const double part : made.eye) {
    if (!std::isfinite(part)) return Fail(why, "the eye is nowhere");
  }
  *view = made;
  return true;
}

void WeatherRay(const WeatherView& view, double u, double v, double ray[3]) {
  for (int i = 0; i < 3; ++i) ray[i] = view.corner[i] + view.across[i] * u + view.down[i] * v;
}

double WeatherReach(const WeatherView& view, double device_depth) {
  return 1.0 / std::max(device_depth * view.depth_scale + view.depth_offset, 1.0e-6);
}

SceneLight ReadSceneLight(const unsigned char block[kSceneLightBytes]) {
  SceneLight light;
  if (block == nullptr) return light;
  const auto three = [block](std::size_t at, float out[3]) {
    std::memcpy(out, block + at, 3 * sizeof(float));
    return std::isfinite(out[0]) && std::isfinite(out[1]) && std::isfinite(out[2]);
  };
  float ambient[3];
  float sky[3];
  float lamp[3];
  float way[3];
  float fog[3];
  float fog_params[4];
  float exposure = 0.0f;
  std::memcpy(&exposure, block + kExposureAt, sizeof(exposure));
  std::memcpy(fog_params, block + kFogParamsAt, sizeof(fog_params));
  if (!three(kAmbientAt, ambient) || !three(kSkyAmbientAt, sky) || !three(kLampColourAt, lamp) ||
      !three(kLampWayAt, way) || !three(kFogColourAt, fog) || !std::isfinite(exposure) || exposure < 0.001f ||
      exposure > 1000.0f) {
    return light;
  }
  const float length = std::sqrt(way[0] * way[0] + way[1] * way[1] + way[2] * way[2]);
  if (!(length > 0.5f && length < 1.5f)) return light;
  const float scale = 4.0f * exposure;
  for (int i = 0; i < 3; ++i) {
    light.to_sun[i] = -way[i] / length;
    light.sun[i] = std::min(std::max(lamp[i] * scale, 0.0f), kBrightest);
    light.ambient[i] = std::min(std::max((ambient[i] + sky[i]) * scale, 0.0f), kBrightest);
    light.fog[i] = std::min(std::max(fog[i] * scale, 0.0f), kBrightest);
  }
  light.fog_used = std::isfinite(fog_params[2]) && fog_params[2] < 0.0f;
  light.exposure = exposure;
  light.known = true;
  return light;
}

bool WeatherPlace(const WeatherView& view, const float direction[3], float place[2]) {
  const double way[3] = {direction[0], direction[1], direction[2]};
  const double along = Dot(way, view.axis);
  place[0] = 0.5f;
  place[1] = 0.5f;
  if (!(along > 1.0e-4)) return false;
  const double aa = Dot(view.across, view.across);
  const double dd = Dot(view.down, view.down);
  const double ad = Dot(view.across, view.down);
  const double size = aa * dd - ad * ad;
  if (!(size > 1.0e-18)) return false;
  const double from_corner[3] = {way[0] / along - view.corner[0], way[1] / along - view.corner[1],
                                 way[2] / along - view.corner[2]};
  const double u = (Dot(view.across, from_corner) * dd - Dot(view.down, from_corner) * ad) / size;
  const double v = (Dot(view.down, from_corner) * aa - Dot(view.across, from_corner) * ad) / size;
  if (!std::isfinite(u) || !std::isfinite(v)) return false;
  place[0] = static_cast<float>(std::min(std::max(u, -8.0), 9.0));
  place[1] = static_cast<float>(std::min(std::max(v, -8.0), 9.0));
  return true;
}

void WeatherSheets(WeatherKind kind, const WeatherView& view, std::uint32_t height, WeatherSheet sheets[kWeatherSheets]) {
  const bool snow = kind == WeatherKind::kSnow;
  const bool storm = kind == WeatherKind::kStorm;
  const double pixel = std::sqrt(Dot(view.down, view.down)) / static_cast<double>(std::max<std::uint32_t>(height, 1));
  const double bearing = snow ? 2.2 : 0.9;
  for (std::size_t k = 0; k < kWeatherSheets; ++k) {
    const Shape& shape = snow ? kSnowShapes[k] : kRainShapes[k];
    WeatherSheet& sheet = sheets[k];
    sheet.radius = shape.radius;
    sheet.half_width = std::min(shape.radius * kWidest, std::max(shape.radius * kThinnest,
                                                                 shape.radius * pixel * shape.half_pixels));
    sheet.cell = sheet.half_width * (snow ? kSnowCellsAcross : kRainCellsAcross);
    sheet.period = snow ? sheet.cell * 0.7 : shape.period;
    sheet.length = snow ? sheet.half_width : shape.length;
    sheet.speed = shape.speed * (storm ? 1.25 : 1.0);
    const double lean = shape.lean * (storm ? 3.2 : 1.0);
    sheet.lean[0] = snow ? 0.0 : lean * std::cos(bearing);
    sheet.lean[1] = snow ? 0.0 : lean * std::sin(bearing);
    sheet.drift[0] = snow ? lean * sheet.speed * std::cos(bearing) : 0.0;
    sheet.drift[1] = snow ? lean * sheet.speed * std::sin(bearing) : 0.0;
    sheet.turn = shape.turn;
    sheet.alpha = shape.alpha * (storm ? 1.1 : 1.0);
    sheet.keep = storm ? std::min(1.0, shape.keep * 1.6) : shape.keep;
    sheet.sway = shape.sway;
  }
}

void FillWeatherValues(WeatherKind kind, const WeatherView& view, double seconds, std::uint32_t width,
                       std::uint32_t height, const ShaderLook& look, const SceneLight& light, const SceneAir& air,
                       unsigned char values[kWeatherBytes], float enlarged) {
  std::memset(values, 0, kWeatherBytes);
  const bool snow = kind == WeatherKind::kSnow;
  const bool storm = kind == WeatherKind::kStorm;
  const bool falls = kind != WeatherKind::kNone;
  {
    const float luma[3] = {0.2126f, 0.7152f, 0.0722f};
    float sun_lum = 0.0f;
    float ambient_lum = 0.0f;
    for (int i = 0; i < 3; ++i) {
      sun_lum += light.sun[i] * luma[i];
      ambient_lum += light.ambient[i] * luma[i];
    }
    const float overcast = storm ? 0.0f : (kind == WeatherKind::kRain ? 0.15f : (snow ? 0.35f : 1.0f));
    const float direct = light.known && sun_lum > 0.0f ? overcast * sun_lum / (sun_lum + ambient_lum + 1.0e-4f) : 0.0f;
    float place[2] = {0.5f, 0.5f};
    const bool ahead = light.known && WeatherPlace(view, light.to_sun, place);
    float colour[3];
    for (int i = 0; i < 3; ++i) {
      colour[i] = air.known ? air.colour[i]
                            : (light.fog_used ? light.fog[i] : 0.55f * light.ambient[i] + 0.12f * light.sun[i]);
    }
    const float sun[4] = {light.to_sun[0], light.to_sun[1], light.to_sun[2], direct};
    const float sun_light[4] = {light.sun[0], light.sun[1], light.sun[2], light.known ? 1.0f : 0.0f};
    const float air_colour[4] = {colour[0], colour[1], colour[2], air.known || light.known ? 1.0f : 0.0f};
    const float sun_place[4] = {place[0], place[1], ahead ? 1.0f : 0.0f,
                                static_cast<float>(std::max<std::uint32_t>(width, 1)) /
                                    static_cast<float>(std::max<std::uint32_t>(height, 1))};
    const float shade[4] = {look.ambient_occlusion, look.global_illumination, look.reflections,
                            light.known ? look.contact_shadows : 0.0f};
    const float lens[4] = {look.depth_of_field, light.known ? look.god_rays : 0.0f, look.lens_flare, look.fog};
    const float veil = storm ? 0.70f : (kind == WeatherKind::kRain ? 0.55f : (snow ? 0.45f : 0.0f));
    const float tone[4] = {look.tone, look.reflections > 0.0f ? (look.reflect_everything ? 2.0f : 1.0f) : 0.0f, veil,
                           std::isfinite(enlarged) && enlarged > 0.0f ? enlarged : 0.0f};
    PutFloats(values, 480, sun);
    PutFloats(values, 496, sun_light);
    PutFloats(values, 512, air_colour);
    PutFloats(values, 528, sun_place);
    PutFloats(values, 544, shade);
    PutFloats(values, 560, lens);
    PutFloats(values, 576, tone);
  }
  const double t = std::fmod(std::max(seconds, 0.0), kWeatherWrapSeconds);
  const float ray[4] = {static_cast<float>(view.corner[0]), static_cast<float>(view.corner[1]),
                        static_cast<float>(view.corner[2]), static_cast<float>(view.depth_scale)};
  const float across[4] = {static_cast<float>(view.across[0]), static_cast<float>(view.across[1]),
                           static_cast<float>(view.across[2]), static_cast<float>(view.depth_offset)};
  const float down[4] = {static_cast<float>(view.down[0]), static_cast<float>(view.down[1]),
                         static_cast<float>(view.down[2]), static_cast<float>(t)};
  PutFloats(values, 0, ray);
  PutFloats(values, 16, across);
  PutFloats(values, 32, down);

  const double gust = storm ? 1.0 + 0.30 * std::sin(t * 0.53 + 1.3) * std::sin(t * 0.17 + 0.4)
                            : 0.86 + 0.14 * std::sin(t * 0.37 + 1.3) * std::sin(t * 0.11);
  const double strength = falls ? (storm ? 1.45 : 1.0) * (snow ? 1.0 : gust) : 0.0;
  const float amount[4] = {static_cast<float>(strength), storm ? 1.0f : 0.9f, snow ? 0.5f : (storm ? 1.0f : 0.85f),
                           static_cast<float>(kGroundReach)};
  PutFloats(values, 48, amount);
  const float rain_light[4] = {0.40f, 0.44f, 0.50f, 2.4f};
  const float storm_light[4] = {0.34f, 0.38f, 0.44f, 2.4f};
  const float snow_light[4] = {0.86f, 0.89f, 0.95f, 3.5f};
  PutFloats(values, 64, snow ? snow_light : (storm ? storm_light : rain_light));

  double splash_x = 0.0;
  double splash_z = 0.0;
  double pool_x = 0.0;
  double pool_z = 0.0;
  const float ground[4] = {static_cast<float>(Wrapped(view.eye[0] / kSplashCell, &splash_x)),
                           static_cast<float>(Wrapped(view.eye[2] / kSplashCell, &splash_z)),
                           static_cast<float>(Wrapped(view.eye[0] / kPoolCell, &pool_x)),
                           static_cast<float>(Wrapped(view.eye[2] / kPoolCell, &pool_z))};
  const std::int32_t ground_cell[4] = {static_cast<std::int32_t>(splash_x), static_cast<std::int32_t>(splash_z),
                                       static_cast<std::int32_t>(pool_x), static_cast<std::int32_t>(pool_z)};
  PutFloats(values, 80, ground);
  PutWholes(values, 96, ground_cell);
  const double splash_seconds = storm ? 0.6 : 0.9;
  double lap = 0.0;
  const double lap_share = Wrapped(t / splash_seconds, &lap);
  const std::int32_t count[4] = {static_cast<std::int32_t>(lap), 0, 0, 0};
  PutWholes(values, 112, count);
  const float beat[4] = {static_cast<float>(lap_share), static_cast<float>(1.0 / kSplashShare), storm ? 0.9f : 0.6f,
                         0.0f};
  PutFloats(values, 128, beat);
  const float size[4] = {static_cast<float>(std::max<std::uint32_t>(width, 1)),
                         static_cast<float>(std::max<std::uint32_t>(height, 1)), static_cast<float>(1.0 / kSplashCell),
                         static_cast<float>(1.0 / kPoolCell)};
  PutFloats(values, 144, size);

  WeatherSheet sheets[kWeatherSheets];
  WeatherSheets(kind, view, height, sheets);
  for (std::size_t k = 0; k < kWeatherSheets; ++k) {
    const WeatherSheet& sheet = sheets[k];
    const double c = std::cos(sheet.turn) / sheet.cell;
    const double s = std::sin(sheet.turn) / sheet.cell;
    const double flat[2] = {view.eye[0] - sheet.lean[0] * view.eye[1] - sheet.drift[0] * t,
                            view.eye[2] - sheet.lean[1] * view.eye[1] - sheet.drift[1] * t};
    double cell_x = 0.0;
    double cell_y = 0.0;
    double cell_v = 0.0;
    const float place[4] = {static_cast<float>(Wrapped(c * flat[0] - s * flat[1], &cell_x)),
                            static_cast<float>(Wrapped(s * flat[0] + c * flat[1], &cell_y)),
                            static_cast<float>(Wrapped((view.eye[1] + sheet.speed * t) / sheet.period, &cell_v)),
                            static_cast<float>(sheet.radius)};
    const std::int32_t cell[4] = {static_cast<std::int32_t>(cell_x), static_cast<std::int32_t>(cell_y),
                                  static_cast<std::int32_t>(cell_v), static_cast<std::int32_t>(k + 1)};
    const float grid[4] = {static_cast<float>(c), static_cast<float>(-s), static_cast<float>(s), static_cast<float>(c)};
    const float lean[4] = {static_cast<float>(sheet.lean[0]), static_cast<float>(sheet.lean[1]),
                           static_cast<float>(1.0 / sheet.period), static_cast<float>(sheet.length / sheet.period)};
    const float look[4] = {static_cast<float>(sheet.half_width / sheet.cell), static_cast<float>(sheet.alpha),
                           static_cast<float>(sheet.keep), static_cast<float>(sheet.sway)};
    PutFloats(values, 160 + 16 * k, place);
    PutWholes(values, 224 + 16 * k, cell);
    PutFloats(values, 288 + 16 * k, grid);
    PutFloats(values, 352 + 16 * k, lean);
    PutFloats(values, 416 + 16 * k, look);
  }
}

}
