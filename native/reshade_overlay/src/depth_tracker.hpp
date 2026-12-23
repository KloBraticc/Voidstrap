#ifndef DEPTH_TRACKER_HPP_INCLUDED
#define DEPTH_TRACKER_HPP_INCLUDED

#include <atomic>
#include <cstdint>
#include <map>
#include <mutex>
#include <shared_mutex>
#include <unordered_map>
#include <vector>

#include "vulkan_include.hpp"
#include "logical_device.hpp"

namespace vkBasalt
{
    struct DepthSource
    {
        VkImage               image   = VK_NULL_HANDLE;
        VkImageView           view    = VK_NULL_HANDLE;
        VkFormat              format  = VK_FORMAT_UNDEFINED;
        VkExtent2D            extent  = {0, 0};
        VkSampleCountFlagBits samples = VK_SAMPLE_COUNT_1_BIT;
        VkImageLayout         layout  = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
    };

    class DepthTracker
    {
    public:
        explicit DepthTracker(LogicalDevice* pLogicalDevice);
        ~DepthTracker();

        bool prepareImage(VkImageCreateInfo& info) const;
        void imageCreated(VkImage image, const VkImageCreateInfo& info);
        void imageBound(VkImage image, VkDeviceMemory memory);
        void releaseImage(VkImage image);
        void releaseMemory(VkDeviceMemory memory);

        void viewCreated(VkImageView view, VkImage image);
        void viewDestroyed(VkImageView view);
        void renderPassCreated(VkRenderPass renderPass, uint32_t depthAttachment, VkFormat format, VkSampleCountFlagBits samples, VkImageLayout finalLayout);
        void renderPassDestroyed(VkRenderPass renderPass);
        void framebufferCreated(VkFramebuffer framebuffer, const VkFramebufferCreateInfo& info);
        void framebufferDestroyed(VkFramebuffer framebuffer);
        void renderPassBegun(const VkRenderPassBeginInfo& info);
        void renderingBegun(const VkRenderingInfo& info);

        std::unique_lock<std::mutex> lockSubmissions() { return std::unique_lock<std::mutex>(submissionMutex); }
        DepthSource                  pick(VkExtent2D screen) const;
        void                         addSubmission(VkImage image, VkFence fence);
        void                         forgetSubmission(VkFence fence);

    private:
        struct TrackedImage
        {
            DepthSource    source;
            VkDeviceMemory memory = VK_NULL_HANDLE;
            uint64_t       order  = 0;
        };

        struct DepthAttachment
        {
            uint32_t      index;
            VkImageLayout finalLayout;
        };

        struct Submission
        {
            VkImage image;
            VkFence fence;
        };

        LogicalDevice*            pLogicalDevice;
        mutable std::shared_mutex mutex;
        std::mutex                submissionMutex;
        uint64_t                  imagesSeen = 0;

        std::unordered_map<VkImage, TrackedImage>         images;
        std::unordered_map<VkImageView, VkImage>          views;
        std::unordered_map<VkRenderPass, DepthAttachment> renderPasses;
        std::unordered_map<VkFramebuffer, VkImage>        framebuffers;
        std::map<uint64_t, VkImageLayout>                 lastLayouts;
        std::vector<Submission>                           submissions;

        bool isTracked(VkImage image) const;
        void waitForSubmissions(VkImage image);
        void stopReading(VkImage image);
        void setLayout(VkImage image, VkImageLayout layout);
    };
} // namespace vkBasalt

#endif // DEPTH_TRACKER_HPP_INCLUDED
