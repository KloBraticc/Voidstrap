// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_SKY_SHADERS_H_
#define RISHADE_GRAPHICS_VULKAN_SKY_SHADERS_H_

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

#include "graphics/vulkan/last_pass.h"
#include "graphics/vulkan/shader_pack.h"
#include "graphics/vulkan/vulkan_host_headers.h"

namespace rishade::vulkan {

struct SkyOptions {
  std::string sky;
  std::wstring shader_pack;
  bool trace_pipelines = false;
  bool hide_interface = false;
  bool keep_interface_boxes = false;
  std::uint32_t map_size = 0;
  ShaderLook look;
  double clock_rate = 1.0;
  int weather = 1;
  bool light_match = false;
  bool everywhere = false;
  bool live_controls = false;
};

std::vector<std::string> SkyNames();
bool IsSkyName(std::string_view name);
bool SkyUsesMaps(std::string_view name);

void ConfigureSkyShaders(const SkyOptions& options);
void UpdateSkyShaderLook(const ShaderLook& look);
void UpdateSkyShaderSky(std::string_view sky);
void SweepSkyLeftovers();
void RememberSkyDevice(VkDevice device, VkPhysicalDevice physical_device,
                       const VkPhysicalDeviceMemoryProperties& memory);
void ForgetSkyDevice(VkDevice device);
void ForgetSkyCommands(VkCommandBuffer commands);
VkResult RegisterWithLoader(VkDevice device, VkCommandBuffer commands);

void SendSkyMaps(VkQueue queue);
void RememberSkyBuffer(VkBuffer buffer, VkDeviceMemory memory, VkDeviceSize offset);
void ForgetSkyBuffer(VkBuffer buffer);
void RememberSkyMemory(VkDeviceMemory memory, VkDeviceSize offset, VkDeviceSize size, void* data);
void ForgetSkyMemory(VkDeviceMemory memory);
bool WidenSkyTarget(VkDevice device, const VkImageCreateInfo& info, VkImageCreateInfo* wider);
void RememberSkyTarget(VkImage image, const VkImageCreateInfo& info);
void ForgetSkyTarget(VkImage image);
void RememberSkyView(VkImageView view, const VkImageViewCreateInfo& info);
void RememberSkyCommandLevel(VkCommandBufferLevel level, std::uint32_t count, const VkCommandBuffer* commands);
bool SkySubmitsWatched();
void NoteSkySubmitted(VkCommandBuffer commands);

bool SkyFogColour(std::string_view sky, float shown[3]);
float SkyFogValue(float shown, float exposure);

struct SkyLight {
  bool on = false;
  float lamp[3] = {1.0f, 1.0f, 1.0f};
  float ambient[3] = {1.0f, 1.0f, 1.0f};
  float lamp_floor = 0.0f;
  float ambient_floor = 0.0f;
};

bool SkyLightFor(std::string_view sky, SkyLight* light);
void SkyLitValue(const SkyLight& light, const float original[3], bool lamp, float scale, float out[3]);
void SetSkyInGame(bool in_game);

struct SkyShaderCode {
  const std::uint32_t* words = nullptr;
  std::size_t bytes = 0;
  bool maps = false;
};

SkyShaderCode FindSkyShader(std::string_view name);
std::vector<std::string> SkyShaderNames();

enum class SkyFamily { kNone, kClassic, kAtmosphere };

struct SkyPlan {
  SkyFamily family = SkyFamily::kNone;
  std::string vertex;
  std::string fragment;
  bool globals = false;
  bool params_in_fragment = false;
  bool reflection = false;
  bool rgbe = false;
  bool vertex_colour = false;
  bool linear = false;
  bool maps = false;
};

bool PlanSkyPipeline(std::string_view sky, std::string_view vertex_shader, std::string_view fragment_shader,
                     bool depth_test, SkyPlan* plan);

struct SkyBinding {
  std::uint32_t binding = 0;
  VkDescriptorType type = VK_DESCRIPTOR_TYPE_SAMPLER;
  VkShaderStageFlags stages = 0;
};

bool SkyPlanFits(const SkyPlan& plan, const std::vector<SkyBinding>& buffers, const std::vector<SkyBinding>& textures,
                 const std::vector<std::uint32_t>& vertex_locations, std::string* why);

enum class SkyPaint { kSky, kNothing };

SkyPaint SkyPaintFor(const SkyPlan& plan, bool blended, VkBlendFactor source, VkBlendFactor destination,
                     VkBlendOp operation);

bool SkyShaderIsKnown(std::string_view name, const ShaderInterface& shader, std::string* why);

struct SkyClock {
  float turn = 0.0f;
  float pace = 0.0f;
  float seconds = 0.0f;
};

SkyClock SkyClockAt(double seconds);

}

#endif
