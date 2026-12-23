#include "picture_buffers.hpp"

#include "format.hpp"

namespace vkBasalt
{
    const PictureBuffer& PictureBuffers::pictureFor(std::optional<PictureBuffer>& picture)
    {
        if (picture)
            return *picture;

        ImageDescription image;
        image.format = pictureFormat.format;
        image.extent = {pictureFormat.width, pictureFormat.height, 1};
        image.usage  = VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                      | VK_IMAGE_USAGE_TRANSFER_DST_BIT;

        PictureBuffer created;
        created.image = objects.createImage(image);
        ImageViewDescription view;
        view.image       = created.image;
        view.format      = pictureFormat.format;
        created.view     = objects.createImageView(view);
        view.format      = pictureFormat.srgbFormat;
        created.srgbView = pictureFormat.srgbFormat != pictureFormat.format ? objects.createImageView(view) : created.view;
        picture          = created;
        return *picture;
    }

    const PictureBuffer& PictureBuffers::stencil()
    {
        if (stencilPicture)
            return *stencilPicture;

        ImageDescription image;
        image.format = getStencilFormat(objects.device());
        image.extent = {pictureFormat.width, pictureFormat.height, 1};
        image.usage  = VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT;

        PictureBuffer created;
        created.image = objects.createImage(image);
        ImageViewDescription view;
        view.image     = created.image;
        view.format    = image.format;
        view.aspect    = VK_IMAGE_ASPECT_DEPTH_BIT | VK_IMAGE_ASPECT_STENCIL_BIT;
        created.view   = objects.createImageView(view);
        stencilPicture = created;
        return *stencilPicture;
    }
} // namespace vkBasalt
