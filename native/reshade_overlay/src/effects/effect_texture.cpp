#include "effect_texture.hpp"

#include <algorithm>
#include <bit>
#include <cstring>
#include <stdexcept>

#include "format.hpp"
#include "logger.hpp"

namespace vkBasalt
{
    namespace
    {
        VkImageType imageTypeOf(reshadefx::texture_type type)
        {
            switch (type)
            {
                case reshadefx::texture_type::texture_1d: return VK_IMAGE_TYPE_1D;
                case reshadefx::texture_type::texture_3d: return VK_IMAGE_TYPE_3D;
                default: return VK_IMAGE_TYPE_2D;
            }
        }

        VkImageViewType viewTypeOf(reshadefx::texture_type type)
        {
            switch (type)
            {
                case reshadefx::texture_type::texture_1d: return VK_IMAGE_VIEW_TYPE_1D;
                case reshadefx::texture_type::texture_3d: return VK_IMAGE_VIEW_TYPE_3D;
                default: return VK_IMAGE_VIEW_TYPE_2D;
            }
        }

        uint32_t largestSideOf(const VkPhysicalDeviceLimits& limits, reshadefx::texture_type type)
        {
            switch (type)
            {
                case reshadefx::texture_type::texture_1d: return limits.maxImageDimension1D;
                case reshadefx::texture_type::texture_3d: return limits.maxImageDimension3D;
                default: return limits.maxImageDimension2D;
            }
        }
    } // namespace

    VkFormat convertReshadeFormat(reshadefx::texture_format format)
    {
        switch (format)
        {
            case reshadefx::texture_format::r8: return VK_FORMAT_R8_UNORM;
            case reshadefx::texture_format::r16: return VK_FORMAT_R16_UNORM;
            case reshadefx::texture_format::r16f: return VK_FORMAT_R16_SFLOAT;
            case reshadefx::texture_format::r32f: return VK_FORMAT_R32_SFLOAT;
            case reshadefx::texture_format::r32u: return VK_FORMAT_R32_UINT;
            case reshadefx::texture_format::r32i: return VK_FORMAT_R32_SINT;
            case reshadefx::texture_format::rg8: return VK_FORMAT_R8G8_UNORM;
            case reshadefx::texture_format::rg16: return VK_FORMAT_R16G16_UNORM;
            case reshadefx::texture_format::rg16f: return VK_FORMAT_R16G16_SFLOAT;
            case reshadefx::texture_format::rg32f: return VK_FORMAT_R32G32_SFLOAT;
            case reshadefx::texture_format::rgba16: return VK_FORMAT_R16G16B16A16_UNORM;
            case reshadefx::texture_format::rgba16f: return VK_FORMAT_R16G16B16A16_SFLOAT;
            case reshadefx::texture_format::rgba32f: return VK_FORMAT_R32G32B32A32_SFLOAT;
            case reshadefx::texture_format::rgba32u: return VK_FORMAT_R32G32B32A32_UINT;
            case reshadefx::texture_format::rgba32i: return VK_FORMAT_R32G32B32A32_SINT;
            case reshadefx::texture_format::rgb10a2: return VK_FORMAT_A2B10G10R10_UNORM_PACK32;
            case reshadefx::texture_format::rg11b10f: return VK_FORMAT_B10G11R11_UFLOAT_PACK32;
            default: return VK_FORMAT_R8G8B8A8_UNORM;
        }
    }

    EffectTexture::EffectTexture(LogicalDevice*              pLogicalDevice,
                                 const TextureDescription&   description,
                                 bool                        storage,
                                 const std::vector<uint8_t>& pixels)
        : objects(pLogicalDevice), imageFormat(convertReshadeFormat(description.format)), viewType(viewTypeOf(description.type)), storage(storage)
    {
        const uint32_t longestSide = std::max({description.size.width, description.size.height, description.size.depth, 1u});
        if (longestSide > largestSideOf(pLogicalDevice->properties.limits, description.type))
            throw std::runtime_error("the texture " + description.name + " is larger than this graphics card supports");
        if (storage && !pLogicalDevice->supportsFormat(imageFormat, VK_FORMAT_FEATURE_STORAGE_IMAGE_BIT))
            throw std::runtime_error("this graphics card cannot write to the format of the texture " + description.name);

        imageExtent = {std::max(description.size.width, 1u), std::max(description.size.height, 1u), std::max(description.size.depth, 1u)};
        levelCount  = std::clamp(description.levels, 1u, static_cast<uint32_t>(std::bit_width(longestSide)));
        mipFilter   = pLogicalDevice->supportsFormat(imageFormat, VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT) ? VK_FILTER_LINEAR
                                                                                                                      : VK_FILTER_NEAREST;
        if (!pLogicalDevice->supportsFormat(imageFormat, VK_FORMAT_FEATURE_BLIT_SRC_BIT | VK_FORMAT_FEATURE_BLIT_DST_BIT))
            levelCount = 1;

        ImageDescription image;
        image.type      = imageTypeOf(description.type);
        image.format    = imageFormat;
        image.extent    = imageExtent;
        image.mipLevels = levelCount;
        image.usage     = VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT;
        if (image.type == VK_IMAGE_TYPE_2D && pLogicalDevice->supportsFormat(imageFormat, VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT))
            image.usage |= VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
        if (storage)
            image.usage |= VK_IMAGE_USAGE_STORAGE_BIT;
        handle = objects.createImage(image);

        const size_t size = static_cast<size_t>(imageExtent.width) * imageExtent.height * imageExtent.depth * texelSize(description.format);
        if (pixels.size() < size)
            return;
        uploadObjects           = std::make_unique<DeviceObjects>(pLogicalDevice);
        const HostBuffer buffer = uploadObjects->createHostBuffer(size, VK_BUFFER_USAGE_TRANSFER_SRC_BIT);
        std::memcpy(buffer.mapped, pixels.data(), size);
        upload = buffer.buffer;
    }

