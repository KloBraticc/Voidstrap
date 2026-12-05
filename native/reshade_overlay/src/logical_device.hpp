#ifndef LOGICAL_DEVICE_HPP_INCLUDED
#define LOGICAL_DEVICE_HPP_INCLUDED
#include <vector>
#include <map>
#include <fstream>
#include <string>
#include <iostream>
#include <vector>
#include <memory>

#include "vulkan_include.hpp"
#include "vkdispatch.hpp"

namespace vkBasalt
{
    struct OverlayPersistentState;  // Forward declaration
    class ImGuiOverlay;  // Forward declaration
    class DepthResolver;

    struct LogicalDevice
    {
        DeviceDispatch           vkd;
        InstanceDispatch         vki;
        VkDevice                 device;
        VkPhysicalDevice         physicalDevice;
        VkInstance               instance;
        VkQueue                  queue;
        uint32_t                 queueFamilyIndex;
        VkCommandPool            commandPool;
        bool                     supportsMutableFormat;
        std::vector<VkImage>     depthImages;
        std::vector<VkFormat>    depthFormats;
        std::vector<VkImageView> depthImageViews;  // Same order as depthImages, VK_NULL_HANDLE until memory is bound
        std::vector<VkExtent2D>  depthExtents;
        std::vector<VkSampleCountFlagBits> depthSamples;
        std::shared_ptr<DepthResolver> depthResolver;
        // Layout games leave their depth attachments in after a render pass, by format and sample count
        std::map<uint64_t, VkImageLayout> depthFinalLayouts;
        bool depthDirty = false;
        std::vector<VkImageView> retiredDepthViews;  // Destroyed after the layer's queue is idle  // A depth buffer appeared or went away, re-pick at the next present  // Set while the chosen depth buffer is multisampled
        VkImage                  activeDepthImage = VK_NULL_HANDLE;

        // Persistent overlay state that survives swapchain recreation
        std::unique_ptr<OverlayPersistentState> overlayPersistentState;

        // ImGui overlay - lives at device level to survive swapchain recreation
        std::unique_ptr<ImGuiOverlay> imguiOverlay;
    };
} // namespace vkBasalt

#endif // LOGICAL_DEVICE_HPP_INCLUDED
