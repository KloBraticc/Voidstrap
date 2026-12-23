#ifndef DEVICE_OBJECTS_HPP_INCLUDED
#define DEVICE_OBJECTS_HPP_INCLUDED

#include <cstdint>
#include <span>
#include <vector>

#include "vulkan_include.hpp"
#include "logical_device.hpp"

namespace vkBasalt
{
    struct ImageDescription
    {
        VkImageType       type      = VK_IMAGE_TYPE_2D;
        VkFormat          format    = VK_FORMAT_UNDEFINED;
        VkExtent3D        extent    = {1, 1, 1};
        uint32_t          mipLevels = 1;
        VkImageUsageFlags usage     = 0;
    };

    struct ImageViewDescription
    {
        VkImage            image      = VK_NULL_HANDLE;
        VkFormat           format     = VK_FORMAT_UNDEFINED;
        VkImageViewType    type       = VK_IMAGE_VIEW_TYPE_2D;
        VkImageAspectFlags aspect     = VK_IMAGE_ASPECT_COLOR_BIT;
        uint32_t           firstLevel = 0;
        uint32_t           levelCount = 1;
        VkImageUsageFlags  usage      = 0;
    };

    struct RenderPassDescription
    {
        std::vector<VkFormat> colorFormats;
        VkAttachmentLoadOp    colorLoad     = VK_ATTACHMENT_LOAD_OP_LOAD;
        VkFormat              stencilFormat = VK_FORMAT_UNDEFINED;
        VkAttachmentLoadOp    stencilLoad   = VK_ATTACHMENT_LOAD_OP_LOAD;
    };

    struct HostBuffer
    {
        VkBuffer buffer = VK_NULL_HANDLE;
        uint8_t* mapped = nullptr;
    };

    class DeviceObjects
    {
    public:
        explicit DeviceObjects(LogicalDevice* pLogicalDevice);
        ~DeviceObjects();

        DeviceObjects(const DeviceObjects&) = delete;
        DeviceObjects& operator=(const DeviceObjects&) = delete;

        LogicalDevice* device() const { return pLogicalDevice; }

        VkImage               createImage(const ImageDescription& description);
        VkImageView           createImageView(const ImageViewDescription& description);
        HostBuffer            createHostBuffer(VkDeviceSize size, VkBufferUsageFlags usage);
        VkSampler             createSampler(const VkSamplerCreateInfo& info);
        VkSampler             createLinearSampler();
        VkShaderModule        createShaderModule(std::span<const uint32_t> code);
        VkRenderPass          createRenderPass(const RenderPassDescription& description);
        VkFramebuffer         createFramebuffer(VkRenderPass renderPass, const std::vector<VkImageView>& attachments, VkExtent2D extent);
        VkDescriptorSetLayout createDescriptorSetLayout(const std::vector<VkDescriptorSetLayoutBinding>& bindings);
        VkDescriptorPool      createDescriptorPool(uint32_t maxSets, const std::vector<VkDescriptorPoolSize>& sizes);
        VkDescriptorSet       allocateDescriptorSet(VkDescriptorPool pool, VkDescriptorSetLayout layout);
        VkPipelineLayout      createPipelineLayout(const std::vector<VkDescriptorSetLayout>& layouts);
        VkPipeline            createGraphicsPipeline(const VkGraphicsPipelineCreateInfo& info);
        VkPipeline            createComputePipeline(const VkComputePipelineCreateInfo& info);
        VkCommandPool         createCommandPool(uint32_t queueFamilyIndex);
        VkCommandBuffer       allocateCommandBuffer(VkCommandPool pool);
        VkSemaphore           createSemaphore();
        VkFence               createFence();
        VkQueryPool           createTimestampQueryPool(uint32_t count);

    private:
        struct Object
        {
            VkObjectType type;
            uint64_t     handle;
        };

        LogicalDevice*              pLogicalDevice;
        std::vector<VkDeviceMemory> memories;
        std::vector<Object>         objects;

        VkDeviceMemory allocateMemory(const VkMemoryRequirements& requirements, VkMemoryPropertyFlags properties);
        void           destroy(const Object& object);

        template<typename Handle>
        Handle keep(VkObjectType type, Handle handle)
        {
            objects.push_back({type, reinterpret_cast<uint64_t>(handle)});
            return handle;
        }
    };

    void writeImageDescriptor(LogicalDevice*  pLogicalDevice,
                              VkDescriptorSet set,
                              uint32_t        binding,
                              VkImageView     view,
                              VkSampler       sampler,
                              VkImageLayout   layout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                              VkDescriptorType type  = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER);
} // namespace vkBasalt

#endif // DEVICE_OBJECTS_HPP_INCLUDED
