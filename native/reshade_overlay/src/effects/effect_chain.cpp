#include "effect_chain.hpp"

#include <algorithm>
#include <atomic>
#include <cstring>

#include "format.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr VkImageAspectFlags stencilAspect = VK_IMAGE_ASPECT_DEPTH_BIT | VK_IMAGE_ASPECT_STENCIL_BIT;

        VkDeviceSize alignedTo(VkDeviceSize value, VkDeviceSize alignment)
        {
            return alignment > 1 ? (value + alignment - 1) / alignment * alignment : value;
        }

        uint32_t nextPlanVersion()
        {
            static std::atomic<uint32_t> version = 1;
            return version++;
        }
    } // namespace

    EffectChain::EffectChain(LogicalDevice*                   pLogicalDevice,
                             const WindowPictures&            window,
                             std::shared_ptr<PictureBuffers>  pictures,
                             VkImageView                      depthView,
                             const std::vector<ActiveEffect>& activeEffects)
        : objects(pLogicalDevice), window(window), pictures(std::move(pictures)), depthView(depthView),
          windowViews(window.images.size(), {VK_NULL_HANDLE, VK_NULL_HANDLE})
    {
        for (const auto& [name, effect] : activeEffects)
        {
            LoadedEffect loaded;
            loaded.name     = name;
            loaded.effect   = effect;
            loaded.uniforms = effect->uniforms;
            loaded.finishedTechniques.resize(effect->techniqueTimeouts.size());
            effects.push_back(std::move(loaded));
        }
        createUniforms();
        plan();
    }

    bool EffectChain::usesInput() const
    {
        return std::any_of(effects.begin(), effects.end(), [](const LoadedEffect& effect) { return effect.uniforms.usesInput(); });
    }

    std::vector<std::string> EffectChain::effectNames() const
    {
        std::vector<std::string> names;
        for (const auto& effect : effects)
            names.push_back(effect.name);
        return names;
    }

    void EffectChain::createUniforms()
    {
        const auto&                       device    = *objects.device();
        const VkDeviceSize                alignment = device.properties.limits.minUniformBufferOffsetAlignment;
        std::vector<VkDescriptorPoolSize> sizes     = {{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, 0}};
        for (auto& effect : effects)
        {
            if (effect.uniforms.size() == 0)
                continue;
            effect.uniformOffset = uniformStride;
            uniformStride += alignedTo(effect.uniforms.size(), alignment);
            sizes[0].descriptorCount++;
        }
        if (uniformStride == 0)
            return;

        uniformBuffer               = objects.createHostBuffer(uniformStride * window.images.size(), VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT);
        const VkDescriptorPool pool = objects.createDescriptorPool(sizes[0].descriptorCount, sizes);
        for (auto& effect : effects)
        {
            if (effect.uniforms.size() == 0)
                continue;
            effect.uniformSet                 = objects.allocateDescriptorSet(pool, effect.effect->uniformLayout);
            const VkDescriptorBufferInfo info = {uniformBuffer.buffer, effect.uniformOffset, effect.uniforms.size()};
            VkWriteDescriptorSet         write = {};
            write.sType                       = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            write.dstSet                      = effect.uniformSet;
            write.descriptorCount             = 1;
            write.descriptorType              = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
            write.pBufferInfo                 = &info;
            device.vkd.UpdateDescriptorSets(device.device, 1, &write, 0, nullptr);
        }
    }

    void EffectChain::plan()
    {
        std::vector<Step> passes;
        for (size_t i = 0; i < effects.size(); i++)
        {
            for (const auto& pass : effects[i].effect->passes)
            {
                if (effects[i].finishedTechniques[pass.technique])
                    continue;
                Step step;
                step.pass   = &pass;
                step.effect = i;
                passes.push_back(step);
            }
        }
        steps.clear();
        planPasses(passes);
        createStepObjects();
        collectTextures();
        depthNeeded = std::any_of(passes.begin(), passes.end(), [](const Step& step) { return step.pass->readsDepth; });
        planVersion = nextPlanVersion();
    }

    void EffectChain::planPasses(const std::vector<Step>& passes)
    {
        const auto swaps     = [](const Step& step) { return step.pass->readsPicture && step.pass->writesPicture; };
        const auto usesFormat = [&passes](bool srgb) {
            return std::any_of(passes.begin(), passes.end(), [srgb](const Step& step) {
                return step.pass->writesPicture && step.pass->srgbPicture == srgb;
            });
        };
        const auto samples = [this](bool srgb) {
            return std::any_of(effects.begin(), effects.end(), [srgb](const LoadedEffect& effect) {
                return std::any_of(effect.effect->inputs.begin(), effect.effect->inputs.end(), [srgb](const EffectInput& input) {
                    return input.source == EffectInput::Source::Picture && input.srgb == srgb;
                });
            });
        };
        const auto copy = [this](Picture source, Picture target) {
            Step step;
            step.source = source;
            step.target = target;
            steps.push_back(step);
        };

        bool direct = window.allows(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT);
        for (bool srgb : {false, true})
            direct = direct && (window.hasView(srgb) || (!usesFormat(srgb) && !samples(srgb)));

        size_t  swapsLeft = static_cast<size_t>(std::count_if(passes.begin(), passes.end(), swaps));
        Picture current   = Picture::Window;
        if (!direct && std::any_of(passes.begin(), passes.end(), [](const Step& step) { return step.pass->readsPicture || step.pass->writesPicture; }))
        {
            copy(Picture::Window, Picture::First);
            current = Picture::First;
        }

        for (Step step : passes)
        {
            const EffectPass& pass = *step.pass;
            step.source            = current;
            step.target            = current;
            bool holdsPicture      = true;
            if (swaps(step))
            {
                const bool last = --swapsLeft == 0;
                if (direct && last && current == Picture::Window)
                {
                    copy(Picture::Window, Picture::First);
                    step.source = Picture::First;
                }
                else
                {
                    step.target = direct && last ? Picture::Window : otherThan(current);
                    if (!pass.coversPicture && !pass.clearsTargets)
                        copy(step.source, step.target);
                    else
                        holdsPicture = false;
                }
                current = step.target;
            }
            if (pass.writesPicture)
            {
                const VkAttachmentLoadOp load = pass.clearsTargets                     ? VK_ATTACHMENT_LOAD_OP_CLEAR
                                                : pass.coversPicture || !holdsPicture ? VK_ATTACHMENT_LOAD_OP_DONT_CARE
                                                                                      : VK_ATTACHMENT_LOAD_OP_LOAD;
                step.renderPass               = pictureRenderPass(pass, load);
            }
            else if (pass.bindPoint == VK_PIPELINE_BIND_POINT_GRAPHICS)
            {
                step.renderPass = pass.renderPass;
            }
            steps.push_back(step);
        }
        const bool changed = std::any_of(passes.begin(), passes.end(), [](const Step& step) { return step.pass->writesPicture; });
        if (current != Picture::Window && changed)
            copy(current, Picture::Window);
    }

    VkImage EffectChain::imageOf(Picture picture, uint32_t imageIndex) const
    {
        switch (picture)
        {
            case Picture::First: return pictures->first().image;
            case Picture::Second: return pictures->second().image;
            default: return window.images[imageIndex];
        }
    }

    VkImageView EffectChain::viewOf(Picture picture, uint32_t imageIndex, bool srgb)
    {
        if (picture != Picture::Window)
        {
            const PictureBuffer& buffer = picture == Picture::First ? pictures->first() : pictures->second();
            return srgb ? buffer.srgbView : buffer.view;
        }
        if (!window.hasView(srgb))
            return VK_NULL_HANDLE;

        VkImageView& view = windowViews[imageIndex][srgb ? 1 : 0];
        if (view == VK_NULL_HANDLE)
        {
            ImageViewDescription description;
            description.image  = window.images[imageIndex];
            description.format = window.picture.viewFormat(srgb);
            view               = objects.createImageView(description);
        }
        return view;
    }

    VkRenderPass EffectChain::pictureRenderPass(const EffectPass& pass, VkAttachmentLoadOp load)
    {
        const VkAttachmentLoadOp stencilLoad = pass.clearsStencil ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
        VkRenderPass&            renderPass  = renderPasses[{pass.srgbPicture, load, pass.usesStencil, stencilLoad}];
        if (renderPass != VK_NULL_HANDLE)
            return renderPass;

        RenderPassDescription description;
        description.colorFormats  = {window.picture.viewFormat(pass.srgbPicture)};
        description.colorLoad     = load;
        description.stencilFormat = pass.usesStencil ? getStencilFormat(objects.device()) : VK_FORMAT_UNDEFINED;
        description.stencilLoad   = stencilLoad;
        renderPass                = objects.createRenderPass(description);
        return renderPass;
    }

    const std::vector<VkFramebuffer>& EffectChain::pictureFramebuffers(const Step& step)
    {
        const EffectPass& pass  = *step.pass;
        auto&             known = framebuffers[{step.renderPass, step.target, pass.srgbPicture, pass.extent.width, pass.extent.height}];
        if (!known.empty())
            return known;

        const uint32_t count = step.target == Picture::Window ? static_cast<uint32_t>(window.images.size()) : 1;
        for (uint32_t i = 0; i < count; i++)
        {
            std::vector<VkImageView> views = {viewOf(step.target, i, pass.srgbPicture)};
            if (pass.usesStencil)
                views.push_back(pictures->stencil().view);
            known.push_back(objects.createFramebuffer(step.renderPass, views, pass.extent));
        }
        return known;
    }

    size_t EffectChain::setCountFor(const Step& step) const
    {
        return step.pass->readsPicture && step.source == Picture::Window ? window.images.size() : 1;
    }

    void EffectChain::writeInputs(const Step& step, VkDescriptorSet set, uint32_t imageIndex)
    {
        const auto& blank = step.pass->blankBindings;
        for (const auto& input : effects[step.effect].effect->inputs)
        {
            VkImageView view = input.view;
            if (input.source == EffectInput::Source::Picture)
                view = step.pass->readsPicture ? viewOf(step.source, imageIndex, input.srgb) : VK_NULL_HANDLE;
            else if (input.source == EffectInput::Source::Depth)
                view = depthView;
            else if (std::find(blank.begin(), blank.end(), input.binding) != blank.end())
                view = input.blankView;
            if (view != VK_NULL_HANDLE)
                writeImageDescriptor(objects.device(), set, input.binding, view, input.sampler);
        }
    }

    const std::vector<VkDescriptorSet>& EffectChain::inputSetsFor(const Step& step, VkDescriptorPool pool)
    {
        const bool    reads  = step.pass->readsPicture;
        const Picture source = reads ? step.source : Picture::Second;
        auto&         known  = inputSets[{step.effect, reads, source, step.pass->blankBindings}];
        if (!known.empty())
            return known;
        for (size_t i = 0; i < setCountFor(step); i++)
        {
            known.push_back(objects.allocateDescriptorSet(pool, effects[step.effect].effect->inputLayout));
            writeInputs(step, known.back(), static_cast<uint32_t>(i));
        }
        return known;
    }

    void EffectChain::createStepObjects()
    {
        uint32_t sets        = 0;
        uint32_t descriptors = 0;
        for (const auto& step : steps)
        {
            if (step.pass == nullptr || effects[step.effect].effect->inputs.empty())
                continue;
            const uint32_t count = static_cast<uint32_t>(setCountFor(step));
            sets += count;
            descriptors += count * static_cast<uint32_t>(effects[step.effect].effect->inputs.size());
        }
        const VkDescriptorPool pool =
            sets > 0 ? objects.createDescriptorPool(sets, {{VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, descriptors}}) : VK_NULL_HANDLE;

        for (auto& step : steps)
        {
            if (step.pass == nullptr)
                continue;
            const EffectPass& pass = *step.pass;
            if (!effects[step.effect].effect->inputs.empty())
                step.inputSets = inputSetsFor(step, pool);
            if (pass.writesPicture)
            {
                step.framebuffers = pictureFramebuffers(step);
            }
            else if (pass.bindPoint == VK_PIPELINE_BIND_POINT_GRAPHICS)
            {
                std::vector<VkImageView> views = pass.targetViews;
                if (pass.usesStencil)
                    views.push_back(pictures->stencil().view);
                step.framebuffers = {objects.createFramebuffer(pass.renderPass, views, pass.extent)};
            }
        }
    }

    void EffectChain::collectTextures()
    {
        textures.clear();
        for (const auto& effect : effects)
            for (const auto& used : effect.effect->textures)
                if (std::find(textures.begin(), textures.end(), used.texture) == textures.end())
                    textures.push_back(used.texture);
    }

    void EffectChain::advance(double frameMilliseconds)
    {
        if (runningMilliseconds > 0.0)
        {
            bool finished = false;
            for (auto& effect : effects)
            {
                const auto& timeouts = effect.effect->techniqueTimeouts;
                for (size_t i = 0; i < timeouts.size(); i++)
                {
                    if (timeouts[i] == 0 || effect.finishedTechniques[i] || runningMilliseconds < timeouts[i])
                        continue;
                    effect.finishedTechniques[i] = true;
                    finished                     = true;
                }
            }
            if (finished)
                plan();
        }
        runningMilliseconds += std::max(frameMilliseconds, 1.0);
    }

    void EffectChain::updateUniforms(uint32_t imageIndex, const FrameState& state)
    {
        for (auto& effect : effects)
        {
            if (effect.uniforms.size() == 0)
                continue;
            effect.uniforms.update(state);
            std::memcpy(uniformBuffer.mapped + imageIndex * uniformStride + effect.uniformOffset, effect.uniforms.data(), effect.uniforms.size());
        }
    }

    void EffectChain::recordCopy(VkCommandBuffer commandBuffer, Barriers& barriers, const Step& step, uint32_t imageIndex) const
    {
        const VkImage source = imageOf(step.source, imageIndex);
        const VkImage target = imageOf(step.target, imageIndex);
        if (step.target != Picture::Window)
            barriers.assume(target, ImageUse::Discarded);
        barriers.require(source, ImageUse::TransferSource);
        barriers.require(target, ImageUse::TransferDestination);
        barriers.flush();

        VkImageCopy region    = {};
        region.srcSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
        region.dstSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
        region.extent         = {window.picture.width, window.picture.height, 1};
        objects.device()->vkd.CmdCopyImage(
            commandBuffer, source, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, target, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    }

    void EffectChain::recordPass(VkCommandBuffer commandBuffer, Barriers& barriers, const Step& step, uint32_t imageIndex) const
    {
        const auto&         vkd    = objects.device()->vkd;
        const EffectPass&   pass   = *step.pass;
        const LoadedEffect& loaded = effects[step.effect];
        const Effect&       effect = *loaded.effect;
        const auto          image  = [&effect](uint32_t index) { return effect.textures[index].texture->image(); };

        for (uint32_t index : pass.sampledTextures)
            barriers.require(image(index), ImageUse::Sampled);
        for (uint32_t index : pass.targetTextures)
            barriers.require(image(index), ImageUse::ColorTarget);
        for (uint32_t index : pass.storedTextures)
            barriers.require(image(index), ImageUse::Storage);
        if (pass.readsPicture)
            barriers.require(imageOf(step.source, imageIndex), ImageUse::Sampled);
        if (pass.writesPicture)
            barriers.require(imageOf(step.target, imageIndex), ImageUse::ColorTarget);
        if (pass.usesStencil)
            barriers.require(pictures->stencil().image, ImageUse::StencilTarget, stencilAspect);
        barriers.flush();

        if (loaded.uniformSet != VK_NULL_HANDLE)
        {
            const uint32_t offset = static_cast<uint32_t>(imageIndex * uniformStride);
            vkd.CmdBindDescriptorSets(commandBuffer, pass.bindPoint, effect.pipelineLayout, 0, 1, &loaded.uniformSet, 1, &offset);
        }
        if (!step.inputSets.empty())
        {
            const VkDescriptorSet set = step.inputSets[step.inputSets.size() > 1 ? imageIndex : 0];
            vkd.CmdBindDescriptorSets(commandBuffer, pass.bindPoint, effect.pipelineLayout, effect.inputSetIndex, 1, &set, 0, nullptr);
        }
        if (!pass.storedTextures.empty())
            vkd.CmdBindDescriptorSets(commandBuffer, pass.bindPoint, effect.pipelineLayout, effect.inputSetIndex + 1, 1, &effect.storageSet, 0, nullptr);

        if (pass.bindPoint == VK_PIPELINE_BIND_POINT_COMPUTE)
        {
            vkd.CmdBindPipeline(commandBuffer, pass.bindPoint, pass.pipeline);
            vkd.CmdDispatch(commandBuffer, pass.groups.width, pass.groups.height, pass.groups.depth);
        }
        else
        {
            std::vector<VkClearValue> clears(step.pass->writesPicture ? 1 : pass.targetViews.size());
            for (auto& clear : clears)
                clear.color = pass.clearColor;
            clears.push_back({});

            VkRenderPassBeginInfo begin = {};
            begin.sType                 = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
            begin.renderPass            = step.renderPass;
            begin.framebuffer           = step.framebuffers[step.framebuffers.size() > 1 ? imageIndex : 0];
            begin.renderArea.extent     = pass.extent;
            begin.clearValueCount       = static_cast<uint32_t>(clears.size());
            begin.pClearValues          = clears.data();
            vkd.CmdBeginRenderPass(commandBuffer, &begin, VK_SUBPASS_CONTENTS_INLINE);
            vkd.CmdBindPipeline(commandBuffer, pass.bindPoint, pass.pipeline);
            vkd.CmdDraw(commandBuffer, pass.vertexCount, 1, 0, 0);
            vkd.CmdEndRenderPass(commandBuffer);
        }
        for (uint32_t index : pass.mipMappedTextures)
            effect.textures[index].texture->recordMipMaps(commandBuffer, barriers);
    }

    void EffectChain::record(VkCommandBuffer commandBuffer, uint32_t imageIndex, VkQueryPool timestamps, uint32_t firstTimestamp) const
    {
        const auto& vkd = objects.device()->vkd;
        Barriers    barriers(objects.device(), commandBuffer);
        const auto  uses = [this](Picture picture) {
            return std::any_of(steps.begin(), steps.end(), [picture](const Step& step) { return step.source == picture || step.target == picture; });
        };
        const auto writeTimestamp = [&](size_t effect) {
            if (timestamps != VK_NULL_HANDLE)
                vkd.CmdWriteTimestamp(
                    commandBuffer, VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT, timestamps, firstTimestamp + static_cast<uint32_t>(effect));
        };

        barriers.assume(window.images[imageIndex], ImageUse::Presented);
        for (Picture picture : {Picture::First, Picture::Second})
            if (uses(picture))
                barriers.assume(imageOf(picture, imageIndex), ImageUse::Discarded);
        if (std::any_of(steps.begin(), steps.end(), [](const Step& step) { return step.pass != nullptr && step.pass->usesStencil; }))
            barriers.assume(pictures->stencil().image, ImageUse::Discarded);

        writeTimestamp(0);
        size_t timed = 0;
        for (size_t i = 0; i < steps.size(); i++)
        {
            const Step& step = steps[i];
            if (step.pass == nullptr)
            {
                recordCopy(commandBuffer, barriers, step, imageIndex);
                continue;
            }
            while (timed < step.effect)
                writeTimestamp(++timed);
            recordPass(commandBuffer, barriers, step, imageIndex);
        }
        while (timed < effects.size())
            writeTimestamp(++timed);

        for (const auto& step : steps)
        {
            if (step.pass == nullptr)
                continue;
            const auto& used = effects[step.effect].effect->textures;
            for (const auto* indices : {&step.pass->sampledTextures, &step.pass->targetTextures, &step.pass->storedTextures})
                for (uint32_t index : *indices)
                    barriers.require(used[index].texture->image(), ImageUse::Sampled);
        }
        barriers.require(window.images[imageIndex], ImageUse::Presented);
        barriers.flush();
    }
} // namespace vkBasalt
