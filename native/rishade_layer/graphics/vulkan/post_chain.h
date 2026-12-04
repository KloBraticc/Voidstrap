// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_POST_CHAIN_H_
#define RISHADE_GRAPHICS_VULKAN_POST_CHAIN_H_

#include <cstdint>
#include <string>
#include <vector>

#include "graphics/vulkan/last_pass.h"
#include "graphics/vulkan/vulkan_host_headers.h"
#include "graphics/vulkan/weather.h"

namespace rishade::vulkan {

#define RISHADE_POST_FUNCTIONS(X) \
  X(CreateImage)                 \
  X(DestroyImage)                \
  X(GetImageMemoryRequirements)  \
  X(AllocateMemory)              \
  X(FreeMemory)                  \
  X(BindImageMemory)             \
  X(CreateImageView)             \
  X(DestroyImageView)            \
  X(CreateRenderPass)            \
  X(DestroyRenderPass)           \
  X(CreateFramebuffer)           \
  X(DestroyFramebuffer)          \
  X(CreateShaderModule)          \
  X(DestroyShaderModule)         \
  X(CreateDescriptorSetLayout)   \
  X(DestroyDescriptorSetLayout)  \
  X(CreatePipelineLayout)        \
  X(DestroyPipelineLayout)       \
  X(CreateGraphicsPipelines)     \
  X(DestroyPipeline)             \
  X(CreateSampler)               \
  X(DestroySampler)              \
  X(CreateDescriptorPool)        \
  X(DestroyDescriptorPool)       \
  X(AllocateDescriptorSets)      \
  X(UpdateDescriptorSets)        \
  X(CmdBeginRenderPass)          \
  X(CmdEndRenderPass)            \
  X(CmdBindPipeline)             \
  X(CmdBindDescriptorSets)       \
  X(CmdPushConstants)            \
  X(CmdSetViewport)              \
  X(CmdSetScissor)               \
  X(CmdDraw)                     \
  X(CreateBuffer)                \
  X(DestroyBuffer)               \
  X(GetBufferMemoryRequirements) \
  X(BindBufferMemory)            \
  X(MapMemory)

struct PostVk {
#define X(name) PFN_vk##name name = nullptr;
  RISHADE_POST_FUNCTIONS(X)
#undef X

  bool Whole() const;
};

inline constexpr VkFormat kPostFormat = VK_FORMAT_R16G16B16A16_SFLOAT;
inline constexpr std::uint32_t kPostMostLevels = 8;
inline constexpr std::uint32_t kPostSmallestLevel = 8;
inline constexpr std::uint32_t kWeatherSlots = 32;
inline constexpr std::uint32_t kPostMostJoinSets = 12;

struct PostShared {
  VkDevice device = VK_NULL_HANDLE;
  bool history = false;
  bool bloom = false;
  bool weather = false;
  VkSampler sampler = VK_NULL_HANDLE;
  VkSampler nearest = VK_NULL_HANDLE;
  VkBuffer values = VK_NULL_HANDLE;
  VkDeviceMemory values_memory = VK_NULL_HANDLE;
  unsigned char* values_at = nullptr;
  VkDescriptorSetLayout source_layout = VK_NULL_HANDLE;
  VkDescriptorSetLayout join_layout = VK_NULL_HANDLE;
  VkPipelineLayout layout = VK_NULL_HANDLE;
  VkRenderPass fresh_pass = VK_NULL_HANDLE;
  VkRenderPass kept_pass = VK_NULL_HANDLE;
  VkRenderPass both_pass = VK_NULL_HANDLE;
  VkShaderModule modules[6] = {};
  VkPipeline bright = VK_NULL_HANDLE;
  VkPipeline blend = VK_NULL_HANDLE;
  VkPipeline both = VK_NULL_HANDLE;
  VkPipeline down = VK_NULL_HANDLE;
  VkPipeline up = VK_NULL_HANDLE;
};

struct PostLevel {
  VkImage image = VK_NULL_HANDLE;
  VkDeviceMemory memory = VK_NULL_HANDLE;
  VkImageView view = VK_NULL_HANDLE;
  VkFramebuffer frame = VK_NULL_HANDLE;
  VkDescriptorSet source = VK_NULL_HANDLE;
  VkExtent2D extent{};
};

struct PostPictures {
  VkExtent2D extent{};
  VkImageView scene_view = VK_NULL_HANDLE;
  VkImageLayout scene_layout = VK_IMAGE_LAYOUT_UNDEFINED;
  VkDescriptorPool pool = VK_NULL_HANDLE;
  VkDescriptorSet scene = VK_NULL_HANDLE;
  VkDescriptorSet joins[2] = {};
  VkFramebuffer both_frames[2] = {};
  PostLevel history[2];
  std::vector<PostLevel> levels;
};

bool PostFormatFits(const VkFormatProperties& properties);
VkExtent2D PostQuarterSize(VkExtent2D scene);
std::vector<VkExtent2D> PostLevelSizes(VkExtent2D scene);

bool MakePostShared(const PostVk& vk, VkDevice device, const ShaderLook& look, bool weather,
                    const VkPhysicalDeviceMemoryProperties& memory, PostShared* shared, std::string* why);
void FreePostShared(const PostVk& vk, PostShared* shared);

bool MakePostPictures(const PostVk& vk, const PostShared& shared, const VkPhysicalDeviceMemoryProperties& memory,
                      VkImageView scene, VkImageLayout scene_layout, VkExtent2D extent, PostPictures* pictures,
                      std::string* why);
void FreePostPictures(const PostVk& vk, VkDevice device, PostPictures* pictures);

bool MakeJoinSet(const PostVk& vk, const PostShared& shared, const PostPictures& pictures, int history,
                 VkImageView depth, VkImageLayout depth_layout, VkDescriptorSet* set);

void RecordPost(const PostVk& vk, const PostShared& shared, const PostPictures& pictures, const ShaderLook& look,
                VkCommandBuffer commands, int history_target, bool history_kept, float kept);

}

#endif
