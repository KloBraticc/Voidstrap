#include "barriers.hpp"

#include <algorithm>

namespace vkBasalt
{
    namespace
    {
        struct Scope
        {
            VkImageLayout        layout;
            VkPipelineStageFlags stages;
            VkAccessFlags        reads;
            VkAccessFlags        writes;
        };

        constexpr VkPipelineStageFlags shaderStages =
            VK_PIPELINE_STAGE_VERTEX_SHADER_BIT | VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT | VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT;
        constexpr VkPipelineStageFlags depthStages =
            VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT | VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;

        Scope scopeOf(ImageUse use)
        {
            switch (use)
            {
                case ImageUse::Discarded:
                    return {VK_IMAGE_LAYOUT_UNDEFINED, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, VK_ACCESS_MEMORY_WRITE_BIT};
                case ImageUse::Presented: return {VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, 0};
                case ImageUse::Sampled:
                    return {VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, shaderStages, VK_ACCESS_SHADER_READ_BIT, 0};
                case ImageUse::ColorTarget:
                    return {VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                            VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
                            VK_ACCESS_COLOR_ATTACHMENT_READ_BIT,
                            VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT};
                case ImageUse::StencilTarget:
                    return {VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL,
                            depthStages,
                            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_READ_BIT,
                            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT};
                case ImageUse::Storage:
                    return {VK_IMAGE_LAYOUT_GENERAL,
                            VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
                            VK_ACCESS_SHADER_READ_BIT,
                            VK_ACCESS_SHADER_WRITE_BIT};
                case ImageUse::TransferSource:
                    return {VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_ACCESS_TRANSFER_READ_BIT, 0};
                case ImageUse::TransferDestination:
                    return {VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, VK_ACCESS_TRANSFER_WRITE_BIT};
            }
            return {VK_IMAGE_LAYOUT_GENERAL, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_ACCESS_MEMORY_READ_BIT, VK_ACCESS_MEMORY_WRITE_BIT};
        }

        VkImageMemoryBarrier imageBarrier(VkImage image, const Scope& before, const Scope& after, VkImageAspectFlags aspect)
        {
            VkImageMemoryBarrier barrier        = {};
            barrier.sType                       = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
            barrier.srcAccessMask               = before.writes;
            barrier.dstAccessMask               = after.reads | after.writes;
            barrier.oldLayout                   = before.layout;
            barrier.newLayout                   = after.layout;
            barrier.srcQueueFamilyIndex         = VK_QUEUE_FAMILY_IGNORED;
            barrier.dstQueueFamilyIndex         = VK_QUEUE_FAMILY_IGNORED;
            barrier.image                       = image;
            barrier.subresourceRange.aspectMask = aspect;
            barrier.subresourceRange.levelCount = VK_REMAINING_MIP_LEVELS;
            barrier.subresourceRange.layerCount = VK_REMAINING_ARRAY_LAYERS;
            return barrier;
        }
    } // namespace

    Barriers::Barriers(LogicalDevice* pLogicalDevice, VkCommandBuffer commandBuffer)
        : pLogicalDevice(pLogicalDevice), commandBuffer(commandBuffer)
    {
    }

    void Barriers::assume(VkImage image, ImageUse use)
    {
        uses[image] = use;
    }

    void Barriers::require(VkImage image, ImageUse use, VkImageAspectFlags aspect)
    {
        ImageUse&   current = uses.try_emplace(image, ImageUse::Sampled).first->second;
        const Scope before  = scopeOf(current);
        const Scope after   = scopeOf(use);
        if (current == use && before.writes == 0)
            return;

        const auto queued = std::find_if(pending.begin(), pending.end(), [image](const VkImageMemoryBarrier& b) { return b.image == image; });
        if (queued != pending.end())
            flush();

        pending.push_back(imageBarrier(image, before, after, aspect));
        sourceStages |= before.stages;
        destinationStages |= after.stages;
        current = use;
    }

    void Barriers::flush()
    {
        if (pending.empty())
            return;
        pLogicalDevice->vkd.CmdPipelineBarrier(commandBuffer,
                                               sourceStages,
                                               destinationStages,
                                               0,
                                               0,
                                               nullptr,
                                               0,
                                               nullptr,
                                               static_cast<uint32_t>(pending.size()),
                                               pending.data());
        pending.clear();
        sourceStages      = 0;
        destinationStages = 0;
    }

    void recordMipMaps(LogicalDevice*  pLogicalDevice,
                       VkCommandBuffer commandBuffer,
                       Barriers&       barriers,
                       VkImage         image,
                       VkExtent3D      extent,
                       uint32_t        mipLevels,
                       VkFilter        filter)
    {
        if (mipLevels < 2)
            return;

        barriers.use(image, ImageUse::TransferSource);
        const auto transition = [&](uint32_t level, ImageUse before, ImageUse after) {
            const Scope          source           = scopeOf(before);
            const Scope          destination      = scopeOf(after);
            VkImageMemoryBarrier barrier          = imageBarrier(image, source, destination, VK_IMAGE_ASPECT_COLOR_BIT);
            barrier.subresourceRange.baseMipLevel = level;
            barrier.subresourceRange.levelCount   = 1;
            pLogicalDevice->vkd.CmdPipelineBarrier(
                commandBuffer, source.stages, destination.stages, 0, 0, nullptr, 0, nullptr, 1, &barrier);
        };

        VkOffset3D size = {static_cast<int32_t>(extent.width), static_cast<int32_t>(extent.height), static_cast<int32_t>(extent.depth)};
        for (uint32_t level = 1; level < mipLevels; level++)
        {
            const VkOffset3D half = {std::max(size.x / 2, 1), std::max(size.y / 2, 1), std::max(size.z / 2, 1)};

            VkImageBlit blit    = {};
            blit.srcSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, level - 1, 0, 1};
            blit.srcOffsets[1]  = size;
            blit.dstSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, level, 0, 1};
            blit.dstOffsets[1]  = half;

            transition(level, ImageUse::TransferSource, ImageUse::TransferDestination);
            pLogicalDevice->vkd.CmdBlitImage(commandBuffer,
                                             image,
                                             VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                                             image,
                                             VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                                             1,
                                             &blit,
                                             filter);
            transition(level, ImageUse::TransferDestination, ImageUse::TransferSource);
            size = half;
        }
    }

    void beginCommandBuffer(LogicalDevice* pLogicalDevice, VkCommandBuffer commandBuffer, VkCommandBufferUsageFlags flags)
    {
        VkCommandBufferBeginInfo info = {};
        info.sType                    = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        info.flags                    = flags;
        checkVulkan(pLogicalDevice->vkd.BeginCommandBuffer(commandBuffer, &info), "Beginning a command buffer");
    }
} // namespace vkBasalt
