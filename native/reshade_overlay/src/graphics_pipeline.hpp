#ifndef GRAPHICS_PIPELINE_HPP_INCLUDED
#define GRAPHICS_PIPELINE_HPP_INCLUDED

#include <string>
#include <vector>

#include "vulkan_include.hpp"
#include "device_objects.hpp"

namespace vkBasalt
{
    struct DrawPipeline
    {
        VkShaderModule              vertexModule   = VK_NULL_HANDLE;
        VkShaderModule              fragmentModule = VK_NULL_HANDLE;
        std::string                 vertexEntry    = "main";
        std::string                 fragmentEntry  = "main";
        const VkSpecializationInfo* specialization = nullptr;
        VkPrimitiveTopology         topology       = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        VkExtent2D                  extent         = {0, 0};
        VkRenderPass                renderPass     = VK_NULL_HANDLE;
        VkPipelineLayout            layout         = VK_NULL_HANDLE;

        std::vector<VkPipelineColorBlendAttachmentState> blending;
        VkPipelineDepthStencilStateCreateInfo            stencil = {};
    };

    VkPipelineColorBlendAttachmentState overwriteColors();
    VkPipeline                          createDrawPipeline(DeviceObjects& objects, const DrawPipeline& description);
} // namespace vkBasalt

#endif // GRAPHICS_PIPELINE_HPP_INCLUDED
