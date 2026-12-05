#include "debug_dump.hpp"
#include "buffer.hpp"
#include "command_buffer.hpp"
#include "logger.hpp"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <string>
#include <sys/stat.h>
#include <unistd.h>
#include <vector>

namespace vkBasalt
{
    static std::string dumpDirectory()
    {
        const char* dir = std::getenv("VOIDSTRAP_RESHADE_DUMP_DIR");
        return dir ? std::string(dir) : std::string();
    }

    bool dumpRequested()
    {
        static const std::string dir = dumpDirectory();
        if (dir.empty())
            return false;
        struct stat st;
        return stat((dir + "/request").c_str(), &st) == 0;
    }

    static bool copyToHost(LogicalDevice* pLogicalDevice, VkImage image, VkImageAspectFlags aspect, VkImageLayout layout,
                           VkExtent2D extent, uint32_t texelSize, std::vector<uint8_t>& out)
    {
        VkDeviceSize size = VkDeviceSize(extent.width) * extent.height * texelSize;
        VkBuffer buffer;
        VkDeviceMemory memory;
        createBuffer(pLogicalDevice, size, VK_BUFFER_USAGE_TRANSFER_DST_BIT,
                     VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT, buffer, memory);

        VkCommandBuffer cmd = allocateCommandBuffer(pLogicalDevice, 1)[0];

        VkCommandBufferBeginInfo begin = {};
        begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        pLogicalDevice->vkd.BeginCommandBuffer(cmd, &begin);

        VkImageMemoryBarrier barrier = {};
        barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
        barrier.srcAccessMask = VK_ACCESS_MEMORY_WRITE_BIT;
        barrier.dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
        barrier.oldLayout = layout;
        barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
        barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.image = image;
        barrier.subresourceRange = {aspect, 0, 1, 0, 1};
        pLogicalDevice->vkd.CmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, nullptr, 0,
                                               nullptr, 1, &barrier);

        VkBufferImageCopy region = {};
        region.imageSubresource = {aspect & VK_IMAGE_ASPECT_DEPTH_BIT ? VkImageAspectFlags(VK_IMAGE_ASPECT_DEPTH_BIT) : aspect, 0, 0, 1};
        region.imageExtent = {extent.width, extent.height, 1};
        pLogicalDevice->vkd.CmdCopyImageToBuffer(cmd, image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, buffer, 1, &region);

        barrier.srcAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
        barrier.dstAccessMask = VK_ACCESS_MEMORY_READ_BIT | VK_ACCESS_MEMORY_WRITE_BIT;
        barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
        barrier.newLayout = layout;
        pLogicalDevice->vkd.CmdPipelineBarrier(cmd, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, 0, nullptr, 0,
                                               nullptr, 1, &barrier);
        pLogicalDevice->vkd.EndCommandBuffer(cmd);

        VkSubmitInfo submit = {};
        submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
        submit.commandBufferCount = 1;
        submit.pCommandBuffers = &cmd;
        bool ok = pLogicalDevice->vkd.QueueSubmit(pLogicalDevice->queue, 1, &submit, VK_NULL_HANDLE) == VK_SUCCESS;
        pLogicalDevice->vkd.QueueWaitIdle(pLogicalDevice->queue);

