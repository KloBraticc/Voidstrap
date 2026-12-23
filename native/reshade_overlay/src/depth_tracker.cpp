#include "depth_tracker.hpp"

#include <algorithm>
#include <cmath>

#include "format.hpp"
#include "logger.hpp"

namespace vkBasalt
{
    namespace
    {
        uint64_t layoutKey(VkFormat format, VkSampleCountFlagBits samples)
        {
            return (static_cast<uint64_t>(format) << 8) | static_cast<uint64_t>(samples);
        }

        double sceneScore(VkExtent2D extent, VkExtent2D screen)
        {
            double score = static_cast<double>(extent.width) * extent.height;
            if (screen.width == 0 || screen.height == 0)
                return score;
            const double screenAspect = static_cast<double>(screen.width) / screen.height;
            const double aspect       = static_cast<double>(extent.width) / extent.height;
            if (std::abs(aspect - screenAspect) / screenAspect < 0.05)
                score += 1e12;
            if (extent.width == screen.width && extent.height == screen.height)
                score += 1e13;
            return score;
        }
    } // namespace

    DepthTracker::DepthTracker(LogicalDevice* pLogicalDevice) : pLogicalDevice(pLogicalDevice)
    {
    }

    DepthTracker::~DepthTracker()
    {
        for (const auto& [image, tracked] : images)
            if (tracked.source.view != VK_NULL_HANDLE)
                pLogicalDevice->vkd.DestroyImageView(pLogicalDevice->device, tracked.source.view, nullptr);
    }

    bool DepthTracker::prepareImage(VkImageCreateInfo& info) const
    {
        if (!isDepthFormat(info.format) || info.imageType != VK_IMAGE_TYPE_2D || info.arrayLayers != 1
            || !(info.usage & VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT))
            return false;

        const VkImageUsageFlags usage = (info.usage | VK_IMAGE_USAGE_SAMPLED_BIT) & ~VK_IMAGE_USAGE_TRANSIENT_ATTACHMENT_BIT;

        VkImageFormatProperties supported = {};
        if (pLogicalDevice->vki.GetPhysicalDeviceImageFormatProperties(
                pLogicalDevice->physicalDevice, info.format, info.imageType, info.tiling, usage, info.flags, &supported)
                != VK_SUCCESS
            || !(supported.sampleCounts & info.samples) || supported.maxExtent.width < info.extent.width
            || supported.maxExtent.height < info.extent.height)
            return false;

        info.usage = usage;
        return true;
    }

    void DepthTracker::imageCreated(VkImage image, const VkImageCreateInfo& info)
    {
        TrackedImage tracked;
        tracked.source.image   = image;
        tracked.source.format  = info.format;
        tracked.source.extent  = {info.extent.width, info.extent.height};
        tracked.source.samples = info.samples;

        std::unique_lock lock(mutex);
        tracked.order     = ++imagesSeen;
        const auto layout = lastLayouts.find(layoutKey(info.format, info.samples));
        if (layout != lastLayouts.end())
            tracked.source.layout = layout->second;
        images[image] = tracked;
    }

    void DepthTracker::imageBound(VkImage image, VkDeviceMemory memory)
    {
        std::unique_lock lock(mutex);
        const auto       tracked = images.find(image);
        if (tracked == images.end() || tracked->second.source.view != VK_NULL_HANDLE)
            return;

        VkImageViewCreateInfo info       = {};
        info.sType                       = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        info.image                       = image;
        info.viewType                    = VK_IMAGE_VIEW_TYPE_2D;
        info.format                      = tracked->second.source.format;
        info.subresourceRange.aspectMask = VK_IMAGE_ASPECT_DEPTH_BIT;
        info.subresourceRange.levelCount = 1;
        info.subresourceRange.layerCount = 1;

        VkImageView view = VK_NULL_HANDLE;
        if (pLogicalDevice->vkd.CreateImageView(pLogicalDevice->device, &info, nullptr, &view) != VK_SUCCESS)
            return;
        tracked->second.source.view = view;
        tracked->second.memory      = memory;
    }

    bool DepthTracker::isTracked(VkImage image) const
    {
        std::shared_lock lock(mutex);
        return images.find(image) != images.end();
    }

    void DepthTracker::waitForSubmissions(VkImage image)
    {
        for (const Submission& submission : submissions)
            if (submission.image == image)
                pLogicalDevice->waitForFence(submission.fence);
        std::erase_if(submissions, [image](const Submission& submission) { return submission.image == image; });
    }

    void DepthTracker::stopReading(VkImage image)
    {
        waitForSubmissions(image);
        std::unique_lock lock(mutex);
        const auto       tracked = images.find(image);
        if (tracked == images.end())
            return;
        if (tracked->second.source.view != VK_NULL_HANDLE)
            pLogicalDevice->vkd.DestroyImageView(pLogicalDevice->device, tracked->second.source.view, nullptr);
        tracked->second.source.view = VK_NULL_HANDLE;
        tracked->second.memory      = VK_NULL_HANDLE;
    }

    void DepthTracker::releaseImage(VkImage image)
    {
        if (!isTracked(image))
            return;

        auto submissionLock = lockSubmissions();
        stopReading(image);
        std::unique_lock lock(mutex);
        images.erase(image);
        std::erase_if(views, [image](const auto& entry) { return entry.second == image; });
        std::erase_if(framebuffers, [image](const auto& entry) { return entry.second == image; });
    }