    VkImageView EffectTexture::view(VkFormat format, uint32_t firstLevel, uint32_t count, VkImageUsageFlags usage)
    {
        VkImageView& known = views[{format, firstLevel * 32 + count}];
        if (known != VK_NULL_HANDLE)
            return known;

        ImageViewDescription description;
        description.image      = handle;
        description.format     = format;
        description.type       = viewType;
        description.firstLevel = firstLevel;
        description.levelCount = count;
        description.usage      = usage;
        known                  = objects.createImageView(description);
        return known;
    }

    VkImageView EffectTexture::sampledView(bool srgb)
    {
        const VkFormat format = srgb ? convertToSRGB(imageFormat) : imageFormat;
        return view(format, 0, levelCount, format != imageFormat ? VK_IMAGE_USAGE_SAMPLED_BIT : 0);
    }

    VkImageView EffectTexture::targetView(bool srgb)
    {
        const VkFormat format = srgb ? convertToSRGB(imageFormat) : imageFormat;
        return view(format, 0, 1, format != imageFormat ? VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT : 0);
    }

    VkImageView EffectTexture::storageView(uint32_t level)
    {
        return view(imageFormat, std::min(level, levelCount - 1), 1, 0);
    }

    void EffectTexture::releaseUpload()
    {
        uploadObjects.reset();
        upload = VK_NULL_HANDLE;
    }

    void EffectTexture::recordPreparation(VkCommandBuffer commandBuffer, Barriers& barriers) const
    {
        const auto& vkd = objects.device()->vkd;
        barriers.assume(handle, ImageUse::Discarded);
        barriers.use(handle, ImageUse::TransferDestination);
        if (upload == VK_NULL_HANDLE)
        {
            const VkClearColorValue       black = {};
            const VkImageSubresourceRange range = {VK_IMAGE_ASPECT_COLOR_BIT, 0, VK_REMAINING_MIP_LEVELS, 0, VK_REMAINING_ARRAY_LAYERS};
            vkd.CmdClearColorImage(commandBuffer, handle, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &black, 1, &range);
        }
        else
        {
            VkBufferImageCopy copy           = {};
            copy.imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
            copy.imageSubresource.layerCount = 1;
            copy.imageExtent                 = imageExtent;
            vkd.CmdCopyBufferToImage(commandBuffer, upload, handle, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy);
            recordMipMaps(commandBuffer, barriers);
        }
        barriers.require(handle, ImageUse::Sampled);
    }

    void EffectTexture::recordMipMaps(VkCommandBuffer commandBuffer, Barriers& barriers) const
    {
        vkBasalt::recordMipMaps(objects.device(), commandBuffer, barriers, handle, imageExtent, levelCount, mipFilter);
    }

    std::shared_ptr<EffectTexture> TexturePool::find(const TextureDescription& description) const
    {
        const auto known   = textures.find(description);
        auto       texture = known != textures.end() ? known->second.lock() : nullptr;
        return texture && (texture->allowsStorage() || storageUsers.count(description) == 0) ? texture : nullptr;
    }

    std::shared_ptr<EffectTexture> TexturePool::acquire(const TextureDescription& description, std::string& warnings)
    {
        if (auto known = find(description))
            return known;

        std::vector<uint8_t> pixels;
        if (!description.file.empty())
        {
            try
            {
                pixels = loadTexturePixels(description.file, description.format, description.size);
            }
            catch (const std::exception& e)
            {
                warnings += "The texture " + description.file + " could not be loaded: " + e.what() + "\n";
            }
        }
        return acquire(description, pixels);
    }

    std::shared_ptr<EffectTexture> TexturePool::acquire(const TextureDescription& description, const std::vector<uint8_t>& pixels)
    {
        if (auto known = find(description))
            return known;

        std::erase_if(textures, [](const auto& entry) { return entry.second.expired(); });
        auto texture          = std::make_shared<EffectTexture>(pLogicalDevice, description, storageUsers.count(description) != 0, pixels);
        textures[description] = texture;
        return texture;
    }

    bool TexturePool::isCurrent(const TextureDescription& description, const EffectTexture* texture) const
    {
        return find(description).get() == texture;
    }
} // namespace vkBasalt
