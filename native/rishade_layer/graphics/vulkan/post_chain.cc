// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#include "graphics/vulkan/post_chain.h"

#include <algorithm>
#include <cstddef>
#include <cstdio>
#include <iterator>

namespace rishade::vulkan {

namespace {

#include "graphics/vulkan/generated/post_shaders.inc"

constexpr std::uint32_t kPushBytes = 48;

enum : std::size_t { kWhole, kBright, kBlend, kBoth, kDown, kUp };

struct Code {
  const std::uint32_t* words;
  std::size_t count;
};

constexpr Code kCodes[6] = {{kPostWhole, std::size(kPostWhole)}, {kPostBright, std::size(kPostBright)},
                            {kPostBlend, std::size(kPostBlend)}, {kPostBoth, std::size(kPostBoth)},
                            {kPostDown, std::size(kPostDown)},   {kPostUp, std::size(kPostUp)}};

bool Fail(std::string* why, const char* what, VkResult result) {
  char text[160];
  std::snprintf(text, sizeof(text), "the graphics driver did not make %s (result %d)", what, static_cast<int>(result));
  if (why != nullptr) *why = text;
  return false;
}

bool FindMemory(const VkPhysicalDeviceMemoryProperties& memory, std::uint32_t allowed, VkMemoryPropertyFlags wanted,
                std::uint32_t* type) {
  for (std::uint32_t i = 0; i < memory.memoryTypeCount && i < VK_MAX_MEMORY_TYPES; ++i) {
    if ((allowed & (1u << i)) != 0 && (memory.memoryTypes[i].propertyFlags & wanted) == wanted) {
      *type = i;
      return true;
    }
  }
  return false;
}

VkResult MakePass(const PostVk& vk, VkDevice device, bool kept, std::uint32_t pictures, VkRenderPass* pass) {
  VkAttachmentDescription attachments[2] = {};
  VkAttachmentReference references[2] = {};
  for (std::uint32_t i = 0; i < pictures; ++i) {
    attachments[i].format = kPostFormat;
    attachments[i].samples = VK_SAMPLE_COUNT_1_BIT;
    attachments[i].loadOp = kept ? VK_ATTACHMENT_LOAD_OP_LOAD : VK_ATTACHMENT_LOAD_OP_DONT_CARE;
    attachments[i].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
    attachments[i].stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
    attachments[i].stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
    attachments[i].initialLayout = kept ? VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL : VK_IMAGE_LAYOUT_UNDEFINED;
    attachments[i].finalLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    references[i] = VkAttachmentReference{i, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL};
  }
  VkSubpassDescription subpass{};
  subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
  subpass.colorAttachmentCount = pictures;
  subpass.pColorAttachments = references;
  VkSubpassDependency order[2] = {};
  order[0].srcSubpass = VK_SUBPASS_EXTERNAL;
  order[0].dstSubpass = 0;
  order[0].srcStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT | VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
  order[0].dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
  order[0].srcAccessMask = VK_ACCESS_SHADER_READ_BIT | VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
  order[0].dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_READ_BIT | VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
  order[1].srcSubpass = 0;
  order[1].dstSubpass = VK_SUBPASS_EXTERNAL;
  order[1].srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
  order[1].dstStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
  order[1].srcAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
  order[1].dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
  VkRenderPassCreateInfo info{};
  info.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
  info.attachmentCount = pictures;
  info.pAttachments = attachments;
  info.subpassCount = 1;
  info.pSubpasses = &subpass;
  info.dependencyCount = 2;
  info.pDependencies = order;
  return vk.CreateRenderPass(device, &info, nullptr, pass);
}

VkResult MakePipeline(const PostVk& vk, const PostShared& shared, VkShaderModule fragment, bool added,
                      VkRenderPass pass, std::uint32_t pictures, VkPipeline* pipeline) {
  VkPipelineShaderStageCreateInfo stages[2] = {};
  stages[0].sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
  stages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
  stages[0].module = shared.modules[kWhole];
  stages[0].pName = "main";
  stages[1] = stages[0];
  stages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
  stages[1].module = fragment;
  VkPipelineVertexInputStateCreateInfo input{};
  input.sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;
  VkPipelineInputAssemblyStateCreateInfo assembly{};
  assembly.sType = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
  assembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
  VkPipelineViewportStateCreateInfo viewports{};
  viewports.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
  viewports.viewportCount = 1;
  viewports.scissorCount = 1;
  VkPipelineRasterizationStateCreateInfo raster{};
  raster.sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
  raster.polygonMode = VK_POLYGON_MODE_FILL;
  raster.cullMode = VK_CULL_MODE_NONE;
  raster.lineWidth = 1.0f;
  VkPipelineMultisampleStateCreateInfo samples{};
  samples.sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
  samples.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;
  VkPipelineColorBlendAttachmentState attachments[2] = {};
  for (VkPipelineColorBlendAttachmentState& attachment : attachments) {
    attachment.colorWriteMask = VK_COLOR_COMPONENT_R_BIT | VK_COLOR_COMPONENT_G_BIT | VK_COLOR_COMPONENT_B_BIT |
                                VK_COLOR_COMPONENT_A_BIT;
    attachment.colorBlendOp = VK_BLEND_OP_ADD;
    attachment.alphaBlendOp = VK_BLEND_OP_ADD;
    if (!added) continue;
    attachment.blendEnable = VK_TRUE;
    attachment.srcColorBlendFactor = VK_BLEND_FACTOR_ONE;
    attachment.dstColorBlendFactor = VK_BLEND_FACTOR_ONE;
    attachment.srcAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
    attachment.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
  }
  VkPipelineColorBlendStateCreateInfo blending{};
  blending.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
  blending.attachmentCount = pictures;
  blending.pAttachments = attachments;
  const VkDynamicState changing[2] = {VK_DYNAMIC_STATE_VIEWPORT, VK_DYNAMIC_STATE_SCISSOR};
  VkPipelineDynamicStateCreateInfo dynamic{};
  dynamic.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
  dynamic.dynamicStateCount = 2;
  dynamic.pDynamicStates = changing;
  VkGraphicsPipelineCreateInfo info{};
  info.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
  info.stageCount = 2;
  info.pStages = stages;
  info.pVertexInputState = &input;
  info.pInputAssemblyState = &assembly;
  info.pViewportState = &viewports;
  info.pRasterizationState = &raster;
  info.pMultisampleState = &samples;
  info.pColorBlendState = &blending;
  info.pDynamicState = &dynamic;
  info.layout = shared.layout;
  info.renderPass = pass;
  return vk.CreateGraphicsPipelines(shared.device, VK_NULL_HANDLE, 1, &info, nullptr, pipeline);
}

VkResult MakeFrame(const PostVk& vk, const PostShared& shared, VkRenderPass pass, const VkImageView* views,
                   std::uint32_t count, VkExtent2D extent, VkFramebuffer* frame) {
  VkFramebufferCreateInfo info{};
  info.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
  info.renderPass = pass;
  info.attachmentCount = count;
  info.pAttachments = views;
  info.width = extent.width;
  info.height = extent.height;
  info.layers = 1;
  return vk.CreateFramebuffer(shared.device, &info, nullptr, frame);
}

bool MakeLevel(const PostVk& vk, const PostShared& shared, const VkPhysicalDeviceMemoryProperties& memory,
               VkExtent2D extent, PostLevel* level, std::string* why) {
  level->extent = extent;
  VkImageCreateInfo image{};
  image.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
  image.imageType = VK_IMAGE_TYPE_2D;
  image.format = kPostFormat;
  image.extent = VkExtent3D{extent.width, extent.height, 1};
  image.mipLevels = 1;
  image.arrayLayers = 1;
  image.samples = VK_SAMPLE_COUNT_1_BIT;
  image.tiling = VK_IMAGE_TILING_OPTIMAL;
  image.usage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT;
  image.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
  image.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
  VkResult result = vk.CreateImage(shared.device, &image, nullptr, &level->image);
  if (result != VK_SUCCESS) return Fail(why, "a picture of its own", result);
  VkMemoryRequirements needs{};
  vk.GetImageMemoryRequirements(shared.device, level->image, &needs);
  VkMemoryAllocateInfo allocate{};
  allocate.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
  allocate.allocationSize = needs.size;
  if (!FindMemory(memory, needs.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, &allocate.memoryTypeIndex) &&
      !FindMemory(memory, needs.memoryTypeBits, 0, &allocate.memoryTypeIndex)) {
    return Fail(why, "room for a picture of its own", VK_ERROR_OUT_OF_DEVICE_MEMORY);
  }
  result = vk.AllocateMemory(shared.device, &allocate, nullptr, &level->memory);
  if (result != VK_SUCCESS) return Fail(why, "room for a picture of its own", result);
  result = vk.BindImageMemory(shared.device, level->image, level->memory, 0);
  if (result != VK_SUCCESS) return Fail(why, "room for a picture of its own", result);
  VkImageViewCreateInfo view{};
  view.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
  view.image = level->image;
  view.viewType = VK_IMAGE_VIEW_TYPE_2D;
  view.format = kPostFormat;
  view.subresourceRange = VkImageSubresourceRange{VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
  result = vk.CreateImageView(shared.device, &view, nullptr, &level->view);
  if (result != VK_SUCCESS) return Fail(why, "a view of a picture of its own", result);
  result = MakeFrame(vk, shared, shared.fresh_pass, &level->view, 1, extent, &level->frame);
  if (result != VK_SUCCESS) return Fail(why, "a frame for a picture of its own", result);
  return true;
}

void FreeLevel(const PostVk& vk, VkDevice device, PostLevel* level) {
  if (level->frame != VK_NULL_HANDLE) vk.DestroyFramebuffer(device, level->frame, nullptr);
  if (level->view != VK_NULL_HANDLE) vk.DestroyImageView(device, level->view, nullptr);
  if (level->image != VK_NULL_HANDLE) vk.DestroyImage(device, level->image, nullptr);
  if (level->memory != VK_NULL_HANDLE) vk.FreeMemory(device, level->memory, nullptr);
  *level = PostLevel();
}

VkResult MakeSet(const PostVk& vk, const PostShared& shared, VkDescriptorPool pool, VkDescriptorSetLayout layout,
                 VkDescriptorSet* set) {
  VkDescriptorSetAllocateInfo allocate{};
  allocate.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
  allocate.descriptorPool = pool;
  allocate.descriptorSetCount = 1;
  allocate.pSetLayouts = &layout;
  return vk.AllocateDescriptorSets(shared.device, &allocate, set);
}

void WritePicture(const PostVk& vk, const PostShared& shared, VkDescriptorSet set, std::uint32_t binding,
                  VkImageView view, VkImageLayout layout, bool nearest = false) {
  const VkDescriptorImageInfo picture{nearest ? shared.nearest : shared.sampler, view, layout};
  VkWriteDescriptorSet write{};
  write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
  write.dstSet = set;
  write.dstBinding = binding;
  write.descriptorCount = 1;
  write.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
  write.pImageInfo = &picture;
  vk.UpdateDescriptorSets(shared.device, 1, &write, 0, nullptr);
}

struct Push {
  float size[4];
  float values[4];
  float more[4];
};

void Step(const PostVk& vk, const PostShared& shared, VkCommandBuffer commands, VkRenderPass pass,
          VkFramebuffer frame, VkExtent2D extent, VkPipeline pipeline, VkDescriptorSet source, VkDescriptorSet second,
          VkExtent2D source_extent, const float values[4], const float more[4]) {
  VkRenderPassBeginInfo begin{};
  begin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
  begin.renderPass = pass;
  begin.framebuffer = frame;
  begin.renderArea = VkRect2D{{0, 0}, extent};
  vk.CmdBeginRenderPass(commands, &begin, VK_SUBPASS_CONTENTS_INLINE);
  vk.CmdBindPipeline(commands, VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline);
  const VkViewport viewport{0.0f, 0.0f, static_cast<float>(extent.width), static_cast<float>(extent.height), 0.0f,
                            1.0f};
  vk.CmdSetViewport(commands, 0, 1, &viewport);
  vk.CmdSetScissor(commands, 0, 1, &begin.renderArea);
  const VkDescriptorSet sets[2] = {source, second};
  vk.CmdBindDescriptorSets(commands, VK_PIPELINE_BIND_POINT_GRAPHICS, shared.layout, 0, 2, sets, 0, nullptr);
  Push push{};
  push.size[0] = 1.0f / static_cast<float>(extent.width);
  push.size[1] = 1.0f / static_cast<float>(extent.height);
  push.size[2] = 1.0f / static_cast<float>(source_extent.width);
  push.size[3] = 1.0f / static_cast<float>(source_extent.height);
  for (int i = 0; i < 4; ++i) {
    push.values[i] = values[i];
    push.more[i] = more[i];
  }
  vk.CmdPushConstants(commands, shared.layout, VK_SHADER_STAGE_FRAGMENT_BIT, 0, kPushBytes, &push);
  vk.CmdDraw(commands, 3, 1, 0, 0);
  vk.CmdEndRenderPass(commands);
}

}

bool PostVk::Whole() const {
#define X(name) \
  if (name == nullptr) return false;
  RISHADE_POST_FUNCTIONS(X)
#undef X
  return true;
}

bool PostFormatFits(const VkFormatProperties& properties) {
  const VkFormatFeatureFlags wanted = VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT | VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT |
                                      VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BLEND_BIT |
                                      VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT;
  return (properties.optimalTilingFeatures & wanted) == wanted;
}

VkExtent2D PostQuarterSize(VkExtent2D scene) {
  return VkExtent2D{std::max<std::uint32_t>(1, (scene.width + 3) / 4), std::max<std::uint32_t>(1, (scene.height + 3) / 4)};
}

std::vector<VkExtent2D> PostLevelSizes(VkExtent2D scene) {
  std::vector<VkExtent2D> sizes;
  VkExtent2D size = PostQuarterSize(scene);
  while (sizes.size() < kPostMostLevels && std::min(size.width, size.height) >= kPostSmallestLevel) {
    sizes.push_back(size);
    size = VkExtent2D{(size.width + 1) / 2, (size.height + 1) / 2};
  }
  return sizes;
}

bool MakePostShared(const PostVk& vk, VkDevice device, const ShaderLook& look, bool weather,
                    const VkPhysicalDeviceMemoryProperties& memory, PostShared* shared, std::string* why) {
  *shared = PostShared();
  if (!vk.Whole() || device == VK_NULL_HANDLE) {
    if (why != nullptr) *why = "the graphics driver lacks a call they need";
    return false;
  }
  shared->device = device;
  shared->history = look.motion_blur > 0.0f;
  shared->bloom = look.bloom > 0.0f || look.Glow();
  shared->weather = weather;
  if (!shared->history && !shared->bloom && !shared->weather) {
    if (why != nullptr) *why = "neither is switched on";
    return false;
  }
  const auto failed = [&vk, shared, why](const char* what, VkResult result) {
    FreePostShared(vk, shared);
    return Fail(why, what, result);
  };

  VkSamplerCreateInfo sampler{};
  sampler.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
  sampler.magFilter = VK_FILTER_LINEAR;
  sampler.minFilter = VK_FILTER_LINEAR;
  sampler.mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST;
  sampler.addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
  sampler.addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
  sampler.addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
  sampler.maxAnisotropy = 1.0f;
  sampler.maxLod = 0.25f;
  VkResult result = vk.CreateSampler(device, &sampler, nullptr, &shared->sampler);
  if (result != VK_SUCCESS) return failed("a sampler", result);
  if (shared->weather) {
    sampler.magFilter = VK_FILTER_NEAREST;
    sampler.minFilter = VK_FILTER_NEAREST;
    sampler.maxLod = 0.0f;
    result = vk.CreateSampler(device, &sampler, nullptr, &shared->nearest);
    if (result != VK_SUCCESS) return failed("a sampler", result);
    VkBufferCreateInfo buffer{};
    buffer.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
    buffer.size = static_cast<VkDeviceSize>(kWeatherSlots) * kWeatherBytes;
    buffer.usage = VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT;
    buffer.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    result = vk.CreateBuffer(device, &buffer, nullptr, &shared->values);
    if (result != VK_SUCCESS) return failed("a buffer", result);
    VkMemoryRequirements needs{};
    vk.GetBufferMemoryRequirements(device, shared->values, &needs);
    VkMemoryAllocateInfo allocate{};
    allocate.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
    allocate.allocationSize = needs.size;
    if (!FindMemory(memory, needs.memoryTypeBits,
                    VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                    &allocate.memoryTypeIndex)) {
      return failed("memory the processor can write to", VK_ERROR_FEATURE_NOT_PRESENT);
    }
    result = vk.AllocateMemory(device, &allocate, nullptr, &shared->values_memory);
    if (result != VK_SUCCESS) return failed("memory for the weather's values", result);
    result = vk.BindBufferMemory(device, shared->values, shared->values_memory, 0);
    if (result != VK_SUCCESS) return failed("a buffer with memory", result);
    void* at = nullptr;
    result = vk.MapMemory(device, shared->values_memory, 0, VK_WHOLE_SIZE, 0, &at);
    if (result != VK_SUCCESS || at == nullptr) return failed("a way to write the weather's values", result);
    shared->values_at = static_cast<unsigned char*>(at);
  }

  const VkDescriptorSetLayoutBinding source{0, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1,
                                            VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
  VkDescriptorSetLayoutCreateInfo set{};
  set.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
  set.bindingCount = 1;
  set.pBindings = &source;
  result = vk.CreateDescriptorSetLayout(device, &set, nullptr, &shared->source_layout);
  if (result != VK_SUCCESS) return failed("a set layout", result);
  VkDescriptorSetLayoutBinding joined[5] = {};
  std::uint32_t joined_count = 0;
  if (shared->history) {
    joined[joined_count++] = VkDescriptorSetLayoutBinding{kJoinHistoryBinding, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                                                          1, VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
  }
  if (shared->bloom || shared->weather) {
    joined[joined_count++] = VkDescriptorSetLayoutBinding{kJoinBloomBinding, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                                                          1, VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
  }
  if (shared->weather) {
    joined[joined_count++] = VkDescriptorSetLayoutBinding{kJoinDepthBinding, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                                                          1, VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
    joined[joined_count++] = VkDescriptorSetLayoutBinding{kJoinWeatherBinding,
                                                          VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, 1,
                                                          VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
    joined[joined_count++] = VkDescriptorSetLayoutBinding{kJoinSceneBinding, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                                                          1, VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
  }
  set.bindingCount = joined_count;
  set.pBindings = joined;
  result = vk.CreateDescriptorSetLayout(device, &set, nullptr, &shared->join_layout);
  if (result != VK_SUCCESS) return failed("a set layout", result);

  const VkPushConstantRange range{VK_SHADER_STAGE_FRAGMENT_BIT, 0, kPushBytes};
  const VkDescriptorSetLayout sources[2] = {shared->source_layout, shared->source_layout};
  VkPipelineLayoutCreateInfo layout{};
  layout.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
  layout.setLayoutCount = 2;
  layout.pSetLayouts = sources;
  layout.pushConstantRangeCount = 1;
  layout.pPushConstantRanges = &range;
  result = vk.CreatePipelineLayout(device, &layout, nullptr, &shared->layout);
  if (result != VK_SUCCESS) return failed("a pipeline layout", result);

  result = MakePass(vk, device, false, 1, &shared->fresh_pass);
  if (result != VK_SUCCESS) return failed("a render pass", result);
  result = MakePass(vk, device, true, 1, &shared->kept_pass);
  if (result != VK_SUCCESS) return failed("a render pass", result);
  const bool together = shared->history && shared->bloom;
  if (together) {
    result = MakePass(vk, device, false, 2, &shared->both_pass);
    if (result != VK_SUCCESS) return failed("a render pass", result);
  }
  if (!shared->history && !shared->bloom) return true;

  for (std::size_t i = 0; i < std::size(kCodes); ++i) {
    VkShaderModuleCreateInfo module{};
    module.sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;
    module.codeSize = kCodes[i].count * sizeof(std::uint32_t);
    module.pCode = kCodes[i].words;
    result = vk.CreateShaderModule(device, &module, nullptr, &shared->modules[i]);
    if (result != VK_SUCCESS) return failed("a shader", result);
  }

  if (together) {
    result = MakePipeline(vk, *shared, shared->modules[kBoth], false, shared->both_pass, 2, &shared->both);
    if (result != VK_SUCCESS) return failed("a pipeline", result);
  } else if (shared->history) {
    result = MakePipeline(vk, *shared, shared->modules[kBlend], false, shared->fresh_pass, 1, &shared->blend);
    if (result != VK_SUCCESS) return failed("a pipeline", result);
  } else {
    result = MakePipeline(vk, *shared, shared->modules[kBright], false, shared->fresh_pass, 1, &shared->bright);
    if (result != VK_SUCCESS) return failed("a pipeline", result);
  }
  if (shared->bloom) {
    result = MakePipeline(vk, *shared, shared->modules[kDown], false, shared->fresh_pass, 1, &shared->down);
    if (result != VK_SUCCESS) return failed("a pipeline", result);
    result = MakePipeline(vk, *shared, shared->modules[kUp], true, shared->fresh_pass, 1, &shared->up);
    if (result != VK_SUCCESS) return failed("a pipeline", result);
  }
  return true;
}

void FreePostShared(const PostVk& vk, PostShared* shared) {
  const VkDevice device = shared->device;
  if (device != VK_NULL_HANDLE && vk.Whole()) {
    for (const VkPipeline pipeline : {shared->bright, shared->blend, shared->both, shared->down, shared->up}) {
      if (pipeline != VK_NULL_HANDLE) vk.DestroyPipeline(device, pipeline, nullptr);
    }
    for (const VkShaderModule module : shared->modules) {
      if (module != VK_NULL_HANDLE) vk.DestroyShaderModule(device, module, nullptr);
    }
    for (const VkRenderPass pass : {shared->both_pass, shared->kept_pass, shared->fresh_pass}) {
      if (pass != VK_NULL_HANDLE) vk.DestroyRenderPass(device, pass, nullptr);
    }
    if (shared->layout != VK_NULL_HANDLE) vk.DestroyPipelineLayout(device, shared->layout, nullptr);
    if (shared->join_layout != VK_NULL_HANDLE) vk.DestroyDescriptorSetLayout(device, shared->join_layout, nullptr);
    if (shared->source_layout != VK_NULL_HANDLE) vk.DestroyDescriptorSetLayout(device, shared->source_layout, nullptr);
    if (shared->sampler != VK_NULL_HANDLE) vk.DestroySampler(device, shared->sampler, nullptr);
    if (shared->nearest != VK_NULL_HANDLE) vk.DestroySampler(device, shared->nearest, nullptr);
    if (shared->values != VK_NULL_HANDLE) vk.DestroyBuffer(device, shared->values, nullptr);
    if (shared->values_memory != VK_NULL_HANDLE) vk.FreeMemory(device, shared->values_memory, nullptr);
  }
  *shared = PostShared();
}

bool MakePostPictures(const PostVk& vk, const PostShared& shared, const VkPhysicalDeviceMemoryProperties& memory,
                      VkImageView scene, VkImageLayout scene_layout, VkExtent2D extent, PostPictures* pictures,
                      std::string* why) {
  *pictures = PostPictures();
  if (shared.device == VK_NULL_HANDLE || scene == VK_NULL_HANDLE || extent.width == 0 || extent.height == 0) {
    if (why != nullptr) *why = "the game's picture has no size";
    return false;
  }
  std::vector<VkExtent2D> sizes;
  if (shared.bloom) sizes = PostLevelSizes(extent);
  if (shared.bloom && sizes.size() < 2) {
    if (why != nullptr) *why = "the game's picture is too small for them";
    return false;
  }
  pictures->extent = extent;
  pictures->scene_view = scene;
  pictures->scene_layout = scene_layout;
  const auto failed = [&vk, &shared, pictures, why](const char* what, VkResult result) {
    FreePostPictures(vk, shared.device, pictures);
    return Fail(why, what, result);
  };

  const VkDescriptorPoolSize pool_sizes[2] = {
      {VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, static_cast<std::uint32_t>(sizes.size()) + 3 + 4 * kPostMostJoinSets},
      {VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, kPostMostJoinSets}};
  VkDescriptorPoolCreateInfo pool{};
  pool.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
  pool.maxSets = static_cast<std::uint32_t>(sizes.size()) + 3 + kPostMostJoinSets;
  pool.poolSizeCount = shared.weather ? 2 : 1;
  pool.pPoolSizes = pool_sizes;
  VkResult result = vk.CreateDescriptorPool(shared.device, &pool, nullptr, &pictures->pool);
  if (result != VK_SUCCESS) return failed("a place for its sets", result);

  std::string level_why;
  const auto level = [&](VkExtent2D size, PostLevel* made) {
    if (MakeLevel(vk, shared, memory, size, made, &level_why)) return true;
    FreePostPictures(vk, shared.device, pictures);
    if (why != nullptr) *why = level_why;
    return false;
  };
  const VkExtent2D quarter = PostQuarterSize(extent);
  if (shared.history) {
    for (PostLevel& history : pictures->history) {
      if (!level(quarter, &history)) return false;
    }
  }
  pictures->levels.resize(sizes.size());
  for (std::size_t i = 0; i < sizes.size(); ++i) {
    if (!level(sizes[i], &pictures->levels[i])) return false;
  }
  if (shared.history && shared.bloom) {
    for (int i = 0; i < 2; ++i) {
      const VkImageView views[2] = {pictures->levels[0].view, pictures->history[i].view};
      result = MakeFrame(vk, shared, shared.both_pass, views, 2, quarter, &pictures->both_frames[i]);
      if (result != VK_SUCCESS) return failed("a frame for two pictures of its own", result);
    }
  }

  result = MakeSet(vk, shared, pictures->pool, shared.source_layout, &pictures->scene);
  if (result != VK_SUCCESS) return failed("a set", result);
  WritePicture(vk, shared, pictures->scene, 0, scene, scene_layout);
  for (PostLevel& made : pictures->levels) {
    result = MakeSet(vk, shared, pictures->pool, shared.source_layout, &made.source);
    if (result != VK_SUCCESS) return failed("a set", result);
    WritePicture(vk, shared, made.source, 0, made.view, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
  }
  for (int i = 0; i < 2; ++i) {
    if (shared.history) {
      result = MakeSet(vk, shared, pictures->pool, shared.source_layout, &pictures->history[i].source);
      if (result != VK_SUCCESS) return failed("a set", result);
      WritePicture(vk, shared, pictures->history[i].source, 0, pictures->history[i].view,
                   VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
    }
    if (i == 1 && !shared.history) {
      pictures->joins[1] = pictures->joins[0];
      break;
    }
    if (!MakeJoinSet(vk, shared, *pictures, i, VK_NULL_HANDLE, VK_IMAGE_LAYOUT_UNDEFINED, &pictures->joins[i])) {
      return failed("a set", VK_ERROR_OUT_OF_POOL_MEMORY);
    }
  }
  return true;
}

bool MakeJoinSet(const PostVk& vk, const PostShared& shared, const PostPictures& pictures, int history,
                 VkImageView depth, VkImageLayout depth_layout, VkDescriptorSet* set) {
  if (set == nullptr || pictures.pool == VK_NULL_HANDLE || shared.join_layout == VK_NULL_HANDLE) return false;
  VkDescriptorSet made = VK_NULL_HANDLE;
  if (MakeSet(vk, shared, pictures.pool, shared.join_layout, &made) != VK_SUCCESS || made == VK_NULL_HANDLE) return false;
  if (shared.history && (history == 0 || history == 1) && pictures.history[history].view != VK_NULL_HANDLE) {
    WritePicture(vk, shared, made, kJoinHistoryBinding, pictures.history[history].view,
                 VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
  }
  if (shared.bloom && pictures.levels.size() >= 2) {
    WritePicture(vk, shared, made, kJoinBloomBinding, pictures.levels[1].view, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
  } else if (shared.weather && pictures.scene_view != VK_NULL_HANDLE) {
    WritePicture(vk, shared, made, kJoinBloomBinding, pictures.scene_view, pictures.scene_layout);
  }
  if (shared.weather) {
    if (depth != VK_NULL_HANDLE) WritePicture(vk, shared, made, kJoinDepthBinding, depth, depth_layout, true);
    if (pictures.scene_view != VK_NULL_HANDLE) {
      WritePicture(vk, shared, made, kJoinSceneBinding, pictures.scene_view, pictures.scene_layout);
    }
    const VkDescriptorBufferInfo values{shared.values, 0, kWeatherBytes};
    VkWriteDescriptorSet write{};
    write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
    write.dstSet = made;
    write.dstBinding = kJoinWeatherBinding;
    write.descriptorCount = 1;
    write.descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
    write.pBufferInfo = &values;
    vk.UpdateDescriptorSets(shared.device, 1, &write, 0, nullptr);
  }
  *set = made;
  return true;
}

void FreePostPictures(const PostVk& vk, VkDevice device, PostPictures* pictures) {
  if (device != VK_NULL_HANDLE && vk.Whole()) {
    for (const VkFramebuffer frame : pictures->both_frames) {
      if (frame != VK_NULL_HANDLE) vk.DestroyFramebuffer(device, frame, nullptr);
    }
    for (PostLevel& history : pictures->history) FreeLevel(vk, device, &history);
    for (PostLevel& level : pictures->levels) FreeLevel(vk, device, &level);
    if (pictures->pool != VK_NULL_HANDLE) vk.DestroyDescriptorPool(device, pictures->pool, nullptr);
  }
  *pictures = PostPictures();
}

void RecordPost(const PostVk& vk, const PostShared& shared, const PostPictures& pictures, const ShaderLook& look,
                VkCommandBuffer commands, int history_target, bool history_kept, float kept) {
  const float nothing[4] = {0.0f, 0.0f, 0.0f, 0.0f};
  const std::size_t count = pictures.levels.size();
  const bool glows = shared.bloom && count >= 2;
  const bool trails = shared.history && (history_target == 0 || history_target == 1) &&
                      pictures.history[history_target].frame != VK_NULL_HANDLE;
  const float bright[4] = {ShaderBloomThreshold(look), ShaderBloomKnee(look),
                           glows ? 1.0f / static_cast<float>(count - 1) : 0.0f, ShaderBloomColour(look)};
  const float held = history_kept ? std::min(1.0f, std::max(0.0f, kept)) : 0.0f;
  const float blend[4] = {held, ShaderMotionStart(look), ShaderMotionRise(look), history_kept ? 1.0f : 0.0f};
  const VkDescriptorSet before =
      trails && history_kept ? pictures.history[1 - history_target].source : pictures.scene;
  if (glows && trails && pictures.both_frames[history_target] != VK_NULL_HANDLE) {
    Step(vk, shared, commands, shared.both_pass, pictures.both_frames[history_target], pictures.levels[0].extent,
         shared.both, pictures.scene, before, pictures.extent, bright, blend);
  } else if (trails) {
    Step(vk, shared, commands, shared.fresh_pass, pictures.history[history_target].frame,
         pictures.history[history_target].extent, shared.blend, pictures.scene, before, pictures.extent, bright, blend);
  } else if (glows) {
    Step(vk, shared, commands, shared.fresh_pass, pictures.levels[0].frame, pictures.levels[0].extent, shared.bright,
         pictures.scene, pictures.scene, pictures.extent, bright, blend);
  }
  if (!glows) return;
  for (std::size_t i = 1; i < count; ++i) {
    Step(vk, shared, commands, shared.fresh_pass, pictures.levels[i].frame, pictures.levels[i].extent, shared.down,
         pictures.levels[i - 1].source, pictures.levels[i - 1].source, pictures.levels[i - 1].extent, nothing, nothing);
  }
  for (std::size_t i = count - 1; i >= 2; --i) {
    Step(vk, shared, commands, shared.kept_pass, pictures.levels[i - 1].frame, pictures.levels[i - 1].extent, shared.up,
         pictures.levels[i].source, pictures.levels[i].source, pictures.levels[i].extent, nothing, nothing);
  }
}

}
