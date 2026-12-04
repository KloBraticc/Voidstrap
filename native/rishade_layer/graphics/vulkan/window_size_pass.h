#ifndef RISHADE_GRAPHICS_VULKAN_WINDOW_SIZE_PASS_H_
#define RISHADE_GRAPHICS_VULKAN_WINDOW_SIZE_PASS_H_

#include <cstdint>
#include <string>

#include "graphics/vulkan/vulkan_host_headers.h"

namespace rishade::vulkan {

struct WindowSizeScale {
  VkExtent2D guest{};
  VkExtent2D window{};
  bool Usable() const { return false; }
  bool Differs() const { return false; }
};

inline VkViewport WindowSizeViewport(const WindowSizeScale&, const VkViewport& viewport) { return viewport; }
inline VkRect2D WindowSizeRect(const WindowSizeScale&, const VkRect2D& rect) { return rect; }
inline bool WindowSizePassActive() { return false; }
inline bool CreateWindowSizeFrame(VkDevice, const VkFramebufferCreateInfo&, VkFramebuffer*, VkResult*) { return false; }
inline void ForgetWindowSizeView(VkImageView) {}
inline void ForgetWindowSizeFrame(VkFramebuffer) {}
inline bool WindowSizeFrameScale(VkFramebuffer, WindowSizeScale*) { return false; }
inline bool BeginWindowSizePass(VkCommandBuffer, const VkRenderPassBeginInfo&, VkRenderPassBeginInfo*) { return false; }
inline void WindowSizePassBegun(VkCommandBuffer) {}
inline void NoteWindowSizeRendering(const VkRenderingInfo&) {}
inline void NoteWindowSizePipelines(std::uint32_t, const VkGraphicsPipelineCreateInfo*, const VkPipeline*) {}
inline void ForgetWindowSizePipeline(VkPipeline) {}
inline void NoteWindowSizeBind(VkCommandBuffer, VkPipeline) {}
inline void NoteWindowSizeTransfer(VkImage, const char*) {}
inline void NoteWindowSizeExecute(VkCommandBuffer) {}
inline void ForgetWindowSizeCommands(VkCommandBuffer) {}

}

#endif
