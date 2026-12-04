#ifndef RISHADE_GRAPHICS_VULKAN_GENERATED_VK_SYSV_THUNKS_H_
#define RISHADE_GRAPHICS_VULKAN_GENERATED_VK_SYSV_THUNKS_H_

#include "graphics/vulkan/vulkan_host_headers.h"

#ifndef RISHADE_SYSV
#define RISHADE_SYSV
#endif

namespace rishade::vulkan {

struct HostDispatch {
  PFN_vkGetPhysicalDeviceFormatProperties GetPhysicalDeviceFormatProperties = nullptr;
  PFN_vkGetPhysicalDeviceImageFormatProperties GetPhysicalDeviceImageFormatProperties = nullptr;
  PFN_vkGetPhysicalDeviceQueueFamilyProperties GetPhysicalDeviceQueueFamilyProperties = nullptr;
  PFN_vkGetDeviceProcAddr GetDeviceProcAddr = nullptr;
  PFN_vkDeviceWaitIdle DeviceWaitIdle = nullptr;
  PFN_vkDestroyDevice DestroyDevice = nullptr;
  PFN_vkGetDeviceQueue GetDeviceQueue = nullptr;
  PFN_vkGetDeviceQueue2 GetDeviceQueue2 = nullptr;
  PFN_vkCreateImage CreateImage = nullptr;
  PFN_vkDestroyImage DestroyImage = nullptr;
  PFN_vkGetImageMemoryRequirements GetImageMemoryRequirements = nullptr;
  PFN_vkAllocateMemory AllocateMemory = nullptr;
  PFN_vkFreeMemory FreeMemory = nullptr;
  PFN_vkBindImageMemory BindImageMemory = nullptr;
  PFN_vkCreateImageView CreateImageView = nullptr;
  PFN_vkDestroyImageView DestroyImageView = nullptr;
  PFN_vkCreateRenderPass CreateRenderPass = nullptr;
  PFN_vkCreateRenderPass2 CreateRenderPass2 = nullptr;
  PFN_vkCreateRenderPass2KHR CreateRenderPass2KHR = nullptr;
  PFN_vkDestroyRenderPass DestroyRenderPass = nullptr;
  PFN_vkCreateFramebuffer CreateFramebuffer = nullptr;
  PFN_vkDestroyFramebuffer DestroyFramebuffer = nullptr;
  PFN_vkCreateShaderModule CreateShaderModule = nullptr;
  PFN_vkDestroyShaderModule DestroyShaderModule = nullptr;
  PFN_vkCreatePipelineLayout CreatePipelineLayout = nullptr;
  PFN_vkDestroyPipelineLayout DestroyPipelineLayout = nullptr;
  PFN_vkCreateGraphicsPipelines CreateGraphicsPipelines = nullptr;
  PFN_vkDestroyPipeline DestroyPipeline = nullptr;
  PFN_vkCreateDescriptorSetLayout CreateDescriptorSetLayout = nullptr;
  PFN_vkDestroyDescriptorSetLayout DestroyDescriptorSetLayout = nullptr;
  PFN_vkCreateDescriptorPool CreateDescriptorPool = nullptr;
  PFN_vkDestroyDescriptorPool DestroyDescriptorPool = nullptr;
  PFN_vkAllocateDescriptorSets AllocateDescriptorSets = nullptr;
  PFN_vkUpdateDescriptorSets UpdateDescriptorSets = nullptr;
  PFN_vkCreateDescriptorUpdateTemplate CreateDescriptorUpdateTemplate = nullptr;
  PFN_vkCreateDescriptorUpdateTemplateKHR CreateDescriptorUpdateTemplateKHR = nullptr;
  PFN_vkDestroyDescriptorUpdateTemplate DestroyDescriptorUpdateTemplate = nullptr;
  PFN_vkDestroyDescriptorUpdateTemplateKHR DestroyDescriptorUpdateTemplateKHR = nullptr;
  PFN_vkUpdateDescriptorSetWithTemplate UpdateDescriptorSetWithTemplate = nullptr;
  PFN_vkUpdateDescriptorSetWithTemplateKHR UpdateDescriptorSetWithTemplateKHR = nullptr;
  PFN_vkCreateSampler CreateSampler = nullptr;
  PFN_vkDestroySampler DestroySampler = nullptr;
  PFN_vkCreateBuffer CreateBuffer = nullptr;
  PFN_vkDestroyBuffer DestroyBuffer = nullptr;
  PFN_vkGetBufferMemoryRequirements GetBufferMemoryRequirements = nullptr;
  PFN_vkBindBufferMemory BindBufferMemory = nullptr;
  PFN_vkBindBufferMemory2 BindBufferMemory2 = nullptr;
  PFN_vkBindBufferMemory2KHR BindBufferMemory2KHR = nullptr;
  PFN_vkMapMemory MapMemory = nullptr;
  PFN_vkMapMemory2 MapMemory2 = nullptr;
  PFN_vkMapMemory2KHR MapMemory2KHR = nullptr;
  PFN_vkUnmapMemory UnmapMemory = nullptr;
  PFN_vkUnmapMemory2 UnmapMemory2 = nullptr;
  PFN_vkUnmapMemory2KHR UnmapMemory2KHR = nullptr;
  PFN_vkFlushMappedMemoryRanges FlushMappedMemoryRanges = nullptr;
  PFN_vkCreateCommandPool CreateCommandPool = nullptr;
  PFN_vkDestroyCommandPool DestroyCommandPool = nullptr;
  PFN_vkAllocateCommandBuffers AllocateCommandBuffers = nullptr;
  PFN_vkFreeCommandBuffers FreeCommandBuffers = nullptr;
  PFN_vkBeginCommandBuffer BeginCommandBuffer = nullptr;
  PFN_vkEndCommandBuffer EndCommandBuffer = nullptr;
  PFN_vkResetCommandBuffer ResetCommandBuffer = nullptr;
  PFN_vkCreateFence CreateFence = nullptr;
  PFN_vkDestroyFence DestroyFence = nullptr;
  PFN_vkWaitForFences WaitForFences = nullptr;
  PFN_vkResetFences ResetFences = nullptr;
  PFN_vkQueueSubmit QueueSubmit = nullptr;
  PFN_vkQueueSubmit2 QueueSubmit2 = nullptr;
  PFN_vkQueueSubmit2KHR QueueSubmit2KHR = nullptr;
  PFN_vkCmdBeginRenderPass CmdBeginRenderPass = nullptr;
  PFN_vkCmdBeginRenderPass2 CmdBeginRenderPass2 = nullptr;
  PFN_vkCmdBeginRenderPass2KHR CmdBeginRenderPass2KHR = nullptr;
  PFN_vkCmdEndRenderPass CmdEndRenderPass = nullptr;
  PFN_vkCmdBeginRendering CmdBeginRendering = nullptr;
  PFN_vkCmdBeginRenderingKHR CmdBeginRenderingKHR = nullptr;
  PFN_vkCmdBindPipeline CmdBindPipeline = nullptr;
  PFN_vkCmdBindDescriptorSets CmdBindDescriptorSets = nullptr;
  PFN_vkCmdPushConstants CmdPushConstants = nullptr;
  PFN_vkCmdSetViewport CmdSetViewport = nullptr;
  PFN_vkCmdSetScissor CmdSetScissor = nullptr;
  PFN_vkCmdDraw CmdDraw = nullptr;
  PFN_vkCmdDrawIndexed CmdDrawIndexed = nullptr;
  PFN_vkCmdPipelineBarrier CmdPipelineBarrier = nullptr;
  PFN_vkCmdPipelineBarrier2 CmdPipelineBarrier2 = nullptr;
  PFN_vkCmdPipelineBarrier2KHR CmdPipelineBarrier2KHR = nullptr;
  PFN_vkCmdCopyBufferToImage CmdCopyBufferToImage = nullptr;
};

HostDispatch* GetHostDispatch();
PFN_vkVoidFunction HostProcByName(const char* name);

}

