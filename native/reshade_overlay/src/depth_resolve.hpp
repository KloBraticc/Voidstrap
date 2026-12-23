#ifndef DEPTH_RESOLVE_HPP_INCLUDED
#define DEPTH_RESOLVE_HPP_INCLUDED

#include <vector>

#include "vulkan_include.hpp"
#include "device_objects.hpp"
#include "depth_tracker.hpp"

namespace vkBasalt
{
    // Copies the game's depth into a single sampled R32F image before the
    // effects run. Roblox renders its scene depth with MSAA, which shaders
    // cannot sample as a normal texture, and stores it upside down, so this is
    // where both get fixed for every effect.
    class DepthResolver
    {
    public:
        DepthResolver(LogicalDevice* pLogicalDevice, VkExtent2D extent, uint32_t slotCount);

        void record(VkCommandBuffer commandBuffer, uint32_t slot, const DepthSource& source);
        void recordEmpty(VkCommandBuffer commandBuffer);

        VkImage     image() const { return outputImage; }
        VkImageView view() const { return outputView; }

    private:
        DeviceObjects                objects;
        LogicalDevice*               pLogicalDevice;
        VkExtent2D                   extent;
        VkImage                      outputImage          = VK_NULL_HANDLE;
        VkImageView                  outputView           = VK_NULL_HANDLE;
        VkSampler                    sampler              = VK_NULL_HANDLE;
        VkRenderPass                 renderPass           = VK_NULL_HANDLE;
        VkFramebuffer                framebuffer          = VK_NULL_HANDLE;
        VkPipelineLayout             layout               = VK_NULL_HANDLE;
        VkPipeline                   singleSamplePipeline = VK_NULL_HANDLE;
        VkPipeline                   multisamplePipeline  = VK_NULL_HANDLE;
        std::vector<VkDescriptorSet> sets;

        VkPipeline pipelineFor(VkSampleCountFlagBits samples);
    };
} // namespace vkBasalt

#endif // DEPTH_RESOLVE_HPP_INCLUDED
