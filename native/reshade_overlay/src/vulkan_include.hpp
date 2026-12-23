#ifndef VULKAN_INCLUDE_HPP_INCLUDED
#define VULKAN_INCLUDE_HPP_INCLUDED

#define VK_NO_PROTOTYPES

#pragma GCC system_header
#include "vulkan/vulkan.h"
#include "vulkan/vk_layer.h"

#include <stdexcept>
#include <string>

#include "logger.hpp"

namespace vkBasalt
{
    class VulkanError : public std::runtime_error
    {
    public:
        VulkanError(const std::string& action, VkResult result)
            : std::runtime_error(action + " failed with VkResult " + std::to_string(result)), result(result)
        {
        }

        const VkResult result;
    };

    inline void checkVulkan(VkResult result, const char* action)
    {
        if (result < VK_SUCCESS)
            throw VulkanError(action, result);
    }

    template<typename DispatchableType, typename SuperDispatchableType>
    inline void initializeDispatchTable(DispatchableType dispatchableObject, SuperDispatchableType source)
    {
        *reinterpret_cast<void**>(dispatchableObject) = *reinterpret_cast<void**>(source);
    }
} // namespace vkBasalt

#endif // VULKAN_INCLUDE_HPP_INCLUDED
