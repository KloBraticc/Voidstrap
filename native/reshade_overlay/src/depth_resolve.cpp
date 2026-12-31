#include "depth_resolve.hpp"

#include <cstddef>
#include <cstdlib>

#include "barriers.hpp"
#include "format.hpp"
#include "graphics_pipeline.hpp"
#include "shader_sources.hpp"

namespace vkBasalt
{
    namespace
    {
        // VOIDSTRAP_RESHADE_DEPTH_FLIP=1 turns the depth over for games that store
        // it upside down, VOIDSTRAP_RESHADE_DEPTH_CONVERT=0 keeps the raw values,
        // and VOIDSTRAP_RESHADE_DEPTH_NEAR sets the game's near plane.
        struct Constants
        {
            VkBool32 flip      = VK_FALSE;
            VkBool32 convert   = VK_TRUE;
            float    nearPlane = 0.1f;
            float    farPlane  = 1000.0f;
            float    width     = 1.0f;
            float    height    = 1.0f;
        };

        Constants constantsFor(VkExtent2D extent)
        {
            Constants constants;
            constants.width  = static_cast<float>(extent.width);
            constants.height = static_cast<float>(extent.height);
            if (const char* flip = std::getenv("VOIDSTRAP_RESHADE_DEPTH_FLIP"); flip && flip[0] == '1')
                constants.flip = VK_TRUE;
            if (const char* convert = std::getenv("VOIDSTRAP_RESHADE_DEPTH_CONVERT"); convert && convert[0] == '0')
                constants.convert = VK_FALSE;
            if (const char* nearPlane = std::getenv("VOIDSTRAP_RESHADE_DEPTH_NEAR"))
            {
                const float value = std::strtof(nearPlane, nullptr);
                if (value > 0.0f)
                    constants.nearPlane = value;
            }
            return constants;
        }

        VkImageAspectFlags aspectOf(VkFormat format)
        {
            return VK_IMAGE_ASPECT_DEPTH_BIT | (isStencilFormat(format) ? VK_IMAGE_ASPECT_STENCIL_BIT : 0);
        }
    } // namespace

    DepthResolver::DepthResolver(LogicalDevice* pLogicalDevice, VkExtent2D extent, uint32_t slotCount)
        : objects(pLogicalDevice), pLogicalDevice(pLogicalDevice), extent(extent)
    {
        ImageDescription image;
        image.format = VK_FORMAT_R32_SFLOAT;
        image.extent = {extent.width, extent.height, 1};
        image.usage  = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                      | VK_IMAGE_USAGE_TRANSFER_DST_BIT;
        outputImage = objects.createImage(image);

        ImageViewDescription view;
        view.image  = outputImage;
        view.format = VK_FORMAT_R32_SFLOAT;
        outputView  = objects.createImageView(view);

        VkSamplerCreateInfo samplerInfo = {};
        samplerInfo.sType               = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
        samplerInfo.addressModeU        = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        samplerInfo.addressModeV        = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        samplerInfo.addressModeW        = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        samplerInfo.maxAnisotropy       = 1.0f;
        sampler                         = objects.createSampler(samplerInfo);

        VkDescriptorSetLayout setLayout =
            objects.createDescriptorSetLayout({{0, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1, VK_SHADER_STAGE_FRAGMENT_BIT, nullptr}});
        VkDescriptorPool pool = objects.createDescriptorPool(slotCount, {{VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, slotCount}});
        for (uint32_t i = 0; i < slotCount; i++)
            sets.push_back(objects.allocateDescriptorSet(pool, setLayout));

        renderPass  = objects.createRenderPass({{VK_FORMAT_R32_SFLOAT}, VK_ATTACHMENT_LOAD_OP_DONT_CARE});
        framebuffer = objects.createFramebuffer(renderPass, {outputView}, extent);
        layout      = objects.createPipelineLayout({setLayout});
    }

