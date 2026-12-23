#ifndef LOGICAL_DEVICE_HPP_INCLUDED
#define LOGICAL_DEVICE_HPP_INCLUDED

#include <atomic>
#include <map>
#include <memory>
#include <mutex>
#include <vector>

#include "vulkan_include.hpp"
#include "vkdispatch.hpp"

namespace vkBasalt
{
    class DepthTracker;
    class EffectLibrary;
    class ImGuiOverlay;
    class SwapchainRenderer;

    struct DeviceQueue
    {
        VkQueue      queue            = VK_NULL_HANDLE;
        uint32_t     familyIndex      = 0;
        VkQueueFlags flags            = 0;
        uint32_t     timestampBits    = 0;
        std::recursive_mutex submissionMutex;
    };

    struct LogicalDevice
    {
        LogicalDevice();
        ~LogicalDevice();

        DeviceDispatch   vkd;
        InstanceDispatch vki;
        VkDevice         device         = VK_NULL_HANDLE;
        VkPhysicalDevice physicalDevice = VK_NULL_HANDLE;
        VkInstance       instance       = VK_NULL_HANDLE;
        VkPipelineCache  pipelineCache  = VK_NULL_HANDLE;
        uint32_t         apiVersion     = VK_API_VERSION_1_0;

        VkPhysicalDeviceProperties       properties       = {};
        VkPhysicalDeviceMemoryProperties memoryProperties = {};
        VkPhysicalDeviceFeatures         features         = {};

        bool supportsMutableFormat   = false;
        bool supportsImageFormatList = false;
        bool supportsImageViewUsage  = false;
        bool guardsQueues            = false;

        std::atomic<bool> lost = false;

        std::vector<std::unique_ptr<DeviceQueue>> queues;

        std::unique_ptr<DepthTracker>  depthTracker;
        std::unique_ptr<EffectLibrary> effectLibrary;
        std::unique_ptr<ImGuiOverlay>  imguiOverlay;

        std::map<VkSwapchainKHR, std::unique_ptr<SwapchainRenderer>> renderers;

        DeviceQueue* findQueue(VkQueue queue) const;
        DeviceQueue* renderQueueFor(VkQueue presentQueue) const;
        bool         supportsFormat(VkFormat format, VkFormatFeatureFlags features) const;
        VkResult     waitForFence(VkFence fence);
        void         createPipelineCache();
    };
} // namespace vkBasalt

#endif // LOGICAL_DEVICE_HPP_INCLUDED
