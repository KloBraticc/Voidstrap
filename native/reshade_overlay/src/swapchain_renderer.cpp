#include "swapchain_renderer.hpp"

#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <string_view>

#include "depth_tracker.hpp"
#include "imgui_overlay.hpp"
#include "logger.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr auto resizeSettleTime    = std::chrono::milliseconds(150);
        constexpr auto cachedEffectsLimit  = std::chrono::milliseconds(100);
        constexpr auto awaitedEffectsLimit = std::chrono::milliseconds(120'000);

        uint64_t nextRendererId()
        {
            static std::atomic<uint64_t> id = 1;
            return id++;
        }

        bool effectsAreAwaited()
        {
            static const bool awaited = [] {
                const char* value = std::getenv("VOIDSTRAP_RESHADE_WAIT_EFFECTS");
                return value != nullptr && std::string_view(value) == "1";
            }();
            return awaited;
        }

        bool needsDepth(const std::vector<ActiveEffect>& effects)
        {
            return std::any_of(effects.begin(), effects.end(), [](const ActiveEffect& active) {
                const auto& inputs = active.effect->inputs;
                return std::any_of(inputs.begin(), inputs.end(), [](const EffectInput& input) { return input.source == EffectInput::Source::Depth; });
            });
        }
    } // namespace

    SwapchainRenderer::SwapchainRenderer(LogicalDevice* pLogicalDevice, const WindowPictures& window, const SwapchainRenderer* previous)
        : pLogicalDevice(pLogicalDevice), session(EffectSession::instance()), id(nextRendererId()), window(window), objects(pLogicalDevice),
          frames(window.images.size()), seenRecompilations(session.recompilations()), started(Clock::now()), lastFrame(started)
    {
        const bool sameSize = previous != nullptr && previous->extent().width == extent().width && previous->extent().height == extent().height;
        requestAt           = previous != nullptr && !sameSize ? started + resizeSettleTime : started;
        if (effectsAreAwaited())
            longestWait = awaitedEffectsLimit;
        else if (sameSize && previous->homeChain)
            longestWait = cachedEffectsLimit;
        updateChain();
    }

    SwapchainRenderer::~SwapchainRenderer()
    {
        pLogicalDevice->effectLibrary->forgetClient(id);
        waitForFrames();
        if (pLogicalDevice->imguiOverlay)
            pLogicalDevice->imguiOverlay->release(id);
    }

    void SwapchainRenderer::waitForFrames()
    {
        for (auto& frame : frames)
        {
            if (frame.inFlight)
                pLogicalDevice->waitForFence(frame.fence);
            finishFrame(frame);
        }
    }

    void SwapchainRenderer::finishCompletedFrames()
    {
        for (auto& frame : frames)
            if (frame.inFlight && pLogicalDevice->vkd.WaitForFences(pLogicalDevice->device, 1, &frame.fence, VK_TRUE, 0) == VK_SUCCESS)
                finishFrame(frame);
    }

    void SwapchainRenderer::finishFrame(Frame& frame)
    {
        if (frame.inFlight)
        {
            if (pLogicalDevice->depthTracker)
                pLogicalDevice->depthTracker->forgetSubmission(frame.fence);
            for (const auto& texture : frame.uploads)
                texture->releaseUpload();
            if (frame.dump)
                frame.dump->write();
            if (frame.timed)
                readTimings(frame, static_cast<uint32_t>(&frame - frames.data()));
        }
        frame.inFlight = false;
        frame.timed    = false;
        frame.uploads.clear();
        frame.dump.reset();
        if (frame.chain != chain)
        {
            frame.chain.reset();
            frame.recordedVersion = 0;
        }
        if (frame.resolver != resolver)
            frame.resolver.reset();
    }

    void SwapchainRenderer::updateChain()
    {
        EffectLibrary& library = *pLogicalDevice->effectLibrary;
        if (requestedRevision != session.revision())
        {
            requestedRevision = session.revision();
            if (seenRecompilations != session.recompilations())
            {
                seenRecompilations = session.recompilations();
                library.forgetEverything();
            }
            ChainRequest request = session.chainRequest(window.picture);
            request.startAt      = requestAt;
            library.request(id, std::move(request));
        }
        if (const auto result = library.takeResult(id, longestWait))
            useResult(*result);
        if (!effectsAreAwaited())
            longestWait = {};
    }

    void SwapchainRenderer::useResult(ChainResult& result)
    {
        std::vector<ActiveEffect> active;
        std::vector<ActiveEffect> inGame;
        for (const auto& built : result.effects)
        {
            if (!built.effect)
                continue;
            active.push_back({built.name, built.effect});
            if (!session.needsHomeScreen(built.name))
                inGame.push_back(active.back());
        }
        session.effects().merge(result);

        dropChains();
        effectTimings.clear();
        if (active.empty())
        {
            pictures.reset();
            resolver.reset();
            return;
        }

        if (!pictures)
            pictures = std::make_shared<PictureBuffers>(pLogicalDevice, window.picture);
        if (!needsDepth(active))
        {
            resolver.reset();
        }
        else if (!resolver)
        {
            resolver     = std::make_shared<DepthResolver>(pLogicalDevice, extent(), static_cast<uint32_t>(frames.size()));
            depthIsEmpty = false;
        }
        const auto createChain = [&](const std::vector<ActiveEffect>& effects) {
            return std::make_shared<EffectChain>(pLogicalDevice, window, pictures, resolver ? resolver->view() : VK_NULL_HANDLE, effects);
        };
        homeChain = createChain(active);
        if (inGame.size() == active.size())
            gameChain = homeChain;
        else if (!inGame.empty())
            gameChain = createChain(inGame);
    }

    void SwapchainRenderer::dropChains()
    {
        homeChain.reset();
        gameChain.reset();
        chain.reset();
        texturesPrepared = false;
    }

    void SwapchainRenderer::pickChain()
    {
        const auto& wanted = session.homeScreenVisible() ? homeChain : gameChain;
        if (chain == wanted)
            return;
        chain            = wanted;
        texturesPrepared = false;
    }

    void SwapchainRenderer::prepareFrames(const DeviceQueue& queue)
    {
        if (frameObjects && frameFamily == queue.familyIndex)
            return;
        waitForFrames();
        auto created      = std::make_unique<DeviceObjects>(pLogicalDevice);
        const auto pool   = created->createCommandPool(queue.familyIndex);
        for (auto& frame : frames)
        {
            for (VkCommandBuffer* buffer : {&frame.setup, &frame.depth, &frame.effects, &frame.finish, &frame.overlay})
                *buffer = created->allocateCommandBuffer(pool);
            frame.fence           = created->createFence();
            frame.finished        = created->createSemaphore();
            frame.recordedVersion = 0;
        }
        frameObjects = std::move(created);
        frameFamily  = queue.familyIndex;
    }

    void SwapchainRenderer::endCommandBuffer(VkCommandBuffer commandBuffer)
    {
        checkVulkan(pLogicalDevice->vkd.EndCommandBuffer(commandBuffer), "Ending a command buffer");
    }

    FrameState SwapchainRenderer::nextFrameState()
    {
        const auto now     = Clock::now();
        FrameState state;
        state.frameMilliseconds = std::chrono::duration<double, std::milli>(now - lastFrame).count();
        state.timerMilliseconds = std::chrono::duration<double, std::milli>(now - started).count();
        state.frameCount        = frameCount++;
        state.depthAvailable    = resolver && !depthIsEmpty;
        state.overlayOpen       = session.menuVisible();
        state.input             = session.gameInput().state();
        lastFrame               = now;
        return state;
    }

    bool SwapchainRenderer::wantsTimings(const DeviceQueue& queue)
    {
        if (queue.timestampBits == 0 || !pLogicalDevice->imguiOverlay || !pLogicalDevice->imguiOverlay->showsTimings())
            return false;
        const uint32_t wanted = static_cast<uint32_t>(frames.size() * (chain->effectNames().size() + 1));
        if (timestampCapacity < wanted)
        {
            timestamps        = objects.createTimestampQueryPool(wanted);
            timestampCapacity = wanted;
        }
        return true;
    }

    void SwapchainRenderer::readTimings(const Frame& frame, uint32_t imageIndex)
    {
        if (!frame.chain || frame.chain != chain)
            return;
        const auto            names = frame.chain->effectNames();
        std::vector<uint64_t> ticks(names.size() + 1);
        const uint32_t        count = static_cast<uint32_t>(ticks.size());
        if (pLogicalDevice->vkd.GetQueryPoolResults(pLogicalDevice->device,
                                                    timestamps,
                                                    imageIndex * count,
                                                    count,
                                                    ticks.size() * sizeof(uint64_t),
                                                    ticks.data(),
                                                    sizeof(uint64_t),
                                                    VK_QUERY_RESULT_64_BIT)
            != VK_SUCCESS)
            return;
        effectTimings.resize(names.size());
        for (size_t i = 0; i < names.size(); i++)
        {
            const float milliseconds =
                static_cast<float>(ticks[i + 1] - std::min(ticks[i], ticks[i + 1])) * pLogicalDevice->properties.limits.timestampPeriod / 1e6f;
            auto& timing        = effectTimings[i];
            timing.milliseconds = timing.name == names[i] ? timing.milliseconds * 0.9f + milliseconds * 0.1f : milliseconds;
            timing.name         = names[i];
        }
    }

    bool SwapchainRenderer::recordSetup(Frame& frame)
    {
        if (texturesPrepared)
            return false;
        for (const auto& texture : chain->usedTextures())
            if (!texture->isPrepared())
                frame.uploads.push_back(texture);
        if (frame.uploads.empty())
        {
            texturesPrepared = true;
            return false;
        }
        beginCommandBuffer(pLogicalDevice, frame.setup, VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT);
        Barriers barriers(pLogicalDevice, frame.setup);
        for (const auto& texture : frame.uploads)
            texture->recordPreparation(frame.setup, barriers);
        barriers.flush();
        endCommandBuffer(frame.setup);
        return true;
    }

    void SwapchainRenderer::recordEffects(Frame& frame, uint32_t imageIndex, bool timed)
    {
        if (frame.recordedVersion == chain->version() && frame.recordedTimed == timed)
            return;
        frame.recordedVersion     = 0;
        const uint32_t queryCount = static_cast<uint32_t>(chain->effectNames().size() + 1);
        beginCommandBuffer(pLogicalDevice, frame.effects, 0);
        if (timed)
            pLogicalDevice->vkd.CmdResetQueryPool(frame.effects, timestamps, imageIndex * queryCount, queryCount);
        chain->record(frame.effects, imageIndex, timed ? timestamps : VK_NULL_HANDLE, imageIndex * queryCount);
        endCommandBuffer(frame.effects);
        frame.recordedVersion = chain->version();
        frame.recordedTimed   = timed;
    }

    void SwapchainRenderer::recordOverlay(Frame& frame, uint32_t imageIndex, DeviceQueue& queue)
    {
        ImGuiOverlay&  overlay = *pLogicalDevice->imguiOverlay;
        const VkFormat format  = window.hasView(false) ? window.picture.format : window.format;
        const uint32_t count   = static_cast<uint32_t>(frames.size());
        overlay.prepare(queue, format, count);
        if (overlayFramebuffers.empty())
        {
            for (VkImage image : window.images)
            {
                ImageViewDescription view;
                view.image  = image;
                view.format = format;
                overlayFramebuffers.push_back(objects.createFramebuffer(overlay.renderPassFor(format), {objects.createImageView(view)}, extent()));
            }
        }
        overlay.buildFrame(extent(), effectTimings);

        beginCommandBuffer(pLogicalDevice, frame.overlay, VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT);
        Barriers barriers(pLogicalDevice, frame.overlay);
        barriers.assume(window.images[imageIndex], ImageUse::Presented);
        barriers.use(window.images[imageIndex], ImageUse::ColorTarget);
        overlay.draw(frame.overlay, overlay.renderPassFor(format), overlayFramebuffers[imageIndex], extent());
        barriers.use(window.images[imageIndex], ImageUse::Presented);
        endCommandBuffer(frame.overlay);
    }

    bool SwapchainRenderer::claimsOverlay()
    {
        if (!session.menuVisible() || !window.allows(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT))
            return false;
        if (!pLogicalDevice->imguiOverlay)
            pLogicalDevice->imguiOverlay = std::make_unique<ImGuiOverlay>(pLogicalDevice);
        return pLogicalDevice->imguiOverlay->claim(id);
    }

    VkSemaphore SwapchainRenderer::render(DeviceQueue& queue, uint32_t imageIndex, const std::vector<VkSemaphore>& waitSemaphores) noexcept
    {
        try
        {
            return renderFrame(queue, imageIndex, waitSemaphores);
        }
        catch (const VulkanError& e)
        {
            if (e.result == VK_ERROR_DEVICE_LOST)
                pLogicalDevice->lost = true;
            Logger::err(std::string("effects are off until something changes: ") + e.what());
        }
        catch (const std::exception& e)
        {
            Logger::err(std::string("effects are off until something changes: ") + e.what());
        }
        dropChains();
        session.setMenuVisible(false);
        return VK_NULL_HANDLE;
    }

    VkSemaphore SwapchainRenderer::renderFrame(DeviceQueue& queue, uint32_t imageIndex, const std::vector<VkSemaphore>& waitSemaphores)
    {
        if (imageIndex >= frames.size())
            return VK_NULL_HANDLE;
        session.beginFrame(id, chain && chain->usesInput());
        updateChain();
        pickChain();
        if (chain)
            chain->advance(std::chrono::duration<double, std::milli>(Clock::now() - lastFrame).count());

        const bool drawsEffects = chain && !chain->isEmpty() && session.effectsEnabled();
        const bool drawsOverlay = claimsOverlay();
        const bool dumps        = dumpRequested() && window.allows(VK_IMAGE_USAGE_TRANSFER_SRC_BIT);
        if (!drawsEffects && !drawsOverlay && !dumps)
        {
            finishCompletedFrames();
            lastFrame = Clock::now();
            return VK_NULL_HANDLE;
        }

        prepareFrames(queue);
        Frame& frame = frames[imageIndex];
        if (frame.inFlight && pLogicalDevice->waitForFence(frame.fence) != VK_SUCCESS)
            return VK_NULL_HANDLE;
        finishFrame(frame);

        std::vector<VkCommandBuffer> commands;
        std::unique_lock<std::mutex> depthLock;
        DepthSource                  depth;
        if (dumps)
            frame.dump = std::make_unique<FrameDump>(pLogicalDevice, window.picture.format, extent());
        const FrameState state = nextFrameState();
        const bool       timed = drawsEffects && wantsTimings(queue);
        if (drawsEffects)
        {
            if (recordSetup(frame))
                commands.push_back(frame.setup);
            if (chain->readsDepth())
            {
                if (pLogicalDevice->depthTracker)
                {
                    depthLock = pLogicalDevice->depthTracker->lockSubmissions();
                    depth     = pLogicalDevice->depthTracker->pick(extent());
                }
                if (depth.image != VK_NULL_HANDLE || !depthIsEmpty)
                {
                    beginCommandBuffer(pLogicalDevice, frame.depth, VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT);
                    if (depth.image != VK_NULL_HANDLE)
                        resolver->record(frame.depth, imageIndex, depth);
                    else
                        resolver->recordEmpty(frame.depth);
                    endCommandBuffer(frame.depth);
                    commands.push_back(frame.depth);
                }
            }
            chain->updateUniforms(imageIndex, state);
            recordEffects(frame, imageIndex, timed);
        }
        if (dumps)
        {
            beginCommandBuffer(pLogicalDevice, frame.finish, VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT);
            frame.dump->recordInput(frame.finish, window.images[imageIndex]);
            if (drawsEffects)
            {
                frame.recordedVersion = 0;
                chain->record(frame.finish, imageIndex, VK_NULL_HANDLE, 0);
            }
            const bool hasDepth = drawsEffects && chain->readsDepth();
            frame.dump->recordOutput(frame.finish, window.images[imageIndex], hasDepth ? resolver->image() : VK_NULL_HANDLE);
            endCommandBuffer(frame.finish);
            commands.push_back(frame.finish);
        }
        else if (drawsEffects)
        {
            commands.push_back(frame.effects);
        }

        std::unique_lock<std::recursive_mutex> queueLock;
        if (pLogicalDevice->guardsQueues)
            queueLock = std::unique_lock<std::recursive_mutex>(queue.submissionMutex);
        if (drawsOverlay)
        {
            recordOverlay(frame, imageIndex, queue);
            commands.push_back(frame.overlay);
        }

        const std::vector<VkPipelineStageFlags> stages(waitSemaphores.size(), VK_PIPELINE_STAGE_ALL_COMMANDS_BIT);
        VkSubmitInfo                            submit = {};
        submit.sType                                   = VK_STRUCTURE_TYPE_SUBMIT_INFO;
        submit.waitSemaphoreCount                      = static_cast<uint32_t>(waitSemaphores.size());
        submit.pWaitSemaphores                         = waitSemaphores.data();
        submit.pWaitDstStageMask                       = stages.data();
        submit.commandBufferCount                      = static_cast<uint32_t>(commands.size());
        submit.pCommandBuffers                         = commands.data();
        submit.signalSemaphoreCount                    = 1;
        submit.pSignalSemaphores                       = &frame.finished;
        checkVulkan(pLogicalDevice->vkd.ResetFences(pLogicalDevice->device, 1, &frame.fence), "Resetting a fence");
        checkVulkan(pLogicalDevice->vkd.QueueSubmit(queue.queue, 1, &submit, frame.fence), "Submitting effects");

        frame.inFlight = true;
        frame.timed    = timed && !dumps;
        frame.chain    = chain;
        frame.resolver = resolver;
        for (const auto& texture : frame.uploads)
            texture->markPrepared();
        if (drawsEffects && chain->readsDepth())
            depthIsEmpty = depth.image == VK_NULL_HANDLE;
        if (depth.image != VK_NULL_HANDLE)
            pLogicalDevice->depthTracker->addSubmission(depth.image, frame.fence);
        return frame.finished;
    }
} // namespace vkBasalt
