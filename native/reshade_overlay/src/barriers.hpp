#ifndef BARRIERS_HPP_INCLUDED
#define BARRIERS_HPP_INCLUDED

#include <unordered_map>
#include <vector>

#include "vulkan_include.hpp"
#include "logical_device.hpp"

namespace vkBasalt
{
    enum class ImageUse
    {
        Discarded,
        Presented,
        Sampled,
        ColorTarget,
        StencilTarget,
        Storage,
        TransferSource,
        TransferDestination,
    };

    class Barriers
    {
    public:
        Barriers(LogicalDevice* pLogicalDevice, VkCommandBuffer commandBuffer);

        void assume(VkImage image, ImageUse use);
        void require(VkImage image, ImageUse use, VkImageAspectFlags aspect = VK_IMAGE_ASPECT_COLOR_BIT);
        void flush();

        void use(VkImage image, ImageUse use, VkImageAspectFlags aspect = VK_IMAGE_ASPECT_COLOR_BIT)
        {
            require(image, use, aspect);
            flush();
        }

    private:
        LogicalDevice*                        pLogicalDevice;
        VkCommandBuffer                       commandBuffer;
        std::unordered_map<VkImage, ImageUse> uses;
        std::vector<VkImageMemoryBarrier>     pending;
        VkPipelineStageFlags                  sourceStages      = 0;
        VkPipelineStageFlags                  destinationStages = 0;
    };

    void recordMipMaps(LogicalDevice* pLogicalDevice, VkCommandBuffer commandBuffer, Barriers& barriers, VkImage image, VkExtent3D extent, uint32_t mipLevels, VkFilter filter);

    void beginCommandBuffer(LogicalDevice* pLogicalDevice, VkCommandBuffer commandBuffer, VkCommandBufferUsageFlags flags);
} // namespace vkBasalt

#endif // BARRIERS_HPP_INCLUDED
