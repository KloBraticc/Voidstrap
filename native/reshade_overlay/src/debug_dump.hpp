#ifndef DEBUG_DUMP_HPP_INCLUDED
#define DEBUG_DUMP_HPP_INCLUDED

#include "barriers.hpp"
#include "device_objects.hpp"
#include "vulkan_include.hpp"

namespace vkBasalt
{
    // Debugging aid: when VOIDSTRAP_RESHADE_DUMP_DIR is set and a file named
    // "request" appears in it, the next presented frame and the depth buffer
    // the effects read are written there as PPM/PGM images.
    bool dumpRequested();

    class FrameDump
    {
    public:
        FrameDump(LogicalDevice* pLogicalDevice, VkFormat format, VkExtent2D extent);

        void recordInput(VkCommandBuffer commandBuffer, VkImage window);
        void recordOutput(VkCommandBuffer commandBuffer, VkImage window, VkImage depth);
        void write() const;

    private:
        DeviceObjects objects;
        VkFormat      format;
        VkExtent2D    extent;
        HostBuffer    input;
        HostBuffer    output;
        HostBuffer    depth;
        bool          hasDepth = false;

        void copy(VkCommandBuffer commandBuffer, Barriers& barriers, VkImage image, const HostBuffer& target, ImageUse before);
        void writePicture(const std::string& path, const HostBuffer& pixels) const;
        void writeDepth(const std::string& path) const;
    };
} // namespace vkBasalt

#endif // DEBUG_DUMP_HPP_INCLUDED
