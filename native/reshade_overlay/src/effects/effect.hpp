#ifndef EFFECT_HPP_INCLUDED
#define EFFECT_HPP_INCLUDED

#include <atomic>
#include <cstdint>
#include <memory>
#include <string>
#include <vector>

#include "device_objects.hpp"
#include "effect_texture.hpp"
#include "params/effect_param.hpp"
#include "reshade_uniforms.hpp"
#include "vulkan_include.hpp"

namespace vkBasalt
{
    struct PictureFormat
    {
        uint32_t width      = 0;
        uint32_t height     = 0;
        VkFormat format     = VK_FORMAT_UNDEFINED;
        VkFormat srgbFormat = VK_FORMAT_UNDEFINED;
        uint32_t colorSpace = 1;

        VkExtent2D extent() const { return {width, height}; }
        VkFormat   viewFormat(bool srgb) const { return srgb ? srgbFormat : format; }

        auto operator<=>(const PictureFormat&) const = default;
    };

    struct EffectInput
    {
        enum class Source
        {
            Picture,
            Depth,
            Texture,
        };

        uint32_t    binding   = 0;
        Source      source    = Source::Texture;
        bool        srgb      = false;
        VkSampler   sampler   = VK_NULL_HANDLE;
        VkImageView view      = VK_NULL_HANDLE;
        VkImageView blankView = VK_NULL_HANDLE;
    };

    struct EffectPass
    {
        std::string         name;
        uint32_t            technique   = 0;
        VkPipeline          pipeline    = VK_NULL_HANDLE;
        VkPipelineBindPoint bindPoint   = VK_PIPELINE_BIND_POINT_GRAPHICS;
        VkRenderPass        renderPass  = VK_NULL_HANDLE;
        VkExtent2D          extent      = {0, 0};
        uint32_t            vertexCount = 3;
        VkExtent3D          groups      = {0, 0, 0};

        bool readsPicture  = false;
        bool writesPicture = false;
        bool coversPicture = false;
        bool srgbPicture   = false;
        bool readsDepth    = false;
        bool clearsTargets = false;
        bool usesStencil   = false;
        bool clearsStencil = false;

        std::vector<VkImageView> targetViews;
        std::vector<uint32_t>    sampledTextures;
        std::vector<uint32_t>    targetTextures;
        std::vector<uint32_t>    storedTextures;
        std::vector<uint32_t>    mipMappedTextures;
        std::vector<uint32_t>    blankBindings;
        VkClearColorValue        clearColor = {};
    };

    struct UsedTexture
    {
        TextureDescription             description;
        std::shared_ptr<EffectTexture> texture;
    };

    struct Effect
    {
        explicit Effect(LogicalDevice* pLogicalDevice) : objects(pLogicalDevice) {}

        DeviceObjects            objects;
        std::vector<UsedTexture> textures;
        std::vector<EffectInput> inputs;
        std::vector<EffectPass>  passes;
        std::vector<uint32_t>    techniqueTimeouts = {0};
        EffectUniforms           uniforms;
        VkDescriptorSetLayout    uniformLayout  = VK_NULL_HANDLE;
        VkDescriptorSetLayout    inputLayout    = VK_NULL_HANDLE;
        VkPipelineLayout         pipelineLayout = VK_NULL_HANDLE;
        VkDescriptorSet          storageSet     = VK_NULL_HANDLE;
        uint32_t                 inputSetIndex  = 1;
    };

    struct EffectBuildContext
    {
        LogicalDevice*                                   pLogicalDevice;
        TexturePool&                                     textures;
        const PictureFormat&                             picture;
        const std::vector<std::unique_ptr<EffectParam>>& parameters;
        uint32_t                                         duplicate;
        std::string&                                     warnings;
        const std::atomic<bool>&                         stopping;
    };
} // namespace vkBasalt

#endif // EFFECT_HPP_INCLUDED
