#ifndef PICTURE_BUFFERS_HPP_INCLUDED
#define PICTURE_BUFFERS_HPP_INCLUDED

#include <optional>

#include "device_objects.hpp"
#include "effects/effect.hpp"
#include "vulkan_include.hpp"

namespace vkBasalt
{
    struct PictureBuffer
    {
        VkImage     image    = VK_NULL_HANDLE;
        VkImageView view     = VK_NULL_HANDLE;
        VkImageView srgbView = VK_NULL_HANDLE;
    };

    class PictureBuffers
    {
    public:
        PictureBuffers(LogicalDevice* pLogicalDevice, const PictureFormat& format) : objects(pLogicalDevice), pictureFormat(format) {}

        const PictureFormat& format() const { return pictureFormat; }
        const PictureBuffer& first() { return pictureFor(firstPicture); }
        const PictureBuffer& second() { return pictureFor(secondPicture); }
        const PictureBuffer& stencil();

    private:
        DeviceObjects                objects;
        PictureFormat                pictureFormat;
        std::optional<PictureBuffer> firstPicture;
        std::optional<PictureBuffer> secondPicture;
        std::optional<PictureBuffer> stencilPicture;

        const PictureBuffer& pictureFor(std::optional<PictureBuffer>& picture);
    };
} // namespace vkBasalt

#endif // PICTURE_BUFFERS_HPP_INCLUDED
