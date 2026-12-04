// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#include "graphics/vulkan/sky_maps.h"

#include <array>
#include <atomic>
#include <cmath>
#include <thread>

namespace rishade::vulkan {

namespace {

constexpr float kTau = 6.2831853f;

std::uint32_t Mix(std::uint32_t x) {
  x ^= x >> 16;
  x *= 0x7feb352du;
  x ^= x >> 15;
  x *= 0x846ca68bu;
  x ^= x >> 16;
  return x;
}

float Unit(std::uint32_t hash) { return static_cast<float>(hash >> 8) * (1.0f / 16777216.0f); }

struct Random {
  std::uint32_t state;
  explicit Random(std::uint32_t seed) : state(seed) {}
  float Next() {
    state += 0x9e3779b9u;
    return Unit(Mix(state));
  }
  float Between(float low, float high) { return low + (high - low) * Next(); }
};

int Wrap(int value, int period) {
  value %= period;
  return value < 0 ? value + period : value;
}

std::uint32_t Cell(int x, int y, int period_x, int period_y, std::uint32_t seed) {
  const std::uint32_t wrapped_x = static_cast<std::uint32_t>(Wrap(x, period_x));
  const std::uint32_t wrapped_y = static_cast<std::uint32_t>(Wrap(y, period_y));
  return Mix(wrapped_x * 0x9e3779b1u ^ Mix(wrapped_y + seed * 0x85ebca6bu + 0x165667b1u));
}

const std::array<std::array<float, 2>, 256>& Gradients() {
  static const std::array<std::array<float, 2>, 256> table = [] {
    std::array<std::array<float, 2>, 256> made{};
    for (std::size_t i = 0; i < made.size(); ++i) {
      const float angle = kTau * (static_cast<float>(i) + 0.5f) / static_cast<float>(made.size());
      made[i] = {std::cos(angle), std::sin(angle)};
    }
    return made;
  }();
  return table;
}

float Fade(float t) { return t * t * t * (t * (t * 6.0f - 15.0f) + 10.0f); }

float Saturate(float value) { return std::min(1.0f, std::max(0.0f, value)); }

float Remap(float value, float low, float high, float out_low, float out_high) {
  return out_low + (value - low) / (high - low) * (out_high - out_low);
}

float Perlin(float x, float y, int period_x, int period_y, std::uint32_t seed) {
  const float floor_x = std::floor(x);
  const float floor_y = std::floor(y);
  const int cell_x = static_cast<int>(floor_x);
  const int cell_y = static_cast<int>(floor_y);
  const float fx = x - floor_x;
  const float fy = y - floor_y;
  const auto& gradients = Gradients();
  float corner[4];
  for (int c = 0; c < 4; ++c) {
    const int cx = c & 1;
    const int cy = c >> 1;
    const auto& gradient = gradients[Cell(cell_x + cx, cell_y + cy, period_x, period_y, seed) & 255u];
    corner[c] = gradient[0] * (fx - static_cast<float>(cx)) + gradient[1] * (fy - static_cast<float>(cy));
  }
  const float u = Fade(fx);
  const float v = Fade(fy);
  const float low = corner[0] + (corner[1] - corner[0]) * u;
  const float high = corner[2] + (corner[3] - corner[2]) * u;
  return (low + (high - low) * v) * 1.41421356f;
}

float Fbm(float u, float v, int period_x, int period_y, int octaves, float gain, std::uint32_t seed) {
  float sum = 0.0f;
  float amplitude = 0.5f;
  float total = 0.0f;
  for (int octave = 0; octave < octaves; ++octave) {
    sum += amplitude * Perlin(u * static_cast<float>(period_x), v * static_cast<float>(period_y), period_x, period_y,
                              seed + static_cast<std::uint32_t>(octave) * 131u);
    total += amplitude;
    amplitude *= gain;
    period_x *= 2;
    period_y *= 2;
  }
  return sum / total;
}

float Worley(float x, float y, int period, std::uint32_t seed) {
  const int cell_x = static_cast<int>(std::floor(x));
  const int cell_y = static_cast<int>(std::floor(y));
  float best = 4.0f;
  for (int dy = -1; dy <= 1; ++dy) {
    for (int dx = -1; dx <= 1; ++dx) {
      const std::uint32_t hash = Cell(cell_x + dx, cell_y + dy, period, period, seed);
      const float px = static_cast<float>(cell_x + dx) + Unit(hash);
      const float py = static_cast<float>(cell_y + dy) + Unit(Mix(hash + 0x68bc21ebu));
      best = std::min(best, (px - x) * (px - x) + (py - y) * (py - y));
    }
  }
  return std::min(1.0f, std::sqrt(best));
}

float Billow(float u, float v, int period, int octaves, std::uint32_t seed) {
  float sum = 0.0f;
  float amplitude = 0.5f;
  float total = 0.0f;
  for (int octave = 0; octave < octaves; ++octave) {
    sum += amplitude * (1.0f - Worley(u * static_cast<float>(period), v * static_cast<float>(period), period,
                                      seed + static_cast<std::uint32_t>(octave) * 977u));
    total += amplitude;
    amplitude *= 0.5f;
    period *= 2;
  }
  return sum / total;
}

template <typename Fn>
void ForEachRow(std::uint32_t rows, const Fn& fn) {
  const unsigned threads = std::min(8u, std::max(1u, std::thread::hardware_concurrency()));
  std::atomic<std::uint32_t> next{0};
  const auto work = [&] {
    for (;;) {
      const std::uint32_t row = next.fetch_add(1, std::memory_order_relaxed);
      if (row >= rows) return;
      fn(row);
    }
  };
  std::vector<std::thread> pool;
  for (unsigned i = 1; i < threads; ++i) pool.emplace_back(work);
  work();
  for (std::thread& thread : pool) thread.join();
}

std::uint8_t Byte(float value) { return static_cast<std::uint8_t>(Saturate(value) * 255.0f + 0.5f); }

void MakeClouds(std::uint32_t size, std::uint8_t* out) {
  ForEachRow(size, [&](std::uint32_t y) {
    const float v = (static_cast<float>(y) + 0.5f) / static_cast<float>(size);
    for (std::uint32_t x = 0; x < size; ++x) {
      const float u = (static_cast<float>(x) + 0.5f) / static_cast<float>(size);
      const float broad = Fbm(u, v, 3, 3, 6, 0.52f, 11) * 0.5f + 0.5f;
      const float billow = Billow(u, v, 5, 3, 23);
      const float shape = Remap(broad, 0.0f, 1.0f, billow * 0.55f, 1.0f);
      const float erosion = Billow(u, v, 12, 3, 47);
      const float wisps = Fbm(u, v, 20, 20, 4, 0.55f, 71) * 0.5f + 0.5f;
      const float warp_u = u + 0.045f * Fbm(u, v, 2, 2, 3, 0.5f, 83);
      const float warp_v = v + 0.045f * Fbm(u, v, 2, 2, 3, 0.5f, 89);
      const float streaks = Fbm(warp_u, warp_v, 2, 14, 5, 0.58f, 97) * 0.5f + 0.5f;
      std::uint8_t* pixel = out + (static_cast<std::size_t>(y) * size + x) * 4;
      pixel[0] = Byte(Remap(shape, 0.28f, 0.80f, 0.0f, 1.0f));
      pixel[1] = Byte(Remap(erosion, 0.25f, 0.95f, 0.0f, 1.0f));
      pixel[2] = Byte(Remap(wisps, 0.20f, 0.80f, 0.0f, 1.0f));
      pixel[3] = Byte(Remap(streaks, 0.30f, 0.72f, 0.0f, 1.0f));
    }
  });
}

void Splat(std::vector<float>* field, std::uint32_t size, float centre_x, float centre_y, float radius_x,
           float radius_y, float strength, bool streak) {
  const int reach_x = static_cast<int>(std::ceil(radius_x * 3.0f));
  const int reach_y = static_cast<int>(std::ceil(radius_y * (streak ? 1.0f : 3.0f)));
  const int base_x = static_cast<int>(std::floor(centre_x));
  const int base_y = static_cast<int>(std::floor(centre_y));
  for (int dy = -reach_y; dy <= reach_y; ++dy) {
    const float offset_y = (static_cast<float>(base_y + dy) + 0.5f - centre_y) / radius_y;
    const float along = streak ? Saturate(1.0f - offset_y * offset_y) : std::exp(-offset_y * offset_y * 1.6f);
    if (along <= 0.0f) continue;
    const std::size_t row = static_cast<std::size_t>(Wrap(base_y + dy, static_cast<int>(size))) * size;
    for (int dx = -reach_x; dx <= reach_x; ++dx) {
      const float offset_x = (static_cast<float>(base_x + dx) + 0.5f - centre_x) / radius_x;
      const float across = std::exp(-offset_x * offset_x * 1.6f);
      (*field)[row + static_cast<std::size_t>(Wrap(base_x + dx, static_cast<int>(size)))] += strength * along * across;
    }
  }
}

void MakeWeather(std::uint32_t size, std::uint8_t* out) {
  const float scale = static_cast<float>(size) / 1024.0f;
  const std::size_t count = static_cast<std::size_t>(size) * size;
  std::vector<float> rain(count, 0.0f);
  std::vector<float> snow(count, 0.0f);
  Random random(0x51a7e5u);
  const int streaks = static_cast<int>(1500.0f * scale * scale);
  for (int i = 0; i < streaks; ++i) {
    const float x = random.Between(0.0f, static_cast<float>(size));
    const float y = random.Between(0.0f, static_cast<float>(size));
    const float depth = random.Next();
    const float length = (26.0f + 90.0f * depth * depth) * scale;
    const float width = (0.55f + 0.55f * depth) * scale;
    const float strength = 0.25f + 0.75f * random.Next() * (0.4f + 0.6f * depth);
    Splat(&rain, size, x, y, std::max(0.5f, width), length * 0.5f, strength, true);
  }
  const int flakes = static_cast<int>(900.0f * scale * scale);
  for (int i = 0; i < flakes; ++i) {
    const float x = random.Between(0.0f, static_cast<float>(size));
    const float y = random.Between(0.0f, static_cast<float>(size));
    const float depth = random.Next();
    const float radius = (1.1f + 4.2f * depth * depth * depth) * scale;
    const float strength = 0.35f + 0.65f * random.Next();
    Splat(&snow, size, x, y, std::max(0.6f, radius), std::max(0.6f, radius * random.Between(1.0f, 1.25f)), strength,
          false);
  }
  ForEachRow(size, [&](std::uint32_t y) {
    const float v = (static_cast<float>(y) + 0.5f) / static_cast<float>(size);
    for (std::uint32_t x = 0; x < size; ++x) {
      const float u = (static_cast<float>(x) + 0.5f) / static_cast<float>(size);
      const std::size_t index = static_cast<std::size_t>(y) * size + x;
      const float fine = Fbm(u, v, 96, 2, 3, 0.6f, 201) * 0.5f + 0.5f;
      const float coarse = Fbm(u, v, 14, 2, 3, 0.55f, 211) * 0.5f + 0.5f;
      const float rays = Saturate(Remap(fine, 0.30f, 0.75f, 0.0f, 1.0f)) * (0.35f + 0.65f * Saturate(Remap(coarse, 0.3f, 0.7f, 0.0f, 1.0f)));
      std::uint8_t* pixel = out + index * 4;
      pixel[0] = Byte(rain[index]);
      pixel[1] = Byte(snow[index]);
      pixel[2] = static_cast<std::uint8_t>(Mix(static_cast<std::uint32_t>(index) * 0x9e3779b1u + 0x7f4a7c15u) >> 24);
      pixel[3] = Byte(rays);
    }
  });
}

void MakeStars(std::uint32_t size, std::uint8_t* out) {
  const float scale = static_cast<float>(size) / 1024.0f;
  const std::size_t count = static_cast<std::size_t>(size) * size;
  std::vector<float> red(count, 0.0f);
  std::vector<float> green(count, 0.0f);
  std::vector<float> blue(count, 0.0f);
  std::vector<float> phase(count, 0.0f);
  std::vector<float> weight(count, 0.0f);
  Random random(0x57a125u);
  const int stars = static_cast<int>(3400.0f * scale * scale);
  for (int i = 0; i < stars; ++i) {
    const float x = random.Between(0.0f, static_cast<float>(size));
    const float y = random.Between(0.0f, static_cast<float>(size));
    const float rank = random.Next();
    const float brightness = 0.10f + 0.90f * rank * rank * rank * rank * rank;
    const float radius = (0.62f + 0.95f * brightness) * scale;
    const float warmth = random.Next();
    const float tint_r = warmth > 0.72f ? 1.0f : (warmth < 0.30f ? 0.74f : 0.95f);
    const float tint_g = warmth > 0.72f ? 0.86f : (warmth < 0.30f ? 0.84f : 0.95f);
    const float tint_b = warmth > 0.72f ? 0.66f : 1.0f;
    const float twinkle = random.Next();
    const int reach = static_cast<int>(std::ceil(radius * 3.0f));
    const int base_x = static_cast<int>(std::floor(x));
    const int base_y = static_cast<int>(std::floor(y));
    for (int dy = -reach; dy <= reach; ++dy) {
      for (int dx = -reach; dx <= reach; ++dx) {
        const float offset_x = (static_cast<float>(base_x + dx) + 0.5f - x) / radius;
        const float offset_y = (static_cast<float>(base_y + dy) + 0.5f - y) / radius;
        const float glow = std::exp(-(offset_x * offset_x + offset_y * offset_y) * 1.9f) * (0.55f + 0.9f * brightness);
        if (glow < 0.004f) continue;
        const std::size_t index = static_cast<std::size_t>(Wrap(base_y + dy, static_cast<int>(size))) * size +
                                  static_cast<std::size_t>(Wrap(base_x + dx, static_cast<int>(size)));
        red[index] += glow * tint_r;
        green[index] += glow * tint_g;
        blue[index] += glow * tint_b;
        if (glow > weight[index]) {
          weight[index] = glow;
          phase[index] = twinkle;
        }
      }
    }
  }
  for (std::size_t index = 0; index < count; ++index) {
    std::uint8_t* pixel = out + index * 4;
    pixel[0] = Byte(red[index]);
    pixel[1] = Byte(green[index]);
    pixel[2] = Byte(blue[index]);
    pixel[3] = Byte(phase[index]);
  }
}

void Halve(const std::uint8_t* source, std::uint32_t source_size, std::uint8_t* target) {
  const std::uint32_t size = std::max<std::uint32_t>(1, source_size / 2);
  for (std::uint32_t y = 0; y < size; ++y) {
    for (std::uint32_t x = 0; x < size; ++x) {
      const std::uint8_t* a = source + ((static_cast<std::size_t>(y) * 2) * source_size + x * 2) * 4;
      const std::uint8_t* b = a + 4;
      const std::uint8_t* c = a + static_cast<std::size_t>(source_size) * 4;
      const std::uint8_t* d = c + 4;
      std::uint8_t* pixel = target + (static_cast<std::size_t>(y) * size + x) * 4;
      for (int channel = 0; channel < 4; ++channel) {
        pixel[channel] = static_cast<std::uint8_t>((a[channel] + b[channel] + c[channel] + d[channel] + 2) / 4);
      }
    }
  }
}

}

SkyMaps GenerateSkyMaps(std::uint32_t size) {
  SkyMaps maps;
  if (size < 64 || (size & (size - 1)) != 0 || size > 4096) return maps;
  maps.size = size;
  maps.layers = kSkyMapLayers;
  for (std::uint32_t edge = size; edge != 0; edge >>= 1) ++maps.levels;
  maps.pixels.resize(maps.Offset(maps.levels, 0));
  MakeClouds(size, maps.pixels.data() + maps.Offset(0, kSkyMapClouds));
  MakeWeather(size, maps.pixels.data() + maps.Offset(0, kSkyMapWeather));
  MakeStars(size, maps.pixels.data() + maps.Offset(0, kSkyMapStars));
  for (std::uint32_t level = 1; level < maps.levels; ++level) {
    for (std::uint32_t layer = 0; layer < maps.layers; ++layer) {
      Halve(maps.pixels.data() + maps.Offset(level - 1, layer), maps.LevelSize(level - 1),
            maps.pixels.data() + maps.Offset(level, layer));
    }
  }
  return maps;
}

}
