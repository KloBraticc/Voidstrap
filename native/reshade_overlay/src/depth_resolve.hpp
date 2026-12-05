#ifndef DEPTH_RESOLVE_HPP_INCLUDED
#define DEPTH_RESOLVE_HPP_INCLUDED

#include "vulkan_include.hpp"
#include "logical_device.hpp"

namespace vkBasalt
{
    // Copies the game's depth into a single sampled R32F image before the
    // effects run. Roblox renders its scene depth with MSAA, which shaders
    // cannot sample as a normal texture, and stores it upside down, so this is
    // where both get fixed for every effect.
    class DepthResolver
    {
    public:
        DepthResolver(LogicalDevice* pLogicalDevice, VkImageView depthView, VkExtent2D extent, bool multisampled);
        ~DepthResolver();

        void record(VkCommandBuffer commandBuffer);
        VkImageView resolvedView() const { return outputView; }
        VkImage resolvedImage() const { return outputImage; }
        VkImageView sourceView() const { return inputView; }

    private:
        LogicalDevice*        pLogicalDevice;
        VkImageView           inputView;
        VkExtent2D            extent;
        VkImage               outputImage   = VK_NULL_HANDLE;
        VkDeviceMemory        outputMemory  = VK_NULL_HANDLE;
        VkImageView           outputView    = VK_NULL_HANDLE;
        VkSampler             sampler       = VK_NULL_HANDLE;
        VkDescriptorSetLayout setLayout     = VK_NULL_HANDLE;
        VkDescriptorPool      pool          = VK_NULL_HANDLE;
        VkDescriptorSet       set           = VK_NULL_HANDLE;
        VkRenderPass          renderPass    = VK_NULL_HANDLE;
        VkFramebuffer         framebuffer   = VK_NULL_HANDLE;
        VkPipelineLayout      layout        = VK_NULL_HANDLE;
        VkPipeline            pipeline      = VK_NULL_HANDLE;
        VkShaderModule        vertexModule  = VK_NULL_HANDLE;
        VkShaderModule        fragmentModule = VK_NULL_HANDLE;
    };
}

#endif // DEPTH_RESOLVE_HPP_INCLUDED
