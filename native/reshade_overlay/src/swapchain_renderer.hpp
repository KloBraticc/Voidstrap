#ifndef SWAPCHAIN_RENDERER_HPP_INCLUDED
#define SWAPCHAIN_RENDERER_HPP_INCLUDED

#include <chrono>
#include <memory>
#include <vector>

#include "debug_dump.hpp"
#include "depth_resolve.hpp"
#include "device_objects.hpp"
#include "effect_session.hpp"
#include "effects/effect_chain.hpp"
#include "logical_device.hpp"

namespace vkBasalt
{
    struct EffectTiming
    {
        std::string name;
        float       milliseconds = 0.0f;
    };

    class SwapchainRenderer
    {
    public:
        SwapchainRenderer(LogicalDevice* pLogicalDevice, const WindowPictures& window, const SwapchainRenderer* previous);
        ~SwapchainRenderer();

        VkSemaphore render(DeviceQueue& queue, uint32_t imageIndex, const std::vector<VkSemaphore>& waitSemaphores) noexcept;
        void        waitForFrames();
        VkExtent2D  extent() const { return window.picture.extent(); }

        const std::vector<EffectTiming>& timings() const { return effectTimings; }

    private:
        using Clock = std::chrono::steady_clock;

        struct Frame
        {
            VkCommandBuffer                             setup    = VK_NULL_HANDLE;
            VkCommandBuffer                             depth    = VK_NULL_HANDLE;
            VkCommandBuffer                             effects  = VK_NULL_HANDLE;
            VkCommandBuffer                             finish   = VK_NULL_HANDLE;
            VkCommandBuffer                             overlay  = VK_NULL_HANDLE;
            VkFence                                     fence    = VK_NULL_HANDLE;
            VkSemaphore                                 finished = VK_NULL_HANDLE;
            bool                                        inFlight = false;
            bool                                        timed    = false;
            uint32_t                                    recordedVersion = 0;
            bool                                        recordedTimed   = false;
            std::shared_ptr<EffectChain>                chain;
            std::shared_ptr<DepthResolver>              resolver;
            std::vector<std::shared_ptr<EffectTexture>> uploads;
            std::unique_ptr<FrameDump>                  dump;
        };

        LogicalDevice*                 pLogicalDevice;
        EffectSession&                 session;
        const uint64_t                 id;
        WindowPictures                 window;
        DeviceObjects                  objects;
        std::unique_ptr<DeviceObjects> frameObjects;
        uint32_t                       frameFamily = VK_QUEUE_FAMILY_IGNORED;
        std::vector<Frame>             frames;
        std::shared_ptr<PictureBuffers> pictures;
        std::shared_ptr<DepthResolver> resolver;
        std::shared_ptr<EffectChain>   homeChain;
        std::shared_ptr<EffectChain>   gameChain;
        std::shared_ptr<EffectChain>   chain;
        std::vector<VkFramebuffer>     overlayFramebuffers;
        VkQueryPool                    timestamps         = VK_NULL_HANDLE;
        uint32_t                       timestampCapacity  = 0;
        std::vector<EffectTiming>      effectTimings;

        Clock::time_point requestAt;
        uint64_t          requestedRevision   = 0;
        uint64_t          seenRecompilations  = 0;
        std::chrono::milliseconds longestWait = {};
        bool              texturesPrepared    = false;
        bool              depthIsEmpty        = false;
        Clock::time_point started;
        Clock::time_point lastFrame;
        uint64_t          frameCount = 0;

        VkSemaphore renderFrame(DeviceQueue& queue, uint32_t imageIndex, const std::vector<VkSemaphore>& waitSemaphores);
        void updateChain();
        void useResult(ChainResult& result);
        void dropChains();
        void pickChain();
        void prepareFrames(const DeviceQueue& queue);
        void finishFrame(Frame& frame);
        void finishCompletedFrames();
        void readTimings(const Frame& frame, uint32_t imageIndex);
        bool wantsTimings(const DeviceQueue& queue);
        void recordEffects(Frame& frame, uint32_t imageIndex, bool timed);
        bool claimsOverlay();
        bool recordSetup(Frame& frame);
        void recordOverlay(Frame& frame, uint32_t imageIndex, DeviceQueue& queue);
        void endCommandBuffer(VkCommandBuffer commandBuffer);
        FrameState nextFrameState();
    };
} // namespace vkBasalt

#endif // SWAPCHAIN_RENDERER_HPP_INCLUDED
