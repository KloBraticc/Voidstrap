#include "debug_dump.hpp"

#include <algorithm>
#include <cstdlib>
#include <fstream>
#include <sys/stat.h>
#include <unistd.h>

#include "logger.hpp"

namespace vkBasalt
{
    namespace
    {
        const std::string& dumpDirectory()
        {
            static const auto* const directory = [] {
                const char* value = std::getenv("VOIDSTRAP_RESHADE_DUMP_DIR");
                return new std::string(value != nullptr ? value : "");
            }();
            return *directory;
        }
    } // namespace

    bool dumpRequested()
    {
        struct stat status;
        return !dumpDirectory().empty() && stat((dumpDirectory() + "/request").c_str(), &status) == 0;
    }

    FrameDump::FrameDump(LogicalDevice* pLogicalDevice, VkFormat format, VkExtent2D extent)
        : objects(pLogicalDevice), format(format), extent(extent)
    {
        unlink((dumpDirectory() + "/request").c_str());
        const VkDeviceSize size = VkDeviceSize(extent.width) * extent.height * 8;
        input                   = objects.createHostBuffer(size, VK_BUFFER_USAGE_TRANSFER_DST_BIT);
        output                  = objects.createHostBuffer(size, VK_BUFFER_USAGE_TRANSFER_DST_BIT);
        depth                   = objects.createHostBuffer(size, VK_BUFFER_USAGE_TRANSFER_DST_BIT);
    }

    void FrameDump::copy(VkCommandBuffer commandBuffer, Barriers& barriers, VkImage image, const HostBuffer& target, ImageUse before)
    {
        barriers.assume(image, before);
        barriers.use(image, ImageUse::TransferSource);
        VkBufferImageCopy region = {};
        region.imageSubresource  = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
        region.imageExtent       = {extent.width, extent.height, 1};
        objects.device()->vkd.CmdCopyImageToBuffer(
            commandBuffer, image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, target.buffer, 1, &region);
        barriers.use(image, before);
    }

    void FrameDump::recordInput(VkCommandBuffer commandBuffer, VkImage window)
    {
        Barriers barriers(objects.device(), commandBuffer);
        copy(commandBuffer, barriers, window, input, ImageUse::Presented);
    }

    void FrameDump::recordOutput(VkCommandBuffer commandBuffer, VkImage window, VkImage depthImage)
    {
        Barriers barriers(objects.device(), commandBuffer);
        copy(commandBuffer, barriers, window, output, ImageUse::Presented);
        hasDepth = depthImage != VK_NULL_HANDLE;
        if (hasDepth)
            copy(commandBuffer, barriers, depthImage, depth, ImageUse::Sampled);

        VkMemoryBarrier toHost = {};
        toHost.sType           = VK_STRUCTURE_TYPE_MEMORY_BARRIER;
        toHost.srcAccessMask   = VK_ACCESS_TRANSFER_WRITE_BIT;
        toHost.dstAccessMask   = VK_ACCESS_HOST_READ_BIT;
        objects.device()->vkd.CmdPipelineBarrier(
            commandBuffer, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_HOST_BIT, 0, 1, &toHost, 0, nullptr, 0, nullptr);
    }

    void FrameDump::write() const
    {
        static int        counter = 0;
        const std::string number  = std::to_string(counter++);
        writePicture(dumpDirectory() + "/input-" + number + ".ppm", input);
        writePicture(dumpDirectory() + "/frame-" + number + ".ppm", output);
        if (hasDepth)
            writeDepth(dumpDirectory() + "/depth-" + number + ".pgm");
        else
            Logger::info("no active effect reads depth, so there is none to dump");
    }

    void FrameDump::writePicture(const std::string& path, const HostBuffer& pixels) const
    {
        const bool isBgr = format == VK_FORMAT_B8G8R8A8_UNORM;
        if (!isBgr && format != VK_FORMAT_R8G8B8A8_UNORM)
        {
            Logger::warn("frames in format " + std::to_string(format) + " cannot be dumped");
            return;
        }
        std::ofstream file(path, std::ios::binary);
        file << "P6\n" << extent.width << " " << extent.height << "\n255\n";
        std::string row(extent.width * 3, '\0');
        for (uint32_t y = 0; y < extent.height; y++)
        {
            const uint8_t* source = pixels.mapped + size_t(y) * extent.width * 4;
            for (uint32_t x = 0; x < extent.width; x++)
                for (uint32_t channel = 0; channel < 3; channel++)
                    row[x * 3 + channel] = static_cast<char>(source[x * 4 + (isBgr ? 2 - channel : channel)]);
            file.write(row.data(), static_cast<std::streamsize>(row.size()));
        }
        Logger::info("dumped the frame to " + path);
    }

    void FrameDump::writeDepth(const std::string& path) const
    {
        const auto*  values           = reinterpret_cast<const float*>(depth.mapped);
        const size_t count            = size_t(extent.width) * extent.height;
        const auto [lowest, highest]  = std::minmax_element(values, values + count);
        const float  range            = *highest - *lowest;
        std::ofstream file(path, std::ios::binary);
        file << "P5\n" << extent.width << " " << extent.height << "\n255\n";
        std::string pixels(count, '\0');
        for (size_t i = 0; i < count; i++)
            pixels[i] = static_cast<char>(static_cast<uint8_t>(range > 0.0f ? (values[i] - *lowest) / range * 255.0f : 0.0f));
        file.write(pixels.data(), static_cast<std::streamsize>(pixels.size()));
        Logger::info("dumped depth to " + path + " (min " + std::to_string(*lowest) + ", max " + std::to_string(*highest) + ")");
    }
} // namespace vkBasalt
