#ifndef EFFECT_CHAIN_HPP_INCLUDED
#define EFFECT_CHAIN_HPP_INCLUDED

#include <array>
#include <map>
#include <memory>
#include <string>
#include <tuple>
#include <vector>

#include "barriers.hpp"
#include "device_objects.hpp"
#include "effect.hpp"
#include "picture_buffers.hpp"
#include "reshade_uniforms.hpp"
#include "vulkan_include.hpp"

namespace vkBasalt
{
    struct WindowPictures
    {
        std::vector<VkImage> images;
        PictureFormat        picture;
        VkFormat             format        = VK_FORMAT_UNDEFINED;
        VkImageUsageFlags    usage         = 0;
        bool                 mutableFormat = false;

        bool allows(VkImageUsageFlags wanted) const { return (usage & wanted) == wanted; }
        bool hasView(bool srgb) const { return mutableFormat || picture.viewFormat(srgb) == format; }
    };

    struct ActiveEffect
    {
        std::string                   name;
        std::shared_ptr<const Effect> effect;
    };

    class EffectChain
    {
    public:
        EffectChain(LogicalDevice*                  pLogicalDevice,
                    const WindowPictures&           window,
                    std::shared_ptr<PictureBuffers> pictures,
                    VkImageView                     depthView,
                    const std::vector<ActiveEffect>& effects);

        bool     isEmpty() const { return steps.empty(); }
        bool     readsDepth() const { return depthNeeded; }
        bool     usesInput() const;
        uint32_t version() const { return planVersion; }

        const std::vector<std::shared_ptr<EffectTexture>>& usedTextures() const { return textures; }

        std::vector<std::string> effectNames() const;

        void advance(double frameMilliseconds);
        void updateUniforms(uint32_t imageIndex, const FrameState& state);
        void record(VkCommandBuffer commandBuffer, uint32_t imageIndex, VkQueryPool timestamps, uint32_t firstTimestamp) const;

    private:
        enum class Picture
        {
            Window,
            First,
            Second,
        };

        struct LoadedEffect
        {
            std::string                   name;
            std::shared_ptr<const Effect> effect;
            EffectUniforms                uniforms;
            VkDeviceSize                  uniformOffset = 0;
            VkDescriptorSet               uniformSet    = VK_NULL_HANDLE;
            std::vector<bool>             finishedTechniques;
        };

        struct Step
        {
            Picture                      source = Picture::Window;
            Picture                      target = Picture::Window;
            const EffectPass*            pass   = nullptr;
            size_t                       effect = 0;
            VkRenderPass                 renderPass = VK_NULL_HANDLE;
            std::vector<VkFramebuffer>   framebuffers;
            std::vector<VkDescriptorSet> inputSets;
        };

        using InputSetKey    = std::tuple<size_t, bool, Picture, std::vector<uint32_t>>;
        using RenderPassKey  = std::tuple<bool, VkAttachmentLoadOp, bool, VkAttachmentLoadOp>;
        using FramebufferKey = std::tuple<VkRenderPass, Picture, bool, uint32_t, uint32_t>;

        DeviceObjects                               objects;
        WindowPictures                              window;
        std::shared_ptr<PictureBuffers>             pictures;
        VkImageView                                 depthView;
        std::vector<LoadedEffect>                   effects;
        std::vector<Step>                           steps;
        std::vector<std::shared_ptr<EffectTexture>> textures;
        std::vector<std::array<VkImageView, 2>>     windowViews;
        HostBuffer                                  uniformBuffer;
        VkDeviceSize                                uniformStride = 0;
        double                                      runningMilliseconds = 0.0;
        uint32_t                                    planVersion = 0;
        bool                                        depthNeeded = false;

        std::map<InputSetKey, std::vector<VkDescriptorSet>>  inputSets;
        std::map<RenderPassKey, VkRenderPass>                renderPasses;
        std::map<FramebufferKey, std::vector<VkFramebuffer>> framebuffers;

        void                                plan();
        void                                planPasses(const std::vector<Step>& passes);
        void                                createStepObjects();
        void                                createUniforms();
        void                                collectTextures();
        VkImage                             imageOf(Picture picture, uint32_t imageIndex) const;
        VkImageView                         viewOf(Picture picture, uint32_t imageIndex, bool srgb);
        VkRenderPass                        pictureRenderPass(const EffectPass& pass, VkAttachmentLoadOp load);
        const std::vector<VkFramebuffer>&   pictureFramebuffers(const Step& step);
        const std::vector<VkDescriptorSet>& inputSetsFor(const Step& step, VkDescriptorPool pool);
        size_t                              setCountFor(const Step& step) const;
        void                                writeInputs(const Step& step, VkDescriptorSet set, uint32_t imageIndex);
        void                                recordCopy(VkCommandBuffer commandBuffer, Barriers& barriers, const Step& step, uint32_t imageIndex) const;
        void                                recordPass(VkCommandBuffer commandBuffer, Barriers& barriers, const Step& step, uint32_t imageIndex) const;

        static Picture otherThan(Picture picture) { return picture == Picture::First ? Picture::Second : Picture::First; }
    };
} // namespace vkBasalt

#endif // EFFECT_CHAIN_HPP_INCLUDED