    void DepthTracker::releaseMemory(VkDeviceMemory memory)
    {
        std::vector<VkImage> bound;
        {
            std::shared_lock lock(mutex);
            for (const auto& [image, tracked] : images)
                if (tracked.memory == memory)
                    bound.push_back(image);
        }
        if (bound.empty())
            return;

        auto submissionLock = lockSubmissions();
        for (VkImage image : bound)
            stopReading(image);
    }

    void DepthTracker::viewCreated(VkImageView view, VkImage image)
    {
        if (!isTracked(image))
            return;
        std::unique_lock lock(mutex);
        views[view] = image;
    }

    void DepthTracker::viewDestroyed(VkImageView view)
    {
        {
            std::shared_lock lock(mutex);
            if (views.find(view) == views.end())
                return;
        }
        std::unique_lock lock(mutex);
        views.erase(view);
    }

    void DepthTracker::renderPassCreated(
        VkRenderPass renderPass, uint32_t depthAttachment, VkFormat format, VkSampleCountFlagBits samples, VkImageLayout finalLayout)
    {
        std::unique_lock lock(mutex);
        renderPasses[renderPass]                = {depthAttachment, finalLayout};
        lastLayouts[layoutKey(format, samples)] = finalLayout;
        for (auto& [image, tracked] : images)
            if (framebuffers.empty() && tracked.source.format == format && tracked.source.samples == samples)
                tracked.source.layout = finalLayout;
    }

    void DepthTracker::renderPassDestroyed(VkRenderPass renderPass)
    {
        std::unique_lock lock(mutex);
        renderPasses.erase(renderPass);
    }

    void DepthTracker::framebufferCreated(VkFramebuffer framebuffer, const VkFramebufferCreateInfo& info)
    {
        if (info.flags & VK_FRAMEBUFFER_CREATE_IMAGELESS_BIT)
            return;
        std::unique_lock lock(mutex);
        const auto       renderPass = renderPasses.find(info.renderPass);
        if (renderPass == renderPasses.end() || renderPass->second.index >= info.attachmentCount)
            return;
        const auto view = views.find(info.pAttachments[renderPass->second.index]);
        if (view != views.end())
            framebuffers[framebuffer] = view->second;
    }

    void DepthTracker::framebufferDestroyed(VkFramebuffer framebuffer)
    {
        std::unique_lock lock(mutex);
        framebuffers.erase(framebuffer);
    }

    void DepthTracker::setLayout(VkImage image, VkImageLayout layout)
    {
        std::unique_lock lock(mutex);
        const auto       tracked = images.find(image);
        if (tracked != images.end() && layout != VK_IMAGE_LAYOUT_UNDEFINED)
            tracked->second.source.layout = layout;
    }

    void DepthTracker::renderPassBegun(const VkRenderPassBeginInfo& info)
    {
        VkImage       image  = VK_NULL_HANDLE;
        VkImageLayout layout = VK_IMAGE_LAYOUT_UNDEFINED;
        {
            std::shared_lock lock(mutex);
            const auto       renderPass = renderPasses.find(info.renderPass);
            if (renderPass == renderPasses.end())
                return;

            const auto framebuffer = framebuffers.find(info.framebuffer);
            if (framebuffer != framebuffers.end())
                image = framebuffer->second;
            for (auto next = static_cast<const VkBaseInStructure*>(info.pNext); next != nullptr && image == VK_NULL_HANDLE; next = next->pNext)
            {
                if (next->sType != VK_STRUCTURE_TYPE_RENDER_PASS_ATTACHMENT_BEGIN_INFO)
                    continue;
                const auto* attachments = reinterpret_cast<const VkRenderPassAttachmentBeginInfo*>(next);
                if (renderPass->second.index >= attachments->attachmentCount)
                    break;
                const auto view = views.find(attachments->pAttachments[renderPass->second.index]);
                if (view != views.end())
                    image = view->second;
            }

            const auto tracked = images.find(image);
            layout             = renderPass->second.finalLayout;
            if (tracked == images.end() || tracked->second.source.layout == layout)
                return;
        }
        setLayout(image, layout);
    }

    void DepthTracker::renderingBegun(const VkRenderingInfo& info)
    {
        if (info.pDepthAttachment == nullptr || info.pDepthAttachment->imageView == VK_NULL_HANDLE)
            return;

        VkImage image = VK_NULL_HANDLE;
        {
            std::shared_lock lock(mutex);
            const auto       view = views.find(info.pDepthAttachment->imageView);
            if (view == views.end())
                return;
            image              = view->second;
            const auto tracked = images.find(image);
            if (tracked == images.end() || tracked->second.source.layout == info.pDepthAttachment->imageLayout)
                return;
        }
        setLayout(image, info.pDepthAttachment->imageLayout);
    }

    DepthSource DepthTracker::pick(VkExtent2D screen) const
    {
        std::shared_lock    lock(mutex);
        const TrackedImage* best      = nullptr;
        double              bestScore = 0.0;
        for (const auto& [image, tracked] : images)
        {
            if (tracked.source.view == VK_NULL_HANDLE)
                continue;
            const double score = sceneScore(tracked.source.extent, screen);
            if (best == nullptr || score > bestScore || (score == bestScore && tracked.order > best->order))
            {
                best      = &tracked;
                bestScore = score;
            }
        }
        return best != nullptr ? best->source : DepthSource{};
    }

    void DepthTracker::addSubmission(VkImage image, VkFence fence)
    {
        submissions.push_back({image, fence});
    }

    void DepthTracker::forgetSubmission(VkFence fence)
    {
        std::erase_if(submissions, [fence](const Submission& submission) { return submission.fence == fence; });
    }
} // namespace vkBasalt