#define RISHADE_VK_HOST(fn) (::rishade::vulkan::HostProc(::rishade::vulkan::fn_tag_##fn()))

namespace rishade::vulkan {

#define DEFINE_HOST_ACCESSOR(vk_name, field_name) \
  struct fn_tag_##vk_name {}; \
  inline auto HostProc(fn_tag_##vk_name) { return GetHostDispatch()->field_name; }

DEFINE_HOST_ACCESSOR(vkGetPhysicalDeviceFormatProperties, GetPhysicalDeviceFormatProperties)
DEFINE_HOST_ACCESSOR(vkGetPhysicalDeviceImageFormatProperties, GetPhysicalDeviceImageFormatProperties)
DEFINE_HOST_ACCESSOR(vkGetPhysicalDeviceQueueFamilyProperties, GetPhysicalDeviceQueueFamilyProperties)
DEFINE_HOST_ACCESSOR(vkGetDeviceProcAddr, GetDeviceProcAddr)
DEFINE_HOST_ACCESSOR(vkDeviceWaitIdle, DeviceWaitIdle)
DEFINE_HOST_ACCESSOR(vkDestroyDevice, DestroyDevice)
DEFINE_HOST_ACCESSOR(vkGetDeviceQueue, GetDeviceQueue)
DEFINE_HOST_ACCESSOR(vkGetDeviceQueue2, GetDeviceQueue2)
DEFINE_HOST_ACCESSOR(vkCreateImage, CreateImage)
DEFINE_HOST_ACCESSOR(vkDestroyImage, DestroyImage)
DEFINE_HOST_ACCESSOR(vkGetImageMemoryRequirements, GetImageMemoryRequirements)
DEFINE_HOST_ACCESSOR(vkAllocateMemory, AllocateMemory)
DEFINE_HOST_ACCESSOR(vkFreeMemory, FreeMemory)
DEFINE_HOST_ACCESSOR(vkBindImageMemory, BindImageMemory)
DEFINE_HOST_ACCESSOR(vkCreateImageView, CreateImageView)
DEFINE_HOST_ACCESSOR(vkDestroyImageView, DestroyImageView)
DEFINE_HOST_ACCESSOR(vkCreateRenderPass, CreateRenderPass)
DEFINE_HOST_ACCESSOR(vkCreateRenderPass2, CreateRenderPass2)
DEFINE_HOST_ACCESSOR(vkCreateRenderPass2KHR, CreateRenderPass2KHR)
DEFINE_HOST_ACCESSOR(vkDestroyRenderPass, DestroyRenderPass)
DEFINE_HOST_ACCESSOR(vkCreateFramebuffer, CreateFramebuffer)
DEFINE_HOST_ACCESSOR(vkDestroyFramebuffer, DestroyFramebuffer)
DEFINE_HOST_ACCESSOR(vkCreateShaderModule, CreateShaderModule)
DEFINE_HOST_ACCESSOR(vkDestroyShaderModule, DestroyShaderModule)
DEFINE_HOST_ACCESSOR(vkCreatePipelineLayout, CreatePipelineLayout)
DEFINE_HOST_ACCESSOR(vkDestroyPipelineLayout, DestroyPipelineLayout)
DEFINE_HOST_ACCESSOR(vkCreateGraphicsPipelines, CreateGraphicsPipelines)
DEFINE_HOST_ACCESSOR(vkDestroyPipeline, DestroyPipeline)
DEFINE_HOST_ACCESSOR(vkCreateDescriptorSetLayout, CreateDescriptorSetLayout)
DEFINE_HOST_ACCESSOR(vkDestroyDescriptorSetLayout, DestroyDescriptorSetLayout)
DEFINE_HOST_ACCESSOR(vkCreateDescriptorPool, CreateDescriptorPool)
DEFINE_HOST_ACCESSOR(vkDestroyDescriptorPool, DestroyDescriptorPool)
DEFINE_HOST_ACCESSOR(vkAllocateDescriptorSets, AllocateDescriptorSets)
DEFINE_HOST_ACCESSOR(vkUpdateDescriptorSets, UpdateDescriptorSets)
DEFINE_HOST_ACCESSOR(vkCreateDescriptorUpdateTemplate, CreateDescriptorUpdateTemplate)
DEFINE_HOST_ACCESSOR(vkCreateDescriptorUpdateTemplateKHR, CreateDescriptorUpdateTemplateKHR)
DEFINE_HOST_ACCESSOR(vkDestroyDescriptorUpdateTemplate, DestroyDescriptorUpdateTemplate)
DEFINE_HOST_ACCESSOR(vkDestroyDescriptorUpdateTemplateKHR, DestroyDescriptorUpdateTemplateKHR)
DEFINE_HOST_ACCESSOR(vkUpdateDescriptorSetWithTemplate, UpdateDescriptorSetWithTemplate)
DEFINE_HOST_ACCESSOR(vkUpdateDescriptorSetWithTemplateKHR, UpdateDescriptorSetWithTemplateKHR)
DEFINE_HOST_ACCESSOR(vkCreateSampler, CreateSampler)
DEFINE_HOST_ACCESSOR(vkDestroySampler, DestroySampler)
DEFINE_HOST_ACCESSOR(vkCreateBuffer, CreateBuffer)
DEFINE_HOST_ACCESSOR(vkDestroyBuffer, DestroyBuffer)
DEFINE_HOST_ACCESSOR(vkGetBufferMemoryRequirements, GetBufferMemoryRequirements)
DEFINE_HOST_ACCESSOR(vkBindBufferMemory, BindBufferMemory)
DEFINE_HOST_ACCESSOR(vkBindBufferMemory2, BindBufferMemory2)
DEFINE_HOST_ACCESSOR(vkBindBufferMemory2KHR, BindBufferMemory2KHR)
DEFINE_HOST_ACCESSOR(vkMapMemory, MapMemory)
DEFINE_HOST_ACCESSOR(vkMapMemory2, MapMemory2)
DEFINE_HOST_ACCESSOR(vkMapMemory2KHR, MapMemory2KHR)
DEFINE_HOST_ACCESSOR(vkUnmapMemory, UnmapMemory)
DEFINE_HOST_ACCESSOR(vkUnmapMemory2, UnmapMemory2)
DEFINE_HOST_ACCESSOR(vkUnmapMemory2KHR, UnmapMemory2KHR)
DEFINE_HOST_ACCESSOR(vkFlushMappedMemoryRanges, FlushMappedMemoryRanges)
DEFINE_HOST_ACCESSOR(vkCreateCommandPool, CreateCommandPool)
DEFINE_HOST_ACCESSOR(vkDestroyCommandPool, DestroyCommandPool)
DEFINE_HOST_ACCESSOR(vkAllocateCommandBuffers, AllocateCommandBuffers)
DEFINE_HOST_ACCESSOR(vkFreeCommandBuffers, FreeCommandBuffers)
DEFINE_HOST_ACCESSOR(vkBeginCommandBuffer, BeginCommandBuffer)
DEFINE_HOST_ACCESSOR(vkEndCommandBuffer, EndCommandBuffer)
DEFINE_HOST_ACCESSOR(vkResetCommandBuffer, ResetCommandBuffer)
DEFINE_HOST_ACCESSOR(vkCreateFence, CreateFence)
DEFINE_HOST_ACCESSOR(vkDestroyFence, DestroyFence)
DEFINE_HOST_ACCESSOR(vkWaitForFences, WaitForFences)
DEFINE_HOST_ACCESSOR(vkResetFences, ResetFences)
DEFINE_HOST_ACCESSOR(vkQueueSubmit, QueueSubmit)
DEFINE_HOST_ACCESSOR(vkQueueSubmit2, QueueSubmit2)
DEFINE_HOST_ACCESSOR(vkQueueSubmit2KHR, QueueSubmit2KHR)
DEFINE_HOST_ACCESSOR(vkCmdBeginRenderPass, CmdBeginRenderPass)
DEFINE_HOST_ACCESSOR(vkCmdBeginRenderPass2, CmdBeginRenderPass2)
DEFINE_HOST_ACCESSOR(vkCmdBeginRenderPass2KHR, CmdBeginRenderPass2KHR)
DEFINE_HOST_ACCESSOR(vkCmdEndRenderPass, CmdEndRenderPass)
DEFINE_HOST_ACCESSOR(vkCmdBeginRendering, CmdBeginRendering)
DEFINE_HOST_ACCESSOR(vkCmdBeginRenderingKHR, CmdBeginRenderingKHR)
DEFINE_HOST_ACCESSOR(vkCmdBindPipeline, CmdBindPipeline)
DEFINE_HOST_ACCESSOR(vkCmdBindDescriptorSets, CmdBindDescriptorSets)
DEFINE_HOST_ACCESSOR(vkCmdPushConstants, CmdPushConstants)
DEFINE_HOST_ACCESSOR(vkCmdSetViewport, CmdSetViewport)
DEFINE_HOST_ACCESSOR(vkCmdSetScissor, CmdSetScissor)
DEFINE_HOST_ACCESSOR(vkCmdDraw, CmdDraw)
DEFINE_HOST_ACCESSOR(vkCmdDrawIndexed, CmdDrawIndexed)
DEFINE_HOST_ACCESSOR(vkCmdPipelineBarrier, CmdPipelineBarrier)
DEFINE_HOST_ACCESSOR(vkCmdPipelineBarrier2, CmdPipelineBarrier2)
DEFINE_HOST_ACCESSOR(vkCmdPipelineBarrier2KHR, CmdPipelineBarrier2KHR)
DEFINE_HOST_ACCESSOR(vkCmdCopyBufferToImage, CmdCopyBufferToImage)

#undef DEFINE_HOST_ACCESSOR

}

#endif
