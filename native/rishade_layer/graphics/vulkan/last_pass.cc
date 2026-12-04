// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#include "graphics/vulkan/last_pass.h"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <unordered_map>

#include "graphics/vulkan/shader_graft.h"
#include "graphics/vulkan/spirv_edit.h"

namespace rishade::vulkan {

namespace {

using namespace spirv;

enum : std::uint32_t { kFAbs = 4, kSqrt = 31, kFMax = 40, kFMin = 37, kFClamp = 43, kFMix = 46, kSmoothStep = 49, kLength = 66 };

constexpr std::uint32_t kModelFragment = 4;
constexpr std::uint32_t kCapabilityDerivativeControl = 51;
constexpr std::uint32_t kFirstTypeOp = 19;
constexpr std::uint32_t kLastTypeOp = 39;
constexpr std::uint32_t kListsEveryGlobal = 0x00010400u;
constexpr float kLuma[3] = {0.2126f, 0.7152f, 0.0722f};
constexpr float kVignetteStart = 0.50f;
constexpr float kVignetteEnd = 1.45f;

float SharpenAmount(const ShaderLook& look) { return 1.3f * look.sharpen; }
float SharpenLimit(const ShaderLook& look) { return 0.012f + 0.016f * look.sharpen; }
float ContrastMix(const ShaderLook& look) { return 0.75f * look.contrast; }
float VibranceBoost(const ShaderLook& look) { return 0.9f * look.vibrance; }
float VignetteDepth(const ShaderLook& look) { return 0.55f * look.vignette; }
double MotionSeconds(const ShaderLook& look) { return 0.012 + 0.036 * look.motion_blur; }

void WarmthGains(const ShaderLook& look, float gains[3]) {
  const float raw[3] = {1.0f + 0.10f * look.warmth, 1.0f + 0.01f * look.warmth, 1.0f - 0.13f * look.warmth};
  const float luma = raw[0] * kLuma[0] + raw[1] * kLuma[1] + raw[2] * kLuma[2];
  for (int i = 0; i < 3; ++i) gains[i] = raw[i] / luma;
}

float Clamp(float value, float low, float high) { return std::min(high, std::max(low, value)); }

struct Decor {
  std::int64_t location = -1;
  std::int64_t set = -1;
  std::int64_t binding = -1;
  bool builtin = false;
};

struct Pointer {
  std::uint32_t storage = 0;
  std::uint32_t pointee = 0;
};

struct Variable {
  std::uint32_t pointer = 0;
  std::uint32_t storage = 0;
};

struct Vector {
  std::uint32_t component = 0;
  std::uint32_t count = 0;
};

struct Parsed {
  std::uint32_t version = 0;
  std::uint32_t bound = 0;
  std::size_t first_type = 0;
  std::uint32_t picture_pointer = 0;
  std::uint32_t picture_type = 0;
  std::size_t first_function = 0;
  std::size_t entry_at = 0;
  std::uint32_t entry_function = 0;
  std::vector<std::size_t> modes;
  std::uint32_t void_type = 0;
  std::uint32_t function_type = 0;
  std::uint32_t float_type = 0;
  std::uint32_t int_type = 0;
  std::uint32_t ext = 0;
  std::uint32_t vec[5] = {0, 0, 0, 0, 0};
  std::uint32_t uniform_vec4_pointer = 0;
  std::uint32_t coordinate = 0;
  std::uint32_t colour = 0;
  std::uint32_t block = 0;
  std::uint32_t coordinate_load = 0;
  int coordinate_loads = 0;
  std::size_t sample_at = 0;
  bool fine_derivatives = false;
};

bool Fail(std::string* why, const char* reason) {
  if (why != nullptr) *why = reason;
  return false;
}

bool Read(const std::uint32_t* words, std::size_t count, Parsed* out, std::string* why) {
  if (words == nullptr || count < 6 || words[0] != kMagic) return Fail(why, "it is not SPIR-V");
  Parsed parsed;
  parsed.version = words[1];
  parsed.bound = words[3];
  if (parsed.bound == 0 || parsed.bound > kLargestBound) return Fail(why, "its id bound is out of range");
  std::unordered_map<std::uint32_t, Decor> decor;
  std::unordered_map<std::uint32_t, Pointer> pointers;
  std::unordered_map<std::uint32_t, Variable> variables;
  std::unordered_map<std::uint32_t, Vector> vectors;
  std::unordered_map<std::uint32_t, std::vector<std::uint32_t>> structs;
  std::unordered_map<std::uint32_t, std::uint32_t> loads;
  std::vector<std::pair<std::size_t, std::uint32_t>> modes;
  std::vector<std::uint32_t> listed;
  bool resolved = false;
  std::size_t at = 5;
  while (at < count) {
    const std::uint32_t length = words[at] >> 16;
    const std::uint32_t op = words[at] & 0xFFFFu;
    if (length == 0 || length > count - at) return Fail(why, "an instruction runs past its end");
    const std::uint32_t* a = words + at + 1;
    const std::uint32_t n = length - 1;
    if (parsed.first_type == 0 && op >= kFirstTypeOp && op <= kLastTypeOp) parsed.first_type = at;
    if (op == kCapability && n >= 1 && a[0] == kCapabilityDerivativeControl) parsed.fine_derivatives = true;
    if (op == kFunction && !resolved) {
      resolved = true;
      parsed.first_function = at;
      for (const auto& vector : vectors) {
        if (vector.second.component == parsed.float_type && vector.second.count >= 2 && vector.second.count <= 4) {
          parsed.vec[vector.second.count] = vector.first;
        }
      }
      for (const std::uint32_t id : listed) {
        const auto variable = variables.find(id);
        if (variable == variables.end()) continue;
        const auto pointer = pointers.find(variable->second.pointer);
        if (pointer == pointers.end()) continue;
        const Decor where = decor[id];
        if (where.builtin || where.location != 0) continue;
        if (variable->second.storage == kStorageInput && parsed.vec[2] != 0 && pointer->second.pointee == parsed.vec[2]) {
          parsed.coordinate = id;
        }
        if (variable->second.storage == kStorageOutput && parsed.vec[4] != 0 &&
            pointer->second.pointee == parsed.vec[4]) {
          parsed.colour = id;
        }
      }
      for (const auto& variable : variables) {
        if (variable.second.storage != kStorageUniform) continue;
        const Decor where = decor[variable.first];
        if (where.set != 0 || where.binding != 1) continue;
        const auto pointer = pointers.find(variable.second.pointer);
        if (pointer == pointers.end()) continue;
        const auto outer = structs.find(pointer->second.pointee);
        if (outer == structs.end() || outer->second.empty()) continue;
        const auto inner = structs.find(outer->second[0]);
        if (inner == structs.end() || inner->second.size() < 2 || parsed.vec[4] == 0 ||
            inner->second[1] != parsed.vec[4]) {
          continue;
        }
        parsed.block = variable.first;
      }
      for (const auto& pointer : pointers) {
        if (pointer.second.storage == kStorageUniform && parsed.vec[4] != 0 && pointer.second.pointee == parsed.vec[4]) {
          parsed.uniform_vec4_pointer = pointer.first;
        }
      }
    }
    switch (op) {
      case kExtInstImport: {
        static const char kName[] = "GLSL.std.450";
        if (n >= 5 && std::memcmp(a + 1, kName, sizeof(kName)) == 0) parsed.ext = a[0];
        break;
      }
      case kEntryPoint: {
        if (n < 3 || a[0] != kModelFragment || parsed.entry_function != 0) break;
        parsed.entry_function = a[1];
        parsed.entry_at = at;
        std::uint32_t name_end = 2;
        while (name_end < n && (a[name_end] & 0xFF000000u) != 0) ++name_end;
        for (std::uint32_t i = name_end + 1; i < n; ++i) listed.push_back(a[i]);
        break;
      }
      case kExecutionMode:
        if (n >= 2) modes.emplace_back(at, a[0]);
        break;
      case kDecorate: {
        if (n < 2) break;
        Decor& where = decor[a[0]];
        if (a[1] == kDecorationBuiltIn) where.builtin = true;
        if (n < 3) break;
        if (a[1] == kDecorationLocation) where.location = a[2];
        if (a[1] == kDecorationSet) where.set = a[2];
        if (a[1] == kDecorationBinding) where.binding = a[2];
        break;
      }
      case kTypeVoid:
        if (n >= 1) parsed.void_type = a[0];
        break;
      case kTypeInt:
        if (n >= 3 && a[1] == 32 && parsed.int_type == 0) parsed.int_type = a[0];
        break;
      case kTypeFloat:
        if (n >= 2 && a[1] == 32) parsed.float_type = a[0];
        break;
      case kTypeVector:
        if (n >= 3) vectors[a[0]] = Vector{a[1], a[2]};
        break;
      case kTypeStruct:
        if (n >= 1) structs[a[0]] = std::vector<std::uint32_t>(a + 1, a + n);
        break;
      case kTypePointer:
        if (n >= 3) pointers[a[0]] = Pointer{a[1], a[2]};
        break;
      case kTypeFunction:
        if (n == 2 && parsed.void_type != 0 && a[1] == parsed.void_type) parsed.function_type = a[0];
        break;
      case kVariable:
        if (n >= 3) variables[a[1]] = Variable{a[0], a[2]};
        break;
      case kLoad:
        if (n < 3) break;
        loads[a[1]] = a[2];
        if (parsed.coordinate != 0 && a[2] == parsed.coordinate) {
          parsed.coordinate_load = a[1];
          ++parsed.coordinate_loads;
        }
        break;
      case kImageSampleImplicitLod: {
        if (parsed.sample_at != 0 || n != 4 || parsed.coordinate_load == 0 || a[3] != parsed.coordinate_load ||
            a[0] != parsed.vec[4]) {
          break;
        }
        const auto loaded = loads.find(a[2]);
        if (loaded == loads.end()) break;
        const Decor where = decor[loaded->second];
        if (where.set != 1 || where.binding != 0) break;
        parsed.sample_at = at;
        const auto variable = variables.find(loaded->second);
        if (variable == variables.end()) break;
        const auto pointer = pointers.find(variable->second.pointer);
        if (pointer == pointers.end()) break;
        parsed.picture_pointer = variable->second.pointer;
        parsed.picture_type = pointer->second.pointee;
        break;
      }
      default:
        break;
    }
    at += length;
  }
  if (parsed.entry_function == 0 || parsed.first_function == 0) return Fail(why, "it has no pixel shader entry");
  if (parsed.float_type == 0 || parsed.vec[4] == 0) return Fail(why, "it has no colour type");
  if (parsed.void_type == 0 || parsed.function_type == 0) return Fail(why, "its entry has an unusual type");
  for (const auto& mode : modes) {
    if (mode.second == parsed.entry_function) parsed.modes.push_back(mode.first);
  }
  *out = parsed;
  return true;
}

std::uint32_t SharpenStep(Writer& body, Globals& globals, const Parsed& parsed, const ShaderLook& look,
                          std::uint32_t image, std::uint32_t original, std::uint32_t vec3, std::uint32_t luma) {
  const std::uint32_t float_type = parsed.float_type;
  const std::uint32_t vec2 = parsed.vec[2];
  const std::uint32_t vec4 = parsed.vec[4];
  const std::uint32_t at = parsed.coordinate_load;
  const std::uint32_t zero = globals.Float(0.0f);
  const std::uint32_t quarter = globals.Float(0.25f);
  const std::uint32_t amount = globals.Float(SharpenAmount(look));
  const std::uint32_t low = globals.Float(-SharpenLimit(look));
  const std::uint32_t high = globals.Float(SharpenLimit(look));
  const std::uint32_t dx = body.Value(kDPdx, vec2, {at});
  const std::uint32_t dy = body.Value(kDPdy, vec2, {at});
  const std::uint32_t right = body.Value(kImageSampleImplicitLod, vec4, {image, body.Value(kFAdd, vec2, {at, dx})});
  const std::uint32_t left = body.Value(kImageSampleImplicitLod, vec4, {image, body.Value(kFSub, vec2, {at, dx})});
  const std::uint32_t down = body.Value(kImageSampleImplicitLod, vec4, {image, body.Value(kFAdd, vec2, {at, dy})});
  const std::uint32_t up = body.Value(kImageSampleImplicitLod, vec4, {image, body.Value(kFSub, vec2, {at, dy})});
  const std::uint32_t across = body.Value(kFAdd, vec4, {right, left});
  const std::uint32_t along = body.Value(kFAdd, vec4, {down, up});
  const std::uint32_t sum = body.Value(kFAdd, vec4, {across, along});
  const std::uint32_t mean = body.Value(kVectorTimesScalar, vec4, {sum, quarter});
  const std::uint32_t apart = body.Value(kFSub, vec4, {original, mean});
  const std::uint32_t apart3 = body.Value(kVectorShuffle, vec3, {apart, apart, 0, 1, 2});
  const std::uint32_t edge = body.Value(kDot, float_type, {apart3, luma});
  const std::uint32_t scaled = body.Value(kFMul, float_type, {edge, amount});
  const std::uint32_t held = body.Ext(float_type, parsed.ext, kFClamp, {scaled, low, high});
  return body.Value(kCompositeConstruct, vec4, {held, held, held, zero});
}

}

ShaderLook ShaderLookFrom(const ShaderStrengths& strengths) {
  const auto part = [&strengths](std::size_t index) {
    return Clamp(static_cast<float>(strengths[index]) / static_cast<float>(kShaderStrengthMax), 0.0f, 1.0f);
  };
  ShaderLook look;
  look.sharpen = part(0);
  look.vibrance = part(1);
  look.contrast = part(2);
  look.warmth = part(3);
  look.vignette = part(4);
  look.bloom = part(5);
  look.motion_blur = part(6);
  look.ambient_occlusion = part(7);
  look.reflections = part(8);
  look.global_illumination = part(9);
  look.tone = part(10);
  look.god_rays = part(11);
  look.contact_shadows = part(12);
  look.depth_of_field = part(13);
  look.lens_flare = part(14);
  look.fog = part(15);
  return look;
}

std::string SceneLookText(const ShaderLook& look) {
  std::string text;
  const auto add = [&text](const char* name, float strength) {
    if (strength <= 0.0f) return;
    char part[64];
    std::snprintf(part, sizeof(part), "%s%s %d%%", text.empty() ? "" : ", ", name,
                  static_cast<int>(std::lround(strength * 100.0f)));
    text += part;
  };
  add("ambient occlusion", look.ambient_occlusion);
  add("reflections", look.reflections);
  if (look.reflections > 0.0f && look.reflect_everything) text += " on every surface";
  add("global illumination", look.global_illumination);
  add("tone mapping", look.tone);
  add("god rays", look.god_rays);
  add("contact shadows", look.contact_shadows);
  add("depth of field", look.depth_of_field);
  add("lens flare", look.lens_flare);
  add("fog", look.fog);
  return text;
}

std::string ShaderLookText(const ShaderLook& look, const LastPassDone& done) {
  std::string text;
  const auto add = [&text](const char* name, float strength, bool applied) {
    if (strength <= 0.0f || !applied) return;
    char part[48];
    std::snprintf(part, sizeof(part), "%s%s %d%%", text.empty() ? "" : ", ", name,
                  static_cast<int>(std::lround(strength * 100.0f)));
    text += part;
  };
  add("sharpen", look.sharpen, done.sharpen);
  add("vibrance", look.vibrance, done.colour);
  add("contrast", look.contrast, done.colour);
  add("warmth", look.warmth, done.colour);
  add("vignette", look.vignette, done.vignette);
  add("bloom", look.bloom, done.bloom);
  add("motion blur", look.motion_blur, done.motion_blur);
  return text;
}

bool IsLastPassShader(std::string_view fragment_name) {
  return fragment_name.rfind("ImageProcess", 0) == 0 && fragment_name.find("Alpha") == std::string_view::npos;
}

LastPassShape LastPassShapeFor(std::string_view vertex_name, std::string_view fragment_name) {
  LastPassShape shape;
  shape.linear = fragment_name.find("Linear") != std::string_view::npos;
  shape.whole_view = vertex_name == "PassThroughViewportVS" && IsLastPassShader(fragment_name);
  return shape;
}

bool EditLastPass(const std::uint32_t* words, std::size_t count, const ShaderLook& look, const LastPassShape& shape,
                  const LastPassJoin& join, std::vector<std::uint32_t>* edited, LastPassDone* done, std::string* why) {
  if (edited == nullptr) return Fail(why, "there is nowhere to put the result");
  const bool wants_history = join.history && look.motion_blur > 0.0f;
  const bool wants_bloom = join.bloom && look.bloom > 0.0f;
  const bool wants_weather = join.Weather();
  if (!look.Plain() && !wants_history && !wants_bloom && !wants_weather) return Fail(why, "no shader is switched on");
  Parsed parsed;
  if (!Read(words, count, &parsed, why)) return false;

  const bool reads_once = parsed.sample_at != 0 && parsed.coordinate_loads == 1 && parsed.ext != 0;
  const bool joins = reads_once && parsed.first_type != 0 && parsed.first_type < parsed.first_function &&
                     parsed.picture_pointer != 0 && parsed.picture_type != 0 && parsed.version < kListsEveryGlobal;
  LastPassDone made;
  made.sharpen = look.sharpen > 0.0f && reads_once && parsed.vec[2] != 0;
  made.colour = look.Colour() && parsed.colour != 0 && parsed.ext != 0;
  made.vignette = look.vignette > 0.0f && shape.whole_view && parsed.colour != 0 && parsed.ext != 0 &&
                  parsed.coordinate != 0 && parsed.block != 0 && parsed.vec[2] != 0;
  made.motion_blur = wants_history && joins;
  made.bloom = wants_bloom && joins;
  made.weather = wants_weather && joins && shape.whole_view && parsed.block != 0 && parsed.vec[2] != 0;
  if ((wants_history || wants_bloom || wants_weather) && !joins) {
    return Fail(why, "it does not read its picture the way RiShade knows");
  }
  if (wants_weather && !made.weather) return Fail(why, "it does not finish a whole view the way RiShade knows");
  if (!made.Any()) return Fail(why, "it does not read or write its picture the way RiShade knows");

  std::uint32_t next = parsed.bound;
  Globals globals(&next, parsed.float_type);
  if (parsed.first_type != 0) globals.Know(words, parsed.first_type, parsed.first_function);
  const std::uint32_t float_type = parsed.float_type;
  const std::uint32_t vec2 = parsed.vec[2];
  const std::uint32_t vec4 = parsed.vec[4];
  const std::uint32_t vec3 = parsed.vec[3] != 0 ? parsed.vec[3] : globals.Type(kTypeVector, {float_type, 3});
  const std::uint32_t zero = globals.Float(0.0f);
  const std::uint32_t one = globals.Float(1.0f);
  const std::uint32_t luma = globals.Vec(vec3, {kLuma[0], kLuma[1], kLuma[2]});

  std::vector<std::uint32_t> decorations;
  const auto picture = [&globals, &decorations, &parsed, &join](std::uint32_t binding) {
    const std::uint32_t id = globals.Picture(parsed.picture_pointer);
    const std::uint32_t placed[2][4] = {{(4u << 16) | kDecorate, id, kDecorationSet, join.set},
                                        {(4u << 16) | kDecorate, id, kDecorationBinding, binding}};
    for (const auto& line : placed) decorations.insert(decorations.end(), std::begin(line), std::end(line));
    return id;
  };
  const std::uint32_t history_picture = made.motion_blur ? picture(kJoinHistoryBinding) : 0;
  const std::uint32_t bloom_picture = made.bloom ? picture(kJoinBloomBinding) : 0;
  GraftedShader weather;
  if (made.weather) {
    if (!GraftShader(join.weather, join.weather_words, parsed.version, parsed.ext, join.set, &globals, &weather, why)) {
      return false;
    }
    const std::uint32_t given[3] = {vec4, vec2, vec2};
    bool fits = weather.inputs[0] != 0 && weather.outputs[0] != 0 && weather.output_types[0] == vec4 &&
                weather.inputs[3] == 0 && weather.outputs[1] == 0;
    for (int i = 0; i < 3; ++i) fits = fits && (weather.inputs[i] == 0 || weather.input_types[i] == given[i]);
    if (!fits) return Fail(why, "RiShade's own shader code takes other values than the last step gives it");
    decorations.insert(decorations.end(), weather.annotations.begin(), weather.annotations.end());
  }

  std::vector<std::uint32_t> inside;
  std::uint32_t original = 0;
  if (made.sharpen || made.motion_blur || made.bloom || made.weather) {
    Writer body(&inside, &next);
    const std::uint32_t at = parsed.coordinate_load;
    const std::uint32_t result = words[parsed.sample_at + 2];
    original = next++;
    std::uint32_t current = original;
    const std::uint32_t edges =
        made.sharpen ? SharpenStep(body, globals, parsed, look, words[parsed.sample_at + 3], original, vec3, luma) : 0;
    if (made.motion_blur) {
      const std::uint32_t shown = globals.Float(ShaderMotionShown(look));
      const std::uint32_t loaded = body.Value(kLoad, parsed.picture_type, {history_picture});
      const std::uint32_t before = body.Value(kImageSampleImplicitLod, vec4, {loaded, at});
      const std::uint32_t moved = body.Value(kCompositeExtract, float_type, {before, 3});
      const std::uint32_t share = body.Value(kFMul, float_type, {moved, shown});
      const std::uint32_t weights = body.Value(kCompositeConstruct, vec4, {share, share, share, zero});
      current = body.Ext(vec4, parsed.ext, kFMix, {current, before, weights});
    }
    if (made.sharpen) current = body.Value(kFAdd, vec4, {current, edges});
    if (made.bloom) {
      const std::uint32_t gain = globals.Float(0.25f * ShaderBloomGain(look));
      const std::uint32_t loaded = body.Value(kLoad, parsed.picture_type, {bloom_picture});
      const std::uint32_t glow = body.Value(kImageSampleImplicitLod, vec4, {loaded, at});
      const std::uint32_t glow3 = body.Value(kVectorShuffle, vec3, {glow, glow, 0, 1, 2});
      const std::uint32_t rgb = body.Value(kVectorShuffle, vec3, {current, current, 0, 1, 2});
      const std::uint32_t squared = body.Value(kFMul, vec3, {rgb, rgb});
      const std::uint32_t added = body.Value(kVectorTimesScalar, vec3, {glow3, gain});
      const std::uint32_t root = body.Ext(vec3, parsed.ext, kSqrt, {body.Value(kFAdd, vec3, {squared, added})});
      const std::uint32_t more = body.Value(kFSub, vec3, {root, body.Ext(vec3, parsed.ext, kFAbs, {rgb})});
      const std::uint32_t lit = body.Value(kFAdd, vec3, {rgb, more});
      const std::uint32_t r = body.Value(kCompositeExtract, float_type, {lit, 0});
      const std::uint32_t g = body.Value(kCompositeExtract, float_type, {lit, 1});
      const std::uint32_t b = body.Value(kCompositeExtract, float_type, {lit, 2});
      const std::uint32_t a = body.Value(kCompositeExtract, float_type, {current, 3});
      current = body.Value(kCompositeConstruct, vec4, {r, g, b, a});
    }
    if (made.weather) {
      const std::uint32_t int_type = parsed.int_type != 0 ? parsed.int_type : globals.Type(kTypeInt, {32, 1});
      const std::uint32_t pointer = parsed.uniform_vec4_pointer != 0
                                        ? parsed.uniform_vec4_pointer
                                        : globals.Type(kTypePointer, {kStorageUniform, vec4});
      const std::uint32_t first = globals.Whole(int_type, 0);
      const std::uint32_t second = globals.Whole(int_type, 1);
      const std::uint32_t least2 = globals.Vec(vec2, {0.0001f, 0.0001f});
      const std::uint32_t place = body.Value(kAccessChain, pointer, {parsed.block, first, second});
      const std::uint32_t values = body.Value(kLoad, vec4, {place});
      const std::uint32_t scale =
          body.Ext(vec2, parsed.ext, kFMax, {body.Value(kVectorShuffle, vec2, {values, values, 0, 1}), least2});
      const std::uint32_t screen = body.Value(kFDiv, vec2, {at, scale});
      body.Put(kStore, {weather.inputs[0], current});
      if (weather.inputs[1] != 0) body.Put(kStore, {weather.inputs[1], at});
      if (weather.inputs[2] != 0) body.Put(kStore, {weather.inputs[2], screen});
      body.Value(kFunctionCall, parsed.void_type, {weather.entry});
      current = body.Value(kLoad, vec4, {weather.outputs[0]});
    }
    body.Put(kCopyObject, {vec4, result, current});
  }

  std::vector<std::uint32_t> wrapper;
  std::uint32_t entry = 0;
  if (made.colour || made.vignette) {
    Writer body(&wrapper, &next);
    const std::uint32_t ext = parsed.ext;
    entry = next++;
    body.Put(kFunction, {parsed.void_type, entry, 0, parsed.function_type});
    body.Put(kLabel, {next++});
    body.Value(kFunctionCall, parsed.void_type, {parsed.entry_function});
    const std::uint32_t written = body.Value(kLoad, vec4, {parsed.colour});
    std::uint32_t rgb = body.Value(kVectorShuffle, vec3, {written, written, 0, 1, 2});
    const std::uint32_t zero3 = globals.Vec(vec3, {0.0f, 0.0f, 0.0f});
    if (shape.linear) {
      rgb = body.Ext(vec3, ext, kFMax, {rgb, zero3});
      rgb = body.Ext(vec3, ext, kSqrt, {rgb});
    }
    if (made.colour && look.contrast > 0.0f) {
      const std::uint32_t one3 = globals.Vec(vec3, {1.0f, 1.0f, 1.0f});
      const std::uint32_t three3 = globals.Vec(vec3, {3.0f, 3.0f, 3.0f});
      const std::uint32_t minus_two = globals.Float(-2.0f);
      const float mix = ContrastMix(look);
      const std::uint32_t mix3 = globals.Vec(vec3, {mix, mix, mix});
      const std::uint32_t held = body.Ext(vec3, ext, kFClamp, {rgb, zero3, one3});
      const std::uint32_t squared = body.Value(kFMul, vec3, {held, held});
      const std::uint32_t slope = body.Value(kFAdd, vec3, {body.Value(kVectorTimesScalar, vec3, {held, minus_two}), three3});
      const std::uint32_t curved = body.Value(kFMul, vec3, {squared, slope});
      rgb = body.Ext(vec3, ext, kFMix, {held, curved, mix3});
    }
    if (made.colour && look.vibrance > 0.0f) {
      const std::uint32_t boost = globals.Float(VibranceBoost(look));
      const std::uint32_t grey = body.Value(kDot, float_type, {rgb, luma});
      const std::uint32_t r = body.Value(kCompositeExtract, float_type, {rgb, 0});
      const std::uint32_t g = body.Value(kCompositeExtract, float_type, {rgb, 1});
      const std::uint32_t b = body.Value(kCompositeExtract, float_type, {rgb, 2});
      const std::uint32_t most = body.Ext(float_type, ext, kFMax, {body.Ext(float_type, ext, kFMax, {r, g}), b});
      const std::uint32_t least = body.Ext(float_type, ext, kFMin, {body.Ext(float_type, ext, kFMin, {r, g}), b});
      const std::uint32_t spread = body.Ext(float_type, ext, kFClamp, {body.Value(kFSub, float_type, {most, least}), zero, one});
      const std::uint32_t room = body.Value(kFSub, float_type, {one, spread});
      const std::uint32_t gain = body.Value(kFAdd, float_type, {body.Value(kFMul, float_type, {room, boost}), one});
      const std::uint32_t grey3 = body.Value(kCompositeConstruct, vec3, {grey, grey, grey});
      const std::uint32_t apart = body.Value(kFSub, vec3, {rgb, grey3});
      rgb = body.Value(kFAdd, vec3, {grey3, body.Value(kVectorTimesScalar, vec3, {apart, gain})});
    }
    if (made.colour && look.warmth > 0.0f) {
      float gains[3];
      WarmthGains(look, gains);
      rgb = body.Value(kFMul, vec3, {rgb, globals.Vec(vec3, {gains[0], gains[1], gains[2]})});
    }
    if (made.vignette) {
      const std::uint32_t int_type = parsed.int_type != 0 ? parsed.int_type : globals.Type(kTypeInt, {32, 1});
      const std::uint32_t pointer = parsed.uniform_vec4_pointer != 0
                                        ? parsed.uniform_vec4_pointer
                                        : globals.Type(kTypePointer, {kStorageUniform, vec4});
      const std::uint32_t first = globals.Whole(int_type, 0);
      const std::uint32_t second = globals.Whole(int_type, 1);
      const std::uint32_t least2 = globals.Vec(vec2, {0.0001f, 0.0001f});
      const std::uint32_t half2 = globals.Vec(vec2, {0.5f, 0.5f});
      const std::uint32_t two = globals.Float(2.0f);
      const std::uint32_t start = globals.Float(kVignetteStart);
      const std::uint32_t end = globals.Float(kVignetteEnd);
      const std::uint32_t depth = globals.Float(VignetteDepth(look));
      const std::uint32_t at = body.Value(kLoad, vec2, {parsed.coordinate});
      const std::uint32_t place = body.Value(kAccessChain, pointer, {parsed.block, first, second});
      const std::uint32_t values = body.Value(kLoad, vec4, {place});
      const std::uint32_t scale = body.Ext(vec2, ext, kFMax, {body.Value(kVectorShuffle, vec2, {values, values, 0, 1}), least2});
      const std::uint32_t screen = body.Value(kFDiv, vec2, {at, scale});
      const std::uint32_t centred = body.Value(kVectorTimesScalar, vec2, {body.Value(kFSub, vec2, {screen, half2}), two});
      const std::uint32_t reach = body.Ext(float_type, ext, kLength, {centred});
      const std::uint32_t shade = body.Ext(float_type, ext, kSmoothStep, {start, end, reach});
      const std::uint32_t kept = body.Value(kFSub, float_type, {one, body.Value(kFMul, float_type, {shade, depth})});
      rgb = body.Value(kVectorTimesScalar, vec3, {rgb, kept});
    }
    if (shape.linear) rgb = body.Value(kFMul, vec3, {rgb, rgb});
    const std::uint32_t r = body.Value(kCompositeExtract, float_type, {rgb, 0});
    const std::uint32_t g = body.Value(kCompositeExtract, float_type, {rgb, 1});
    const std::uint32_t b = body.Value(kCompositeExtract, float_type, {rgb, 2});
    const std::uint32_t a = body.Value(kCompositeExtract, float_type, {written, 3});
    body.Put(kStore, {parsed.colour, body.Value(kCompositeConstruct, vec4, {r, g, b, a})});
    body.Put(kReturn, {});
    body.Put(kFunctionEnd, {});
  }

  std::vector<std::uint32_t> out;
  out.reserve(count + decorations.size() + globals.words().size() + inside.size() + wrapper.size() +
              weather.functions.size());
  if (decorations.empty()) {
    out.insert(out.end(), words, words + parsed.first_function);
  } else {
    out.insert(out.end(), words, words + parsed.first_type);
    out.insert(out.end(), decorations.begin(), decorations.end());
    out.insert(out.end(), words + parsed.first_type, words + parsed.first_function);
  }
  if (entry != 0) {
    out[parsed.entry_at + 2] = entry;
    for (const std::size_t mode : parsed.modes) out[mode + 1] = entry;
  }
  out.insert(out.end(), globals.words().begin(), globals.words().end());
  if (original != 0) {
    const std::size_t after = parsed.sample_at + 5;
    const std::size_t copied = out.size() + (parsed.sample_at - parsed.first_function);
    out.insert(out.end(), words + parsed.first_function, words + after);
    out[copied + 2] = original;
    out.insert(out.end(), inside.begin(), inside.end());
    out.insert(out.end(), words + after, words + count);
  } else {
    out.insert(out.end(), words + parsed.first_function, words + count);
  }
  out.insert(out.end(), wrapper.begin(), wrapper.end());
  out.insert(out.end(), weather.functions.begin(), weather.functions.end());
  if (next > kLargestBound) return Fail(why, "its id bound is out of range");
  out[3] = next;
  if (weather.fine_derivatives && !parsed.fine_derivatives) {
    const std::uint32_t capability[2] = {(2u << 16) | kCapability, kCapabilityDerivativeControl};
    out.insert(out.begin() + 5, std::begin(capability), std::end(capability));
  }
  *edited = std::move(out);
  if (done != nullptr) *done = made;
  return true;
}

float ShaderSharpenStep(const ShaderLook& look, const float centre[3], const float around[4][3]) {
  float edge = 0.0f;
  for (int c = 0; c < 3; ++c) {
    const float mean = (around[0][c] + around[1][c] + around[2][c] + around[3][c]) * 0.25f;
    edge += (centre[c] - mean) * kLuma[c];
  }
  return Clamp(edge * SharpenAmount(look), -SharpenLimit(look), SharpenLimit(look));
}

void ShaderColour(const ShaderLook& look, float rgb[3]) {
  if (look.contrast > 0.0f) {
    const float mix = ContrastMix(look);
    for (int c = 0; c < 3; ++c) {
      const float held = Clamp(rgb[c], 0.0f, 1.0f);
      const float curved = held * held * (3.0f - 2.0f * held);
      rgb[c] = held + (curved - held) * mix;
    }
  }
  if (look.vibrance > 0.0f) {
    const float grey = rgb[0] * kLuma[0] + rgb[1] * kLuma[1] + rgb[2] * kLuma[2];
    const float most = std::max(std::max(rgb[0], rgb[1]), rgb[2]);
    const float least = std::min(std::min(rgb[0], rgb[1]), rgb[2]);
    const float gain = (1.0f - Clamp(most - least, 0.0f, 1.0f)) * VibranceBoost(look) + 1.0f;
    for (int c = 0; c < 3; ++c) rgb[c] = grey + (rgb[c] - grey) * gain;
  }
  if (look.warmth > 0.0f) {
    float gains[3];
    WarmthGains(look, gains);
    for (int c = 0; c < 3; ++c) rgb[c] *= gains[c];
  }
}

float ShaderVignette(const ShaderLook& look, float x, float y) {
  const float dx = (x - 0.5f) * 2.0f;
  const float dy = (y - 0.5f) * 2.0f;
  const float reach = std::sqrt(dx * dx + dy * dy);
  const float t = Clamp((reach - kVignetteStart) / (kVignetteEnd - kVignetteStart), 0.0f, 1.0f);
  return 1.0f - (t * t * (3.0f - 2.0f * t)) * VignetteDepth(look);
}

float ShaderMotionShown(const ShaderLook& look) { return 0.15f + 0.50f * look.motion_blur; }

float ShaderMotionKept(const ShaderLook& look, double seconds) {
  const double passed = std::min(0.25, std::max(0.0005, seconds));
  return static_cast<float>(std::exp(-passed / MotionSeconds(look)));
}

float ShaderMotionStart(const ShaderLook&) { return 0.006f; }

float ShaderMotionRise(const ShaderLook&) { return 48.0f; }

float ShaderMotionMoved(const ShaderLook& look, const float now[3], const float then[3]) {
  const float apart = std::max(std::fabs(now[0] - then[0]),
                               std::max(std::fabs(now[1] - then[1]), std::fabs(now[2] - then[2])));
  return Clamp((apart - ShaderMotionStart(look)) * ShaderMotionRise(look), 0.0f, 1.0f);
}

float ShaderBloomThreshold(const ShaderLook&) { return 1.00f; }

float ShaderBloomKnee(const ShaderLook&) { return 0.50f; }

float ShaderBloomColour(const ShaderLook&) { return 0.70f; }

float ShaderBloomGain(const ShaderLook& look) { return 0.30f + 2.70f * look.bloom; }

void ShaderJoin(const ShaderLook& look, const LastPassJoin& join, const float history[3], float moved,
                const float bloom[3], float stored[3]) {
  if (join.history && look.motion_blur > 0.0f) {
    const float shown = ShaderMotionShown(look) * moved;
    for (int c = 0; c < 3; ++c) stored[c] = stored[c] * (1.0f - shown) + history[c] * shown;
  }
  if (join.bloom && look.bloom > 0.0f) {
    const float gain = 0.25f * ShaderBloomGain(look);
    for (int c = 0; c < 3; ++c) {
      stored[c] += std::sqrt(stored[c] * stored[c] + bloom[c] * gain) - std::fabs(stored[c]);
    }
  }
}

}
