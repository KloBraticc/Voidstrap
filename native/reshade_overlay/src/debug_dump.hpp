#ifndef DEBUG_DUMP_HPP_INCLUDED
#define DEBUG_DUMP_HPP_INCLUDED

#include "vulkan_include.hpp"
#include "logical_device.hpp"

namespace vkBasalt
{
    // Debugging aid: when VOIDSTRAP_RESHADE_DUMP_DIR is set and a file named
    // "request" appears in it, the next presented frame and the depth buffer
    // the effects read are written there as PPM/PGM images.
    bool dumpRequested();
    void dumpFrame(LogicalDevice* pLogicalDevice, VkImage colorImage, VkFormat colorFormat, VkExtent2D extent,
                   VkImage depthImage, VkFormat depthFormat, VkExtent2D depthExtent, VkImage inputImage = VK_NULL_HANDLE);
}

#endif // DEBUG_DUMP_HPP_INCLUDED
