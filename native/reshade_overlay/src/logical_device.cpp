#include "logical_device.hpp"

#include <algorithm>
#include <cstring>

#include "depth_tracker.hpp"
#include "effects/effect_library.hpp"
#include "imgui_overlay.hpp"
#include "swapchain_renderer.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr uint64_t longestGpuWait = 5'000'000'000;

        std::vector<uint8_t>& savedPipelineCache()
        {
            static auto* const data = new std::vector<uint8_t>();
            return *data;
        }
    } // namespace

    LogicalDevice::LogicalDevice() = default;

    LogicalDevice::~LogicalDevice()
    {
        renderers.clear();
        imguiOverlay.reset();
        effectLibrary.reset();
        depthTracker.reset();
        if (pipelineCache == VK_NULL_HANDLE)
            return;

        size_t               size = 0;
        std::vector<uint8_t> data;
        if (vkd.GetPipelineCacheData(device, pipelineCache, &size, nullptr) == VK_SUCCESS)
        {
            data.resize(size);
            if (vkd.GetPipelineCacheData(device, pipelineCache, &size, data.data()) == VK_SUCCESS)
            {
                data.resize(size);
                savedPipelineCache() = std::move(data);
            }
        }
        vkd.DestroyPipelineCache(device, pipelineCache, nullptr);
    }

    void LogicalDevice::createPipelineCache()
    {
        const auto&               data = savedPipelineCache();
        VkPipelineCacheCreateInfo info = {};
        info.sType                     = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO;

        VkPipelineCacheHeaderVersionOne header = {};
        if (data.size() >= sizeof(header))
        {
            std::memcpy(&header, data.data(), sizeof(header));
            const bool sameDriver = header.vendorID == properties.vendorID && header.deviceID == properties.deviceID
                                    && std::equal(header.pipelineCacheUUID, header.pipelineCacheUUID + VK_UUID_SIZE, properties.pipelineCacheUUID);
            if (sameDriver)
            {
                info.initialDataSize = data.size();
                info.pInitialData    = data.data();
            }
        }
        if (vkd.CreatePipelineCache(device, &info, nullptr, &pipelineCache) != VK_SUCCESS)
            pipelineCache = VK_NULL_HANDLE;
    }

    DeviceQueue* LogicalDevice::findQueue(VkQueue queue) const
    {
        const auto found = std::find_if(queues.begin(), queues.end(), [queue](const auto& candidate) { return candidate->queue == queue; });
        return found != queues.end() ? found->get() : nullptr;
    }

    DeviceQueue* LogicalDevice::renderQueueFor(VkQueue presentQueue) const
    {
        DeviceQueue* own = findQueue(presentQueue);
        if (own != nullptr && (own->flags & VK_QUEUE_GRAPHICS_BIT) != 0)
            return own;
        const auto graphics =
            std::find_if(queues.begin(), queues.end(), [](const auto& candidate) { return (candidate->flags & VK_QUEUE_GRAPHICS_BIT) != 0; });
        return graphics != queues.end() ? graphics->get() : nullptr;
    }

    bool LogicalDevice::supportsFormat(VkFormat format, VkFormatFeatureFlags wanted) const
    {
        VkFormatProperties formatProperties = {};
        vki.GetPhysicalDeviceFormatProperties(physicalDevice, format, &formatProperties);
        return (formatProperties.optimalTilingFeatures & wanted) == wanted;
    }

    VkResult LogicalDevice::waitForFence(VkFence fence)
    {
        const VkResult result = vkd.WaitForFences(device, 1, &fence, VK_TRUE, longestGpuWait);
        if (result == VK_SUCCESS)
            return result;
        if (!lost.exchange(true))
            Logger::err(result == VK_TIMEOUT ? "the graphics card stopped answering, effects are turned off"
                                             : "the graphics device was lost, effects are turned off");
        return result;
    }
} // namespace vkBasalt