    VkPipeline DepthResolver::pipelineFor(VkSampleCountFlagBits samples)
    {
        VkPipeline& pipeline = samples == VK_SAMPLE_COUNT_1_BIT ? singleSamplePipeline : multisamplePipeline;
        if (pipeline != VK_NULL_HANDLE)
            return pipeline;

        const Constants                       constants = constantsFor(extent);
        std::vector<VkSpecializationMapEntry> entries   = {
            {0, offsetof(Constants, flip), sizeof(VkBool32)},
            {1, offsetof(Constants, convert), sizeof(VkBool32)},
            {2, offsetof(Constants, nearPlane), sizeof(float)},
            {3, offsetof(Constants, farPlane), sizeof(float)},
            {4, offsetof(Constants, width), sizeof(float)},
            {5, offsetof(Constants, height), sizeof(float)},
        };
        VkSpecializationInfo specialization = {static_cast<uint32_t>(entries.size()), entries.data(), sizeof(constants), &constants};

        DrawPipeline description;
        description.vertexModule   = objects.createShaderModule(full_screen_triangle_vert);
        description.fragmentModule = objects.createShaderModule(samples == VK_SAMPLE_COUNT_1_BIT ? std::span<const uint32_t>(depth_resolve_ss_frag)
                                                                                                : std::span<const uint32_t>(depth_resolve_ms_frag));
        description.specialization = &specialization;
        description.extent         = extent;
        description.renderPass     = renderPass;
        description.layout         = layout;
        pipeline                   = createDrawPipeline(objects, description);
        return pipeline;
    }

    void DepthResolver::record(VkCommandBuffer commandBuffer, uint32_t slot, const DepthSource& source)
    {
        VkPipeline pipeline = pipelineFor(source.samples);
        writeImageDescriptor(pLogicalDevice, sets[slot], 0, source.view, sampler);

        VkImageMemoryBarrier depthBarrier        = {};
        depthBarrier.sType                       = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
        depthBarrier.srcAccessMask               = VK_ACCESS_MEMORY_WRITE_BIT;
        depthBarrier.dstAccessMask               = VK_ACCESS_SHADER_READ_BIT;
        depthBarrier.oldLayout                   = source.layout;
        depthBarrier.newLayout                   = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
        depthBarrier.srcQueueFamilyIndex         = VK_QUEUE_FAMILY_IGNORED;
        depthBarrier.dstQueueFamilyIndex         = VK_QUEUE_FAMILY_IGNORED;
        depthBarrier.image                       = source.image;
        depthBarrier.subresourceRange.aspectMask = aspectOf(source.format);
        depthBarrier.subresourceRange.levelCount = VK_REMAINING_MIP_LEVELS;
        depthBarrier.subresourceRange.layerCount = 1;
        pLogicalDevice->vkd.CmdPipelineBarrier(commandBuffer,
                                               VK_PIPELINE_STAGE_ALL_COMMANDS_BIT,
                                               VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                                               0,
                                               0,
                                               nullptr,
                                               0,
                                               nullptr,
                                               1,
                                               &depthBarrier);

        Barriers barriers(pLogicalDevice, commandBuffer);
        barriers.assume(outputImage, ImageUse::Discarded);
        barriers.use(outputImage, ImageUse::ColorTarget);

        VkRenderPassBeginInfo begin = {};
        begin.sType                 = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
        begin.renderPass            = renderPass;
        begin.framebuffer           = framebuffer;
        begin.renderArea.extent     = extent;
        pLogicalDevice->vkd.CmdBeginRenderPass(commandBuffer, &begin, VK_SUBPASS_CONTENTS_INLINE);
        pLogicalDevice->vkd.CmdBindPipeline(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline);
        pLogicalDevice->vkd.CmdBindDescriptorSets(
            commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, layout, 0, 1, &sets[slot], 0, nullptr);
        pLogicalDevice->vkd.CmdDraw(commandBuffer, 3, 1, 0, 0);
        pLogicalDevice->vkd.CmdEndRenderPass(commandBuffer);

        barriers.use(outputImage, ImageUse::Sampled);

        depthBarrier.srcAccessMask = 0;
        depthBarrier.dstAccessMask = VK_ACCESS_MEMORY_READ_BIT | VK_ACCESS_MEMORY_WRITE_BIT;
        depthBarrier.oldLayout     = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
        depthBarrier.newLayout     = source.layout;
        pLogicalDevice->vkd.CmdPipelineBarrier(commandBuffer,
                                               VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                                               VK_PIPELINE_STAGE_ALL_COMMANDS_BIT,
                                               0,
                                               0,
                                               nullptr,
                                               0,
                                               nullptr,
                                               1,
                                               &depthBarrier);
    }

    void DepthResolver::recordEmpty(VkCommandBuffer commandBuffer)
    {
        Barriers barriers(pLogicalDevice, commandBuffer);
        barriers.assume(outputImage, ImageUse::Discarded);
        barriers.use(outputImage, ImageUse::TransferDestination);

        const VkClearColorValue       farAway = {};
        const VkImageSubresourceRange range   = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
        pLogicalDevice->vkd.CmdClearColorImage(commandBuffer, outputImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &farAway, 1, &range);
        barriers.use(outputImage, ImageUse::Sampled);
    }
} // namespace vkBasalt