        if (ok)
        {
            void* data = nullptr;
            pLogicalDevice->vkd.MapMemory(pLogicalDevice->device, memory, 0, size, 0, &data);
            out.assign(static_cast<uint8_t*>(data), static_cast<uint8_t*>(data) + size);
            pLogicalDevice->vkd.UnmapMemory(pLogicalDevice->device, memory);
        }
        pLogicalDevice->vkd.FreeCommandBuffers(pLogicalDevice->device, pLogicalDevice->commandPool, 1, &cmd);
        pLogicalDevice->vkd.DestroyBuffer(pLogicalDevice->device, buffer, nullptr);
        pLogicalDevice->vkd.FreeMemory(pLogicalDevice->device, memory, nullptr);
        return ok;
    }

    void dumpFrame(LogicalDevice* pLogicalDevice, VkImage colorImage, VkFormat colorFormat, VkExtent2D extent,
                   VkImage depthImage, VkFormat depthFormat, VkExtent2D depthExtent, VkImage inputImage)
    {
        static int counter = 0;
        const std::string dir = dumpDirectory();
        unlink((dir + "/request").c_str());
        pLogicalDevice->vkd.QueueWaitIdle(pLogicalDevice->queue);
        int n = counter++;

        std::vector<uint8_t> pixels;
        if (copyToHost(pLogicalDevice, colorImage, VK_IMAGE_ASPECT_COLOR_BIT, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, extent, 4, pixels))
        {
            bool bgr = colorFormat == VK_FORMAT_B8G8R8A8_UNORM || colorFormat == VK_FORMAT_B8G8R8A8_SRGB;
            std::string path = dir + "/frame-" + std::to_string(n) + ".ppm";
            if (FILE* f = fopen(path.c_str(), "wb"))
            {
                fprintf(f, "P6\n%u %u\n255\n", extent.width, extent.height);
                for (size_t i = 0; i + 3 < pixels.size(); i += 4)
                {
                    uint8_t rgb[3] = {pixels[i + (bgr ? 2 : 0)], pixels[i + 1], pixels[i + (bgr ? 0 : 2)]};
                    fwrite(rgb, 1, 3, f);
                }
                fclose(f);
            }
            Logger::info("dumped frame to " + path + " (format " + std::to_string(colorFormat) + ")");
        }

        // The frame as the game drew it, before any effect ran
        std::vector<uint8_t> input;
        if (inputImage != VK_NULL_HANDLE
            && copyToHost(pLogicalDevice, inputImage, VK_IMAGE_ASPECT_COLOR_BIT, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, extent, 4, input))
        {
            bool bgr = colorFormat == VK_FORMAT_B8G8R8A8_UNORM || colorFormat == VK_FORMAT_B8G8R8A8_SRGB;
            std::string path = dir + "/input-" + std::to_string(n) + ".ppm";
            if (FILE* f = fopen(path.c_str(), "wb"))
            {
                fprintf(f, "P6\n%u %u\n255\n", extent.width, extent.height);
                for (size_t i = 0; i + 3 < input.size(); i += 4)
                {
                    uint8_t rgb[3] = {input[i + (bgr ? 2 : 0)], input[i + 1], input[i + (bgr ? 0 : 2)]};
                    fwrite(rgb, 1, 3, f);
                }
                fclose(f);
            }
        }

        if (depthImage == VK_NULL_HANDLE)
        {
            Logger::info("no depth buffer to dump");
            return;
        }
        uint32_t texel = depthFormat == VK_FORMAT_D16_UNORM || depthFormat == VK_FORMAT_D16_UNORM_S8_UINT ? 2 : 4;
        bool copied = depthFormat == VK_FORMAT_R32_SFLOAT;  // Output of the depth copy pass, what effects read
        std::vector<uint8_t> raw;
        if (!copyToHost(pLogicalDevice, depthImage, copied ? VK_IMAGE_ASPECT_COLOR_BIT : VK_IMAGE_ASPECT_DEPTH_BIT,
                        copied ? VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL : VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL, depthExtent, texel, raw))
            return;
        size_t count = size_t(depthExtent.width) * depthExtent.height;
        std::vector<float> depth(count);
        for (size_t i = 0; i < count; i++)
        {
            if (texel == 2)
                depth[i] = reinterpret_cast<const uint16_t*>(raw.data())[i] / 65535.0f;
            else if (copied || depthFormat == VK_FORMAT_D32_SFLOAT || depthFormat == VK_FORMAT_D32_SFLOAT_S8_UINT)
                depth[i] = reinterpret_cast<const float*>(raw.data())[i];
            else
                depth[i] = (reinterpret_cast<const uint32_t*>(raw.data())[i] & 0xFFFFFF) / 16777215.0f;
        }
        float lo = std::numeric_limits<float>::max(), hi = std::numeric_limits<float>::lowest();
        for (float d : depth)
        {
            lo = std::min(lo, d);
            hi = std::max(hi, d);
        }
        std::string path = dir + "/depth-" + std::to_string(n) + ".pgm";
        if (FILE* f = fopen(path.c_str(), "wb"))
        {
            fprintf(f, "P5\n%u %u\n255\n", depthExtent.width, depthExtent.height);
            for (float d : depth)
            {
                uint8_t v = static_cast<uint8_t>(hi > lo ? (d - lo) / (hi - lo) * 255.0f : 0.0f);
                fwrite(&v, 1, 1, f);
            }
            fclose(f);
        }
        Logger::info("dumped depth to " + path + " (format " + std::to_string(depthFormat) + ", min " + std::to_string(lo) + ", max "
                     + std::to_string(hi) + ")");
    }
}
