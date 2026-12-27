#include "graphics/shader_names.h"
#include "graphics/sky_names.h"
#include "graphics/vulkan/generated/vk_sysv_thunks.h"
#include "graphics/vulkan/last_pass.h"
#include "graphics/vulkan/sky_shaders.h"
#include "graphics/vulkan/vulkan_host_headers.h"

#include <atomic>
#include <cstdlib>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <mutex>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

#define EXPORT __attribute__((visibility("default")))

extern "C" {
VkResult rishade_vk_intercept_vkCreateShaderModule(VkDevice device, const VkShaderModuleCreateInfo* pCreateInfo,
                                                  const VkAllocationCallbacks* pAllocator,
                                                  VkShaderModule* pShaderModule);
void rishade_vk_intercept_vkDestroyShaderModule(VkDevice device, VkShaderModule shaderModule,
                                               const VkAllocationCallbacks* pAllocator);
VkResult rishade_vk_intercept_vkCreateDescriptorSetLayout(VkDevice device,
                                                         const VkDescriptorSetLayoutCreateInfo* pCreateInfo,
                                                         const VkAllocationCallbacks* pAllocator,
                                                         VkDescriptorSetLayout* pSetLayout);
void rishade_vk_intercept_vkDestroyDescriptorSetLayout(VkDevice device, VkDescriptorSetLayout descriptorSetLayout,
                                                      const VkAllocationCallbacks* pAllocator);
VkResult rishade_vk_intercept_vkCreatePipelineLayout(VkDevice device, const VkPipelineLayoutCreateInfo* pCreateInfo,
                                                    const VkAllocationCallbacks* pAllocator,
                                                    VkPipelineLayout* pPipelineLayout);
void rishade_vk_intercept_vkDestroyPipelineLayout(VkDevice device, VkPipelineLayout pipelineLayout,
                                                 const VkAllocationCallbacks* pAllocator);
VkResult rishade_vk_intercept_vkCreateGraphicsPipelines(VkDevice device, VkPipelineCache pipelineCache,
                                                       uint32_t createInfoCount,
                                                       const VkGraphicsPipelineCreateInfo* pCreateInfos,
                                                       const VkAllocationCallbacks* pAllocator,
                                                       VkPipeline* pPipelines);
void rishade_vk_intercept_vkDestroyPipeline(VkDevice device, VkPipeline pipeline,
                                           const VkAllocationCallbacks* pAllocator);
void rishade_vk_intercept_vkCmdBindPipeline(VkCommandBuffer commandBuffer, VkPipelineBindPoint pipelineBindPoint,
                                           VkPipeline pipeline);
void rishade_vk_intercept_vkCmdBindDescriptorSets(VkCommandBuffer commandBuffer, VkPipelineBindPoint pipelineBindPoint,
                                                 VkPipelineLayout layout, uint32_t firstSet, uint32_t descriptorSetCount,
                                                 const VkDescriptorSet* pDescriptorSets, uint32_t dynamicOffsetCount,
                                                 const uint32_t* pDynamicOffsets);
void rishade_vk_intercept_vkUpdateDescriptorSets(VkDevice device, uint32_t descriptorWriteCount,
                                                const VkWriteDescriptorSet* pDescriptorWrites,
                                                uint32_t descriptorCopyCount,
                                                const VkCopyDescriptorSet* pDescriptorCopies);
VkResult rishade_vk_intercept_vkCreateDescriptorUpdateTemplate(
    VkDevice device, const VkDescriptorUpdateTemplateCreateInfo* pCreateInfo, const VkAllocationCallbacks* pAllocator,
    VkDescriptorUpdateTemplate* pDescriptorUpdateTemplate);
VkResult rishade_vk_intercept_vkCreateDescriptorUpdateTemplateKHR(
    VkDevice device, const VkDescriptorUpdateTemplateCreateInfo* pCreateInfo, const VkAllocationCallbacks* pAllocator,
    VkDescriptorUpdateTemplate* pDescriptorUpdateTemplate);
void rishade_vk_intercept_vkDestroyDescriptorUpdateTemplate(VkDevice device,
                                                         VkDescriptorUpdateTemplate descriptorUpdateTemplate,
                                                         const VkAllocationCallbacks* pAllocator);
void rishade_vk_intercept_vkDestroyDescriptorUpdateTemplateKHR(VkDevice device,
                                                            VkDescriptorUpdateTemplate descriptorUpdateTemplate,
                                                            const VkAllocationCallbacks* pAllocator);
void rishade_vk_intercept_vkUpdateDescriptorSetWithTemplate(VkDevice device, VkDescriptorSet descriptorSet,
                                                           VkDescriptorUpdateTemplate descriptorUpdateTemplate,
                                                           const void* pData);
void rishade_vk_intercept_vkUpdateDescriptorSetWithTemplateKHR(VkDevice device, VkDescriptorSet descriptorSet,
                                                              VkDescriptorUpdateTemplate descriptorUpdateTemplate,
                                                              const void* pData);
void rishade_vk_intercept_vkGetDeviceQueue(VkDevice device, uint32_t queueFamilyIndex, uint32_t queueIndex,
                                          VkQueue* pQueue);
void rishade_vk_intercept_vkGetDeviceQueue2(VkDevice device, const VkDeviceQueueInfo2* pQueueInfo, VkQueue* pQueue);
void rishade_vk_intercept_vkDestroyImageView(VkDevice device, VkImageView imageView,
                                            const VkAllocationCallbacks* pAllocator);
VkResult rishade_vk_intercept_vkCreateFramebuffer(VkDevice device, const VkFramebufferCreateInfo* pCreateInfo,
                                                 const VkAllocationCallbacks* pAllocator, VkFramebuffer* pFramebuffer);
void rishade_vk_intercept_vkDestroyFramebuffer(VkDevice device, VkFramebuffer framebuffer,
                                              const VkAllocationCallbacks* pAllocator);
void rishade_vk_intercept_vkCmdBeginRenderPass(VkCommandBuffer commandBuffer,
                                              const VkRenderPassBeginInfo* pRenderPassBegin,
                                              VkSubpassContents contents);
void rishade_vk_intercept_vkCmdBeginRenderPass2(VkCommandBuffer commandBuffer,
                                               const VkRenderPassBeginInfo* pRenderPassBegin,
                                               const VkSubpassBeginInfo* pSubpassBeginInfo);
void rishade_vk_intercept_vkCmdBeginRenderPass2KHR(VkCommandBuffer commandBuffer,
                                                  const VkRenderPassBeginInfo* pRenderPassBegin,
                                                  const VkSubpassBeginInfo* pSubpassBeginInfo);
void rishade_vk_intercept_vkCmdBeginRendering(VkCommandBuffer commandBuffer, const VkRenderingInfo* pRenderingInfo);
void rishade_vk_intercept_vkCmdBeginRenderingKHR(VkCommandBuffer commandBuffer, const VkRenderingInfo* pRenderingInfo);
void rishade_vk_intercept_vkCmdPipelineBarrier(VkCommandBuffer commandBuffer, VkPipelineStageFlags srcStageMask,
                                              VkPipelineStageFlags dstStageMask, VkDependencyFlags dependencyFlags,
                                              uint32_t memoryBarrierCount, const VkMemoryBarrier* pMemoryBarriers,
                                              uint32_t bufferMemoryBarrierCount,
                                              const VkBufferMemoryBarrier* pBufferMemoryBarriers,
                                              uint32_t imageMemoryBarrierCount,
                                              const VkImageMemoryBarrier* pImageMemoryBarriers);
void rishade_vk_intercept_vkCmdPipelineBarrier2(VkCommandBuffer commandBuffer, const VkDependencyInfo* pDependencyInfo);
void rishade_vk_intercept_vkCmdPipelineBarrier2KHR(VkCommandBuffer commandBuffer,
                                                 const VkDependencyInfo* pDependencyInfo);
void rishade_vk_intercept_vkCmdDraw(VkCommandBuffer commandBuffer, uint32_t vertexCount, uint32_t instanceCount,
                                   uint32_t firstVertex, uint32_t firstInstance);
void rishade_vk_intercept_vkCmdDrawIndexed(VkCommandBuffer commandBuffer, uint32_t indexCount, uint32_t instanceCount,
                                          uint32_t firstIndex, int32_t vertexOffset, uint32_t firstInstance);
VkResult rishade_vk_intercept_vkEndCommandBuffer(VkCommandBuffer commandBuffer);
VkResult rishade_vk_intercept_vkCreateRenderPass(VkDevice device, const VkRenderPassCreateInfo* pCreateInfo,
                                                const VkAllocationCallbacks* pAllocator, VkRenderPass* pRenderPass);
VkResult rishade_vk_intercept_vkCreateRenderPass2(VkDevice device, const VkRenderPassCreateInfo2* pCreateInfo,
                                                 const VkAllocationCallbacks* pAllocator, VkRenderPass* pRenderPass);
VkResult rishade_vk_intercept_vkCreateRenderPass2KHR(VkDevice device, const VkRenderPassCreateInfo2* pCreateInfo,
                                                    const VkAllocationCallbacks* pAllocator, VkRenderPass* pRenderPass);
void rishade_vk_intercept_vkDestroyRenderPass(VkDevice device, VkRenderPass renderPass,
                                             const VkAllocationCallbacks* pAllocator);
}

