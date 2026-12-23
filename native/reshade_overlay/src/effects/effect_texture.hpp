#ifndef EFFECT_TEXTURE_HPP_INCLUDED
#define EFFECT_TEXTURE_HPP_INCLUDED

#include <cstdint>
#include <map>
#include <memory>
#include <set>
#include <string>
#include <vector>

#include "barriers.hpp"
#include "device_objects.hpp"
#include "effect_module.hpp"
#include "texture_file.hpp"
#include "vulkan_include.hpp"

namespace vkBasalt
{
    struct TextureDescription
    {
        std::string                name;
        std::string                file;
        reshadefx::texture_type    type      = reshadefx::texture_type::texture_2d;
        reshadefx::texture_format  format    = reshadefx::texture_format::rgba8;
        TextureSize                size;
        uint32_t                   levels    = 1;
        uint32_t                   duplicate = 0;

        auto operator<=>(const TextureDescription&) const = default;
    };

    class EffectTexture
    {
    public:
        EffectTexture(LogicalDevice* pLogicalDevice, const TextureDescription& description, bool storage, const std::vector<uint8_t>& pixels);

        VkImage    image() const { return handle; }
        VkFormat   format() const { return imageFormat; }
        VkExtent3D extent() const { return imageExtent; }
        uint32_t   levels() const { return levelCount; }
        bool       allowsStorage() const { return storage; }

        VkImageView sampledView(bool srgb);
        VkImageView targetView(bool srgb);
        VkImageView storageView(uint32_t level);

        bool isPrepared() const { return prepared; }
        void markPrepared() { prepared = true; }
        void releaseUpload();
        void recordPreparation(VkCommandBuffer commandBuffer, Barriers& barriers) const;
        void recordMipMaps(VkCommandBuffer commandBuffer, Barriers& barriers) const;

    private:
        DeviceObjects                  objects;
        std::unique_ptr<DeviceObjects> uploadObjects;
        VkBuffer                       upload      = VK_NULL_HANDLE;
        VkImage                        handle      = VK_NULL_HANDLE;
        VkFormat                       imageFormat = VK_FORMAT_UNDEFINED;
        VkImageViewType                viewType    = VK_IMAGE_VIEW_TYPE_2D;
        VkExtent3D                     imageExtent = {1, 1, 1};
        uint32_t                       levelCount  = 1;
        VkFilter                       mipFilter   = VK_FILTER_LINEAR;
        bool                           storage     = false;
        bool                           prepared    = false;

        std::map<std::pair<VkFormat, uint32_t>, VkImageView> views;

        VkImageView view(VkFormat format, uint32_t firstLevel, uint32_t count, VkImageUsageFlags usage);
    };

    class TexturePool
    {
    public:
        explicit TexturePool(LogicalDevice* pLogicalDevice) : pLogicalDevice(pLogicalDevice) {}

        void                           needStorage(const TextureDescription& description) { storageUsers.insert(description); }
        std::shared_ptr<EffectTexture> acquire(const TextureDescription& description, std::string& warnings);
        std::shared_ptr<EffectTexture> acquire(const TextureDescription& description, const std::vector<uint8_t>& pixels);
        bool                           isCurrent(const TextureDescription& description, const EffectTexture* texture) const;
        void                           forgetEverything() { textures.clear(); }

    private:
        LogicalDevice*                                             pLogicalDevice;
        std::set<TextureDescription>                               storageUsers;
        std::map<TextureDescription, std::weak_ptr<EffectTexture>> textures;

        std::shared_ptr<EffectTexture> find(const TextureDescription& description) const;
    };

    VkFormat convertReshadeFormat(reshadefx::texture_format format);
} // namespace vkBasalt

#endif // EFFECT_TEXTURE_HPP_INCLUDED