namespace rishade::vulkan {

namespace {

std::mutex g_dispatch_mutex;
std::atomic<PFN_vkSetDeviceLoaderData> g_set_loader_data{nullptr};
HostDispatch g_host{};
std::unordered_map<void*, PFN_vkGetInstanceProcAddr> g_gipa_by_instance;
std::unordered_map<void*, PFN_vkDestroyInstance> g_destroy_instance;
std::unordered_map<void*, PFN_vkGetPhysicalDeviceMemoryProperties> g_mem_props_by_phys;
std::once_flag g_config_once;
std::mutex g_live_config_mutex;
std::chrono::steady_clock::time_point g_live_config_checked{};
std::string g_live_config_contents;

void Trace(const char* message) {
  const char* enabled = std::getenv("VOIDSTRAP_RISHADE_TRACE");
  if (!enabled || std::strcmp(enabled, "1") != 0) return;
  std::fprintf(stderr, "[RiShadeTrace] %s\n", message);
  std::fflush(stderr);
  const char* path = std::getenv("VOIDSTRAP_RISHADE_TRACE_FILE");
  if (!path || !*path) path = "/tmp/voidstrap-rishade-trace.log";
  std::ofstream out(path, std::ios::app);
  if (out) out << "[RiShadeTrace] " << message << std::endl;
}

void* DispatchKey(void* handle) {
  return handle ? *reinterpret_cast<void**>(handle) : nullptr;
}

std::wstring ToWide(const char* text) {
  if (!text || !text[0]) return {};
  std::wstring out;
  for (const unsigned char* p = reinterpret_cast<const unsigned char*>(text); *p; ++p) {
    out.push_back(static_cast<wchar_t>(*p));
  }
  return out;
}

void ConfigureFromEnvOnce() {
  std::call_once(g_config_once, [] {
    SkyOptions options;
    options.live_controls = std::getenv("VOIDSTRAP_RISHADE_LIVE_CONFIG") != nullptr;
    if (const char* sky = std::getenv("VOIDSTRAP_RISHADE_SKY")) {
      if (IsKnownSkyName(sky)) options.sky = sky;
    }
    if (const char* pack = std::getenv("VOIDSTRAP_RISHADE_SHADER_PACK")) {
      options.shader_pack = ToWide(pack);
    }
    if (const char* shaders = std::getenv("VOIDSTRAP_RISHADE_SHADERS")) {
      ShaderStrengths strengths{};
      if (ParseShaderSpec(shaders, &strengths)) {
        options.look = ShaderLookFrom(strengths);
      }
    }
    if (const char* every = std::getenv("VOIDSTRAP_RISHADE_REFLECT_EVERYTHING")) {
      options.look.reflect_everything = (std::strcmp(every, "1") == 0);
    }
    if (const char* weather = std::getenv("VOIDSTRAP_RISHADE_WEATHER")) {
      options.weather = std::atoi(weather);
    }
    SetSkyInGame(false);
    ConfigureSkyShaders(options);
  });
}

void ReloadLiveLook() {
  const char* path = std::getenv("VOIDSTRAP_RISHADE_LIVE_CONFIG");
  if (!path || !*path) return;
  const auto now = std::chrono::steady_clock::now();
  std::lock_guard<std::mutex> guard(g_live_config_mutex);
  if (g_live_config_checked.time_since_epoch().count() != 0 && now - g_live_config_checked < std::chrono::milliseconds(150)) return;
  g_live_config_checked = now;
  SweepSkyLeftovers();
  std::ifstream file(path, std::ios::binary);
  if (!file) return;
  std::string contents((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
  if (contents.empty() || contents == g_live_config_contents) return;
  g_live_config_contents = contents;
  std::istringstream lines(contents);
  std::string line;
  std::string spec;
  std::string sky;
  bool reflect_everything = false;
  while (std::getline(lines, line)) {
    const std::size_t equal = line.find('=');
    if (equal == std::string::npos) continue;
    const std::string key = line.substr(0, equal);
    const std::string value = line.substr(equal + 1);
    if (key == "sky") {
      sky = value;
      continue;
    }
    if (key == "reflecteverything") {
      reflect_everything = value == "1";
      continue;
    }
    if (value == "0") continue;
    if (!spec.empty()) spec += ',';
    spec += key + '=' + value;
  }
  UpdateSkyShaderSky(sky);
  ShaderStrengths strengths{};
  if (!spec.empty() && !ParseShaderSpec(spec.c_str(), &strengths)) return;
  ShaderLook look = ShaderLookFrom(strengths);
  look.reflect_everything = reflect_everything;
  UpdateSkyShaderLook(look);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerCreateImage(VkDevice device, const VkImageCreateInfo* pCreateInfo,
                                                const VkAllocationCallbacks* pAllocator, VkImage* pImage) {
  VkImageCreateInfo wider{};
  const VkImageCreateInfo* used = pCreateInfo;
  if (pCreateInfo && WidenSkyTarget(device, *pCreateInfo, &wider)) used = &wider;
  VkResult res = g_host.CreateImage(device, used, pAllocator, pImage);
  if (res == VK_SUCCESS && used && pImage) RememberSkyTarget(*pImage, *used);
  return res;
}

VKAPI_ATTR void VKAPI_CALL LayerDestroyImage(VkDevice device, VkImage image, const VkAllocationCallbacks* pAllocator) {
  ForgetSkyTarget(image);
  g_host.DestroyImage(device, image, pAllocator);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerCreateImageView(VkDevice device, const VkImageViewCreateInfo* pCreateInfo,
                                                    const VkAllocationCallbacks* pAllocator, VkImageView* pView) {
  VkResult res = g_host.CreateImageView(device, pCreateInfo, pAllocator, pView);
  if (res == VK_SUCCESS && pCreateInfo && pView) RememberSkyView(*pView, *pCreateInfo);
  return res;
}

VKAPI_ATTR VkResult VKAPI_CALL LayerBindBufferMemory(VkDevice device, VkBuffer buffer, VkDeviceMemory memory,
                                                     VkDeviceSize memoryOffset) {
  VkResult res = g_host.BindBufferMemory(device, buffer, memory, memoryOffset);
  if (res == VK_SUCCESS) RememberSkyBuffer(buffer, memory, memoryOffset);
  return res;
}

VKAPI_ATTR VkResult VKAPI_CALL LayerBindBufferMemory2(VkDevice device, uint32_t bindInfoCount,
                                                      const VkBindBufferMemoryInfo* pBindInfos) {
  VkResult res = g_host.BindBufferMemory2(device, bindInfoCount, pBindInfos);
  if (res == VK_SUCCESS && pBindInfos) {
    for (uint32_t i = 0; i < bindInfoCount; ++i)
      RememberSkyBuffer(pBindInfos[i].buffer, pBindInfos[i].memory, pBindInfos[i].memoryOffset);
  }
  return res;
}

VKAPI_ATTR VkResult VKAPI_CALL LayerBindBufferMemory2KHR(VkDevice device, uint32_t bindInfoCount,
                                                         const VkBindBufferMemoryInfo* pBindInfos) {
  VkResult res = g_host.BindBufferMemory2KHR(device, bindInfoCount, pBindInfos);
  if (res == VK_SUCCESS && pBindInfos) {
    for (uint32_t i = 0; i < bindInfoCount; ++i)
      RememberSkyBuffer(pBindInfos[i].buffer, pBindInfos[i].memory, pBindInfos[i].memoryOffset);
  }
  return res;
}

VKAPI_ATTR void VKAPI_CALL LayerDestroyBuffer(VkDevice device, VkBuffer buffer,
                                              const VkAllocationCallbacks* pAllocator) {
  ForgetSkyBuffer(buffer);
  g_host.DestroyBuffer(device, buffer, pAllocator);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerMapMemory(VkDevice device, VkDeviceMemory memory, VkDeviceSize offset,
                                              VkDeviceSize size, VkMemoryMapFlags flags, void** ppData) {
  VkResult res = g_host.MapMemory(device, memory, offset, size, flags, ppData);
  if (res == VK_SUCCESS && ppData) RememberSkyMemory(memory, offset, size, *ppData);
  return res;
}

VKAPI_ATTR VkResult VKAPI_CALL LayerMapMemory2(VkDevice device, const VkMemoryMapInfo* pMemoryMapInfo, void** ppData) {
  VkResult res = g_host.MapMemory2(device, pMemoryMapInfo, ppData);
  if (res == VK_SUCCESS && pMemoryMapInfo && ppData)
    RememberSkyMemory(pMemoryMapInfo->memory, pMemoryMapInfo->offset, pMemoryMapInfo->size, *ppData);
  return res;
}

VKAPI_ATTR VkResult VKAPI_CALL LayerMapMemory2KHR(VkDevice device, const VkMemoryMapInfo* pMemoryMapInfo,
                                                  void** ppData) {
  VkResult res = g_host.MapMemory2KHR(device, pMemoryMapInfo, ppData);
  if (res == VK_SUCCESS && pMemoryMapInfo && ppData)
    RememberSkyMemory(pMemoryMapInfo->memory, pMemoryMapInfo->offset, pMemoryMapInfo->size, *ppData);
  return res;
}

VKAPI_ATTR void VKAPI_CALL LayerUnmapMemory(VkDevice device, VkDeviceMemory memory) {
  ForgetSkyMemory(memory);
  g_host.UnmapMemory(device, memory);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerUnmapMemory2(VkDevice device, const VkMemoryUnmapInfo* pMemoryUnmapInfo) {
  if (pMemoryUnmapInfo) ForgetSkyMemory(pMemoryUnmapInfo->memory);
  return g_host.UnmapMemory2(device, pMemoryUnmapInfo);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerUnmapMemory2KHR(VkDevice device, const VkMemoryUnmapInfo* pMemoryUnmapInfo) {
  if (pMemoryUnmapInfo) ForgetSkyMemory(pMemoryUnmapInfo->memory);
  return g_host.UnmapMemory2KHR(device, pMemoryUnmapInfo);
}

VKAPI_ATTR void VKAPI_CALL LayerFreeMemory(VkDevice device, VkDeviceMemory memory,
                                           const VkAllocationCallbacks* pAllocator) {
  ForgetSkyMemory(memory);
  g_host.FreeMemory(device, memory, pAllocator);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerAllocateCommandBuffers(VkDevice device,
                                                           const VkCommandBufferAllocateInfo* pAllocateInfo,
                                                           VkCommandBuffer* pCommandBuffers) {
  VkResult res = g_host.AllocateCommandBuffers(device, pAllocateInfo, pCommandBuffers);
  if (res == VK_SUCCESS && pAllocateInfo && pCommandBuffers)
    RememberSkyCommandLevel(pAllocateInfo->level, pAllocateInfo->commandBufferCount, pCommandBuffers);
  return res;
}

VKAPI_ATTR void VKAPI_CALL LayerFreeCommandBuffers(VkDevice device, VkCommandPool commandPool,
                                                   uint32_t commandBufferCount,
                                                   const VkCommandBuffer* pCommandBuffers) {
  if (pCommandBuffers) {
    for (uint32_t i = 0; i < commandBufferCount; ++i) ForgetSkyCommands(pCommandBuffers[i]);
  }
  g_host.FreeCommandBuffers(device, commandPool, commandBufferCount, pCommandBuffers);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerResetCommandBuffer(VkCommandBuffer commandBuffer, VkCommandBufferResetFlags flags) {
  ForgetSkyCommands(commandBuffer);
  return g_host.ResetCommandBuffer(commandBuffer, flags);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerQueueSubmit(VkQueue queue, uint32_t submitCount, const VkSubmitInfo* pSubmits,
                                                VkFence fence) {
  ReloadLiveLook();
  SendSkyMaps(queue);
  if (pSubmits && SkySubmitsWatched()) {
    for (uint32_t i = 0; i < submitCount; ++i) {
      for (uint32_t c = 0; c < pSubmits[i].commandBufferCount; ++c) NoteSkySubmitted(pSubmits[i].pCommandBuffers[c]);
    }
  }
  return g_host.QueueSubmit(queue, submitCount, pSubmits, fence);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerQueueSubmit2(VkQueue queue, uint32_t submitCount, const VkSubmitInfo2* pSubmits,
                                                 VkFence fence) {
  ReloadLiveLook();
  SendSkyMaps(queue);
  if (pSubmits && SkySubmitsWatched()) {
    for (uint32_t i = 0; i < submitCount; ++i) {
      for (uint32_t c = 0; c < pSubmits[i].commandBufferInfoCount; ++c)
        NoteSkySubmitted(pSubmits[i].pCommandBufferInfos[c].commandBuffer);
    }
  }
  return g_host.QueueSubmit2(queue, submitCount, pSubmits, fence);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerQueueSubmit2KHR(VkQueue queue, uint32_t submitCount, const VkSubmitInfo2* pSubmits,
                                                    VkFence fence) {
  ReloadLiveLook();
  SendSkyMaps(queue);
  if (pSubmits && SkySubmitsWatched()) {
    for (uint32_t i = 0; i < submitCount; ++i) {
      for (uint32_t c = 0; c < pSubmits[i].commandBufferInfoCount; ++c)
        NoteSkySubmitted(pSubmits[i].pCommandBufferInfos[c].commandBuffer);
    }
  }
  return g_host.QueueSubmit2KHR(queue, submitCount, pSubmits, fence);
}

VKAPI_ATTR void VKAPI_CALL LayerDestroyDevice(VkDevice device, const VkAllocationCallbacks* pAllocator) {
  ForgetSkyDevice(device);
  if (g_host.DestroyDevice) g_host.DestroyDevice(device, pAllocator);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerCreateInstance(const VkInstanceCreateInfo* pCreateInfo,
                                                   const VkAllocationCallbacks* pAllocator, VkInstance* pInstance) {
  Trace("vkCreateInstance entered");
  auto* chain = const_cast<VkLayerInstanceCreateInfo*>(
      reinterpret_cast<const VkLayerInstanceCreateInfo*>(pCreateInfo->pNext));
  while (chain && !(chain->sType == VK_STRUCTURE_TYPE_LOADER_INSTANCE_CREATE_INFO &&
                    chain->function == VK_LAYER_LINK_INFO)) {
    chain = const_cast<VkLayerInstanceCreateInfo*>(reinterpret_cast<const VkLayerInstanceCreateInfo*>(chain->pNext));
  }
  if (!chain) {
    Trace("vkCreateInstance has no loader link info");
    return VK_ERROR_INITIALIZATION_FAILED;
  }
  Trace("vkCreateInstance found loader link info");
  PFN_vkGetInstanceProcAddr gipa = chain->u.pLayerInfo->pfnNextGetInstanceProcAddr;
  chain->u.pLayerInfo = chain->u.pLayerInfo->pNext;
  auto create = reinterpret_cast<PFN_vkCreateInstance>(gipa(VK_NULL_HANDLE, "vkCreateInstance"));
  if (!create) {
    Trace("vkCreateInstance could not resolve the next layer");
    return VK_ERROR_INITIALIZATION_FAILED;
  }
  VkResult res = create(pCreateInfo, pAllocator, pInstance);
  Trace(res == VK_SUCCESS ? "downstream vkCreateInstance succeeded" : "downstream vkCreateInstance failed");
  if (res != VK_SUCCESS) return res;

  Trace("RiShade configuration entered");
  ConfigureFromEnvOnce();
  Trace("RiShade configuration completed");

  std::lock_guard<std::mutex> lock(g_dispatch_mutex);
  void* key = DispatchKey(*pInstance);
  g_gipa_by_instance[key] = gipa;
  g_destroy_instance[key] = reinterpret_cast<PFN_vkDestroyInstance>(gipa(*pInstance, "vkDestroyInstance"));
  g_mem_props_by_phys[key] =
      reinterpret_cast<PFN_vkGetPhysicalDeviceMemoryProperties>(gipa(*pInstance, "vkGetPhysicalDeviceMemoryProperties"));
  g_host.GetPhysicalDeviceFormatProperties =
      reinterpret_cast<PFN_vkGetPhysicalDeviceFormatProperties>(gipa(*pInstance, "vkGetPhysicalDeviceFormatProperties"));
  g_host.GetPhysicalDeviceImageFormatProperties =
      reinterpret_cast<PFN_vkGetPhysicalDeviceImageFormatProperties>(gipa(*pInstance, "vkGetPhysicalDeviceImageFormatProperties"));
  g_host.GetPhysicalDeviceQueueFamilyProperties =
      reinterpret_cast<PFN_vkGetPhysicalDeviceQueueFamilyProperties>(gipa(*pInstance, "vkGetPhysicalDeviceQueueFamilyProperties"));
  return res;
}

VKAPI_ATTR void VKAPI_CALL LayerDestroyInstance(VkInstance instance, const VkAllocationCallbacks* pAllocator) {
  PFN_vkDestroyInstance destroy = nullptr;
  {
    std::lock_guard<std::mutex> lock(g_dispatch_mutex);
    void* key = DispatchKey(instance);
    auto it = g_destroy_instance.find(key);
    if (it != g_destroy_instance.end()) destroy = it->second;
    g_gipa_by_instance.erase(key);
    g_destroy_instance.erase(key);
    g_mem_props_by_phys.erase(key);
  }
  if (destroy) destroy(instance, pAllocator);
}

VKAPI_ATTR VkResult VKAPI_CALL LayerCreateDevice(VkPhysicalDevice physicalDevice, const VkDeviceCreateInfo* pCreateInfo,
                                                 const VkAllocationCallbacks* pAllocator, VkDevice* pDevice) {
  Trace("vkCreateDevice entered");
  auto* chain = const_cast<VkLayerDeviceCreateInfo*>(
      reinterpret_cast<const VkLayerDeviceCreateInfo*>(pCreateInfo->pNext));
  while (chain && !(chain->sType == VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO &&
                    chain->function == VK_LAYER_LINK_INFO)) {
    chain = const_cast<VkLayerDeviceCreateInfo*>(reinterpret_cast<const VkLayerDeviceCreateInfo*>(chain->pNext));
  }
  if (!chain) {
    Trace("vkCreateDevice has no loader link info");
    return VK_ERROR_INITIALIZATION_FAILED;
  }
  PFN_vkGetInstanceProcAddr gipa = chain->u.pLayerInfo->pfnNextGetInstanceProcAddr;
  PFN_vkGetDeviceProcAddr gdpa = chain->u.pLayerInfo->pfnNextGetDeviceProcAddr;
  chain->u.pLayerInfo = chain->u.pLayerInfo->pNext;
  auto create = reinterpret_cast<PFN_vkCreateDevice>(gipa(VK_NULL_HANDLE, "vkCreateDevice"));
  if (!create) {
    Trace("vkCreateDevice could not resolve the next layer");
    return VK_ERROR_INITIALIZATION_FAILED;
  }
  PFN_vkSetDeviceLoaderData set_loader_data = nullptr;
  for (auto* link = reinterpret_cast<const VkLayerDeviceCreateInfo*>(pCreateInfo->pNext); link;
       link = reinterpret_cast<const VkLayerDeviceCreateInfo*>(link->pNext)) {
    if (link->sType == VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO && link->function == VK_LOADER_DATA_CALLBACK)
      set_loader_data = link->u.pfnSetDeviceLoaderData;
  }
  VkResult res = create(physicalDevice, pCreateInfo, pAllocator, pDevice);
  Trace(res == VK_SUCCESS ? "downstream vkCreateDevice succeeded" : "downstream vkCreateDevice failed");
  if (res != VK_SUCCESS) return res;
  g_set_loader_data.store(set_loader_data, std::memory_order_release);

#define LOAD_DEV(field, name) g_host.field = reinterpret_cast<decltype(g_host.field)>(gdpa(*pDevice, name))
  LOAD_DEV(GetDeviceProcAddr, "vkGetDeviceProcAddr");
  LOAD_DEV(DeviceWaitIdle, "vkDeviceWaitIdle");
  LOAD_DEV(DestroyDevice, "vkDestroyDevice");
  LOAD_DEV(GetDeviceQueue, "vkGetDeviceQueue");
  LOAD_DEV(GetDeviceQueue2, "vkGetDeviceQueue2");
  LOAD_DEV(CreateImage, "vkCreateImage");
  LOAD_DEV(DestroyImage, "vkDestroyImage");
  LOAD_DEV(GetImageMemoryRequirements, "vkGetImageMemoryRequirements");
  LOAD_DEV(AllocateMemory, "vkAllocateMemory");
  LOAD_DEV(FreeMemory, "vkFreeMemory");
  LOAD_DEV(BindImageMemory, "vkBindImageMemory");
  LOAD_DEV(CreateImageView, "vkCreateImageView");
  LOAD_DEV(DestroyImageView, "vkDestroyImageView");
  LOAD_DEV(CreateRenderPass, "vkCreateRenderPass");
  LOAD_DEV(CreateRenderPass2, "vkCreateRenderPass2");
  LOAD_DEV(CreateRenderPass2KHR, "vkCreateRenderPass2KHR");
  LOAD_DEV(DestroyRenderPass, "vkDestroyRenderPass");
  LOAD_DEV(CreateFramebuffer, "vkCreateFramebuffer");
  LOAD_DEV(DestroyFramebuffer, "vkDestroyFramebuffer");
  LOAD_DEV(CreateShaderModule, "vkCreateShaderModule");
  LOAD_DEV(DestroyShaderModule, "vkDestroyShaderModule");
  LOAD_DEV(CreatePipelineLayout, "vkCreatePipelineLayout");
  LOAD_DEV(DestroyPipelineLayout, "vkDestroyPipelineLayout");
  LOAD_DEV(CreateGraphicsPipelines, "vkCreateGraphicsPipelines");
  LOAD_DEV(DestroyPipeline, "vkDestroyPipeline");
  LOAD_DEV(CreateDescriptorSetLayout, "vkCreateDescriptorSetLayout");
  LOAD_DEV(DestroyDescriptorSetLayout, "vkDestroyDescriptorSetLayout");
  LOAD_DEV(CreateDescriptorPool, "vkCreateDescriptorPool");
  LOAD_DEV(DestroyDescriptorPool, "vkDestroyDescriptorPool");
  LOAD_DEV(AllocateDescriptorSets, "vkAllocateDescriptorSets");
  LOAD_DEV(UpdateDescriptorSets, "vkUpdateDescriptorSets");
  LOAD_DEV(CreateDescriptorUpdateTemplate, "vkCreateDescriptorUpdateTemplate");
  LOAD_DEV(CreateDescriptorUpdateTemplateKHR, "vkCreateDescriptorUpdateTemplateKHR");
  LOAD_DEV(DestroyDescriptorUpdateTemplate, "vkDestroyDescriptorUpdateTemplate");
  LOAD_DEV(DestroyDescriptorUpdateTemplateKHR, "vkDestroyDescriptorUpdateTemplateKHR");
  LOAD_DEV(UpdateDescriptorSetWithTemplate, "vkUpdateDescriptorSetWithTemplate");
  LOAD_DEV(UpdateDescriptorSetWithTemplateKHR, "vkUpdateDescriptorSetWithTemplateKHR");
  LOAD_DEV(CreateSampler, "vkCreateSampler");
  LOAD_DEV(DestroySampler, "vkDestroySampler");
  LOAD_DEV(CreateBuffer, "vkCreateBuffer");
  LOAD_DEV(DestroyBuffer, "vkDestroyBuffer");
  LOAD_DEV(GetBufferMemoryRequirements, "vkGetBufferMemoryRequirements");
  LOAD_DEV(BindBufferMemory, "vkBindBufferMemory");
  LOAD_DEV(BindBufferMemory2, "vkBindBufferMemory2");
  LOAD_DEV(BindBufferMemory2KHR, "vkBindBufferMemory2KHR");
  LOAD_DEV(MapMemory, "vkMapMemory");
  LOAD_DEV(MapMemory2, "vkMapMemory2");
  LOAD_DEV(MapMemory2KHR, "vkMapMemory2KHR");
  LOAD_DEV(UnmapMemory, "vkUnmapMemory");
  LOAD_DEV(UnmapMemory2, "vkUnmapMemory2");
  LOAD_DEV(UnmapMemory2KHR, "vkUnmapMemory2KHR");
  LOAD_DEV(FlushMappedMemoryRanges, "vkFlushMappedMemoryRanges");
  LOAD_DEV(CreateCommandPool, "vkCreateCommandPool");
  LOAD_DEV(DestroyCommandPool, "vkDestroyCommandPool");
  LOAD_DEV(AllocateCommandBuffers, "vkAllocateCommandBuffers");
  LOAD_DEV(FreeCommandBuffers, "vkFreeCommandBuffers");
  LOAD_DEV(BeginCommandBuffer, "vkBeginCommandBuffer");
  LOAD_DEV(EndCommandBuffer, "vkEndCommandBuffer");
  LOAD_DEV(ResetCommandBuffer, "vkResetCommandBuffer");
  LOAD_DEV(CreateFence, "vkCreateFence");
  LOAD_DEV(DestroyFence, "vkDestroyFence");
  LOAD_DEV(WaitForFences, "vkWaitForFences");
  LOAD_DEV(ResetFences, "vkResetFences");
  LOAD_DEV(QueueSubmit, "vkQueueSubmit");
  LOAD_DEV(QueueSubmit2, "vkQueueSubmit2");
  LOAD_DEV(QueueSubmit2KHR, "vkQueueSubmit2KHR");
  LOAD_DEV(CmdBeginRenderPass, "vkCmdBeginRenderPass");
  LOAD_DEV(CmdBeginRenderPass2, "vkCmdBeginRenderPass2");
  LOAD_DEV(CmdBeginRenderPass2KHR, "vkCmdBeginRenderPass2KHR");
  LOAD_DEV(CmdEndRenderPass, "vkCmdEndRenderPass");
  LOAD_DEV(CmdBeginRendering, "vkCmdBeginRendering");
  LOAD_DEV(CmdBeginRenderingKHR, "vkCmdBeginRenderingKHR");
  LOAD_DEV(CmdBindPipeline, "vkCmdBindPipeline");
  LOAD_DEV(CmdBindDescriptorSets, "vkCmdBindDescriptorSets");
  LOAD_DEV(CmdPushConstants, "vkCmdPushConstants");
  LOAD_DEV(CmdSetViewport, "vkCmdSetViewport");
  LOAD_DEV(CmdSetScissor, "vkCmdSetScissor");
  LOAD_DEV(CmdDraw, "vkCmdDraw");
  LOAD_DEV(CmdDrawIndexed, "vkCmdDrawIndexed");
  LOAD_DEV(CmdPipelineBarrier, "vkCmdPipelineBarrier");
  LOAD_DEV(CmdPipelineBarrier2, "vkCmdPipelineBarrier2");
  LOAD_DEV(CmdPipelineBarrier2KHR, "vkCmdPipelineBarrier2KHR");
  LOAD_DEV(CmdCopyBufferToImage, "vkCmdCopyBufferToImage");
#undef LOAD_DEV

  PFN_vkGetPhysicalDeviceMemoryProperties mem_fn = nullptr;
  {
    std::lock_guard<std::mutex> lock(g_dispatch_mutex);
    auto it = g_mem_props_by_phys.find(DispatchKey(physicalDevice));
    if (it != g_mem_props_by_phys.end()) mem_fn = it->second;
  }
  VkPhysicalDeviceMemoryProperties memory{};
  if (mem_fn) mem_fn(physicalDevice, &memory);
  RememberSkyDevice(*pDevice, physicalDevice, memory);
  return res;
}

}

// The loader never sees the command buffers RiShade makes, so the layers below it could not tell their device.
VkResult RegisterWithLoader(VkDevice device, VkCommandBuffer commands) {
  if (const auto set = g_set_loader_data.load(std::memory_order_acquire)) return set(device, commands);
  *reinterpret_cast<void**>(commands) = *reinterpret_cast<void**>(device);
  return VK_SUCCESS;
}

HostDispatch* GetHostDispatch() {
  return &g_host;
}

}

extern "C" {

EXPORT PFN_vkVoidFunction VKAPI_CALL voidstrap_rishade_GetDeviceProcAddr(VkDevice device, const char* name);
EXPORT PFN_vkVoidFunction VKAPI_CALL voidstrap_rishade_GetInstanceProcAddr(VkInstance instance, const char* name);

EXPORT PFN_vkVoidFunction VKAPI_CALL voidstrap_rishade_GetDeviceProcAddr(VkDevice device, const char* name) {
  if (!name) return nullptr;
  if (!std::strcmp(name, "vkGetDeviceProcAddr")) return reinterpret_cast<PFN_vkVoidFunction>(voidstrap_rishade_GetDeviceProcAddr);
  if (!std::strcmp(name, "vkDestroyDevice")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerDestroyDevice);
  if (!std::strcmp(name, "vkCreateImage")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerCreateImage);
  if (!std::strcmp(name, "vkDestroyImage")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerDestroyImage);
  if (!std::strcmp(name, "vkCreateImageView")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerCreateImageView);
  if (!std::strcmp(name, "vkBindBufferMemory")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerBindBufferMemory);
  if (!std::strcmp(name, "vkBindBufferMemory2")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerBindBufferMemory2);
  if (!std::strcmp(name, "vkBindBufferMemory2KHR")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerBindBufferMemory2KHR);
  if (!std::strcmp(name, "vkDestroyBuffer")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerDestroyBuffer);
  if (!std::strcmp(name, "vkMapMemory")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerMapMemory);
  if (!std::strcmp(name, "vkMapMemory2")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerMapMemory2);
  if (!std::strcmp(name, "vkMapMemory2KHR")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerMapMemory2KHR);
  if (!std::strcmp(name, "vkUnmapMemory")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerUnmapMemory);
  if (!std::strcmp(name, "vkUnmapMemory2")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerUnmapMemory2);
  if (!std::strcmp(name, "vkUnmapMemory2KHR")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerUnmapMemory2KHR);
  if (!std::strcmp(name, "vkFreeMemory")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerFreeMemory);
  if (!std::strcmp(name, "vkAllocateCommandBuffers")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerAllocateCommandBuffers);
  if (!std::strcmp(name, "vkFreeCommandBuffers")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerFreeCommandBuffers);
  if (!std::strcmp(name, "vkResetCommandBuffer")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerResetCommandBuffer);
  if (!std::strcmp(name, "vkQueueSubmit")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerQueueSubmit);
  if (!std::strcmp(name, "vkQueueSubmit2")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerQueueSubmit2);
  if (!std::strcmp(name, "vkQueueSubmit2KHR")) return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerQueueSubmit2KHR);

#define INTERCEPT(vk_name) \
  if (!std::strcmp(name, #vk_name)) return reinterpret_cast<PFN_vkVoidFunction>(rishade_vk_intercept_##vk_name)

  INTERCEPT(vkCreateShaderModule);
  INTERCEPT(vkDestroyShaderModule);
  INTERCEPT(vkCreateDescriptorSetLayout);
  INTERCEPT(vkDestroyDescriptorSetLayout);
  INTERCEPT(vkCreatePipelineLayout);
  INTERCEPT(vkDestroyPipelineLayout);
  INTERCEPT(vkCreateGraphicsPipelines);
  INTERCEPT(vkDestroyPipeline);
  INTERCEPT(vkCmdBindPipeline);
  INTERCEPT(vkCmdBindDescriptorSets);
  INTERCEPT(vkUpdateDescriptorSets);
  INTERCEPT(vkCreateDescriptorUpdateTemplate);
  INTERCEPT(vkCreateDescriptorUpdateTemplateKHR);
  INTERCEPT(vkDestroyDescriptorUpdateTemplate);
  INTERCEPT(vkDestroyDescriptorUpdateTemplateKHR);
  INTERCEPT(vkUpdateDescriptorSetWithTemplate);
  INTERCEPT(vkUpdateDescriptorSetWithTemplateKHR);
  INTERCEPT(vkGetDeviceQueue);
  INTERCEPT(vkGetDeviceQueue2);
  INTERCEPT(vkDestroyImageView);
  INTERCEPT(vkCreateFramebuffer);
  INTERCEPT(vkDestroyFramebuffer);
  INTERCEPT(vkCmdBeginRenderPass);
  INTERCEPT(vkCmdBeginRenderPass2);
  INTERCEPT(vkCmdBeginRenderPass2KHR);
  INTERCEPT(vkCmdBeginRendering);
  INTERCEPT(vkCmdBeginRenderingKHR);
  INTERCEPT(vkCmdPipelineBarrier);
  INTERCEPT(vkCmdPipelineBarrier2);
  INTERCEPT(vkCmdPipelineBarrier2KHR);
  INTERCEPT(vkCmdDraw);
  INTERCEPT(vkCmdDrawIndexed);
  INTERCEPT(vkEndCommandBuffer);
  INTERCEPT(vkCreateRenderPass);
  INTERCEPT(vkCreateRenderPass2);
  INTERCEPT(vkCreateRenderPass2KHR);
  INTERCEPT(vkDestroyRenderPass);
#undef INTERCEPT

  return rishade::vulkan::GetHostDispatch()->GetDeviceProcAddr
             ? rishade::vulkan::GetHostDispatch()->GetDeviceProcAddr(device, name)
             : nullptr;
}

EXPORT PFN_vkVoidFunction VKAPI_CALL voidstrap_rishade_GetInstanceProcAddr(VkInstance instance, const char* name) {
  if (!name) return nullptr;
  if (!std::strcmp(name, "vkGetInstanceProcAddr"))
    return reinterpret_cast<PFN_vkVoidFunction>(voidstrap_rishade_GetInstanceProcAddr);
  if (!std::strcmp(name, "vkCreateInstance")) {
    rishade::vulkan::Trace("GetInstanceProcAddr: vkCreateInstance");
    return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerCreateInstance);
  }
  if (!std::strcmp(name, "vkDestroyInstance"))
    return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerDestroyInstance);
  if (!std::strcmp(name, "vkCreateDevice")) {
    rishade::vulkan::Trace("GetInstanceProcAddr: vkCreateDevice");
    return reinterpret_cast<PFN_vkVoidFunction>(rishade::vulkan::LayerCreateDevice);
  }
  if (!std::strcmp(name, "vkGetDeviceProcAddr"))
    return reinterpret_cast<PFN_vkVoidFunction>(voidstrap_rishade_GetDeviceProcAddr);
  std::lock_guard<std::mutex> lock(rishade::vulkan::g_dispatch_mutex);
  auto it = rishade::vulkan::g_gipa_by_instance.find(rishade::vulkan::DispatchKey(instance));
  if (it != rishade::vulkan::g_gipa_by_instance.end() && it->second) return it->second(instance, name);
  return nullptr;
}

EXPORT VkResult VKAPI_CALL voidstrap_rishade_NegotiateLoaderLayerInterfaceVersion(VkNegotiateLayerInterface* version) {
  rishade::vulkan::Trace("NegotiateLoaderLayerInterfaceVersion entered");
  if (!version || version->sType != LAYER_NEGOTIATE_INTERFACE_STRUCT) return VK_ERROR_INITIALIZATION_FAILED;
  if (version->loaderLayerInterfaceVersion > 2) version->loaderLayerInterfaceVersion = 2;
  version->pfnGetInstanceProcAddr = voidstrap_rishade_GetInstanceProcAddr;
  version->pfnGetDeviceProcAddr = voidstrap_rishade_GetDeviceProcAddr;
  rishade::vulkan::Trace("NegotiateLoaderLayerInterfaceVersion succeeded");
  return VK_SUCCESS;
}

}
