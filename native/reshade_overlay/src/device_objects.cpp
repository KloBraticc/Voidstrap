#include "device_objects.hpp"

#include "format.hpp"

namespace vkBasalt
{
    DeviceObjects::DeviceObjects(LogicalDevice* pLogicalDevice) : pLogicalDevice(pLogicalDevice)
    {
    }

    DeviceObjects::~DeviceObjects()
    {
        for (auto object = objects.rbegin(); object != objects.rend(); ++object)
            destroy(*object);
        for (VkDeviceMemory memory : memories)
            pLogicalDevice->vkd.FreeMemory(pLogicalDevice->device, memory, nullptr);
    }

    void DeviceObjects::destroy(const Object& object)
    {
        const auto&    vkd    = pLogicalDevice->vkd;
        const VkDevice device = pLogicalDevice->device;
        switch (object.type)
        {
            case VK_OBJECT_TYPE_IMAGE: vkd.DestroyImage(device, reinterpret_cast<VkImage>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_IMAGE_VIEW: vkd.DestroyImageView(device, reinterpret_cast<VkImageView>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_BUFFER: vkd.DestroyBuffer(device, reinterpret_cast<VkBuffer>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_SAMPLER: vkd.DestroySampler(device, reinterpret_cast<VkSampler>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_SHADER_MODULE:
                vkd.DestroyShaderModule(device, reinterpret_cast<VkShaderModule>(object.handle), nullptr);
                break;
            case VK_OBJECT_TYPE_RENDER_PASS: vkd.DestroyRenderPass(device, reinterpret_cast<VkRenderPass>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_FRAMEBUFFER:
                vkd.DestroyFramebuffer(device, reinterpret_cast<VkFramebuffer>(object.handle), nullptr);
                break;
            case VK_OBJECT_TYPE_DESCRIPTOR_SET_LAYOUT:
                vkd.DestroyDescriptorSetLayout(device, reinterpret_cast<VkDescriptorSetLayout>(object.handle), nullptr);
                break;
            case VK_OBJECT_TYPE_DESCRIPTOR_POOL:
                vkd.DestroyDescriptorPool(device, reinterpret_cast<VkDescriptorPool>(object.handle), nullptr);
                break;
            case VK_OBJECT_TYPE_PIPELINE_LAYOUT:
                vkd.DestroyPipelineLayout(device, reinterpret_cast<VkPipelineLayout>(object.handle), nullptr);
                break;
            case VK_OBJECT_TYPE_PIPELINE: vkd.DestroyPipeline(device, reinterpret_cast<VkPipeline>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_COMMAND_POOL:
                vkd.DestroyCommandPool(device, reinterpret_cast<VkCommandPool>(object.handle), nullptr);
                break;
            case VK_OBJECT_TYPE_SEMAPHORE: vkd.DestroySemaphore(device, reinterpret_cast<VkSemaphore>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_FENCE: vkd.DestroyFence(device, reinterpret_cast<VkFence>(object.handle), nullptr); break;
            case VK_OBJECT_TYPE_QUERY_POOL: vkd.DestroyQueryPool(device, reinterpret_cast<VkQueryPool>(object.handle), nullptr); break;
            default: break;
        }
    }

    VkDeviceMemory DeviceObjects::allocateMemory(const VkMemoryRequirements& requirements, VkMemoryPropertyFlags properties)
    {
        const VkPhysicalDeviceMemoryProperties& available = pLogicalDevice->memoryProperties;

        VkResult result = VK_ERROR_FEATURE_NOT_PRESENT;
        for (uint32_t i = 0; i < available.memoryTypeCount; i++)
        {
            if (!(requirements.memoryTypeBits & (1u << i)) || (available.memoryTypes[i].propertyFlags & properties) != properties)
                continue;

            VkMemoryAllocateInfo info = {};
            info.sType                = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
            info.allocationSize       = requirements.size;
            info.memoryTypeIndex      = i;

            VkDeviceMemory memory = VK_NULL_HANDLE;
            result                = pLogicalDevice->vkd.AllocateMemory(pLogicalDevice->device, &info, nullptr, &memory);
            if (result == VK_SUCCESS)
            {
                memories.push_back(memory);
                return memory;
            }
        }
        throw VulkanError("Allocating graphics memory", result);
    }

    VkImage DeviceObjects::createImage(const ImageDescription& description)
    {
        const VkFormat formats[] = {convertToUNORM(description.format), convertToSRGB(description.format)};
        const bool     twoFormats = formats[0] != formats[1];

        VkImageFormatListCreateInfo formatList = {};
        formatList.sType                       = VK_STRUCTURE_TYPE_IMAGE_FORMAT_LIST_CREATE_INFO;
        formatList.viewFormatCount             = 2;
        formatList.pViewFormats                = formats;

        VkImageCreateInfo info = {};
        info.sType             = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
        info.pNext             = twoFormats && pLogicalDevice->supportsImageFormatList ? &formatList : nullptr;
        info.flags             = twoFormats ? VK_IMAGE_CREATE_MUTABLE_FORMAT_BIT : 0;
        info.imageType         = description.type;
        info.format            = description.format;
        info.extent            = description.extent;
        info.mipLevels         = description.mipLevels;
        info.arrayLayers       = 1;
        info.samples           = VK_SAMPLE_COUNT_1_BIT;
        info.tiling            = VK_IMAGE_TILING_OPTIMAL;
        info.usage             = description.usage;
        info.sharingMode       = VK_SHARING_MODE_EXCLUSIVE;
        info.initialLayout     = VK_IMAGE_LAYOUT_UNDEFINED;

        VkImage image = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateImage(pLogicalDevice->device, &info, nullptr, &image), "Creating an image");
        keep(VK_OBJECT_TYPE_IMAGE, image);

        VkMemoryRequirements requirements;
        pLogicalDevice->vkd.GetImageMemoryRequirements(pLogicalDevice->device, image, &requirements);
        VkDeviceMemory memory = allocateMemory(requirements, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        checkVulkan(pLogicalDevice->vkd.BindImageMemory(pLogicalDevice->device, image, memory, 0), "Binding image memory");
        return image;
    }

    VkImageView DeviceObjects::createImageView(const ImageViewDescription& description)
    {
        VkImageViewUsageCreateInfo usage = {};
        usage.sType                      = VK_STRUCTURE_TYPE_IMAGE_VIEW_USAGE_CREATE_INFO;
        usage.usage                      = description.usage;

        VkImageViewCreateInfo info       = {};
        info.sType                       = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        info.pNext                       = description.usage != 0 && pLogicalDevice->supportsImageViewUsage ? &usage : nullptr;
        info.image                       = description.image;
        info.viewType                    = description.type;
        info.format                      = description.format;
        info.subresourceRange.aspectMask = description.aspect;
        info.subresourceRange.baseMipLevel = description.firstLevel;
        info.subresourceRange.levelCount   = description.levelCount;
        info.subresourceRange.layerCount   = 1;

        VkImageView view = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateImageView(pLogicalDevice->device, &info, nullptr, &view), "Creating an image view");
        return keep(VK_OBJECT_TYPE_IMAGE_VIEW, view);
    }

    HostBuffer DeviceObjects::createHostBuffer(VkDeviceSize size, VkBufferUsageFlags usage)
    {
        VkBufferCreateInfo info = {};
        info.sType              = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
        info.size               = size;
        info.usage              = usage;
        info.sharingMode        = VK_SHARING_MODE_EXCLUSIVE;

        HostBuffer result;
        checkVulkan(pLogicalDevice->vkd.CreateBuffer(pLogicalDevice->device, &info, nullptr, &result.buffer), "Creating a buffer");
        keep(VK_OBJECT_TYPE_BUFFER, result.buffer);

        VkMemoryRequirements requirements;
        pLogicalDevice->vkd.GetBufferMemoryRequirements(pLogicalDevice->device, result.buffer, &requirements);
        VkDeviceMemory memory = allocateMemory(requirements, VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT);
        checkVulkan(pLogicalDevice->vkd.BindBufferMemory(pLogicalDevice->device, result.buffer, memory, 0), "Binding buffer memory");

        void* mapped = nullptr;
        checkVulkan(pLogicalDevice->vkd.MapMemory(pLogicalDevice->device, memory, 0, VK_WHOLE_SIZE, 0, &mapped), "Mapping buffer memory");
        result.mapped = static_cast<uint8_t*>(mapped);
        return result;
    }

    VkSampler DeviceObjects::createSampler(const VkSamplerCreateInfo& info)
    {
        VkSampler sampler = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateSampler(pLogicalDevice->device, &info, nullptr, &sampler), "Creating a sampler");
        return keep(VK_OBJECT_TYPE_SAMPLER, sampler);
    }

    VkSampler DeviceObjects::createLinearSampler()
    {
        VkSamplerCreateInfo info = {};
        info.sType               = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
        info.magFilter           = VK_FILTER_LINEAR;
        info.minFilter           = VK_FILTER_LINEAR;
        info.mipmapMode          = VK_SAMPLER_MIPMAP_MODE_LINEAR;
        info.addressModeU        = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        info.addressModeV        = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        info.addressModeW        = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        info.maxAnisotropy       = 1.0f;
        info.compareOp           = VK_COMPARE_OP_ALWAYS;
        return createSampler(info);
    }

    VkShaderModule DeviceObjects::createShaderModule(std::span<const uint32_t> code)
    {
        VkShaderModuleCreateInfo info = {};
        info.sType                    = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;
        info.codeSize                 = code.size() * sizeof(uint32_t);
        info.pCode                    = code.data();

        VkShaderModule module = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateShaderModule(pLogicalDevice->device, &info, nullptr, &module), "Creating a shader module");
        return keep(VK_OBJECT_TYPE_SHADER_MODULE, module);
    }

    VkRenderPass DeviceObjects::createRenderPass(const RenderPassDescription& description)
    {
        std::vector<VkAttachmentDescription> attachments;
        std::vector<VkAttachmentReference>   colorReferences;
        for (VkFormat format : description.colorFormats)
        {
            VkAttachmentDescription attachment = {};
            attachment.format                  = format;
            attachment.samples                 = VK_SAMPLE_COUNT_1_BIT;
            attachment.loadOp                  = description.colorLoad;
            attachment.storeOp                 = VK_ATTACHMENT_STORE_OP_STORE;
            attachment.stencilLoadOp           = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
            attachment.stencilStoreOp          = VK_ATTACHMENT_STORE_OP_DONT_CARE;
            attachment.initialLayout           = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
            attachment.finalLayout             = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
            colorReferences.push_back({static_cast<uint32_t>(attachments.size()), VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL});
            attachments.push_back(attachment);
        }

        VkAttachmentReference stencilReference = {static_cast<uint32_t>(attachments.size()), VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL};
        const bool            hasStencil       = description.stencilFormat != VK_FORMAT_UNDEFINED;
        if (hasStencil)
        {
            VkAttachmentDescription attachment = {};
            attachment.format                  = description.stencilFormat;
            attachment.samples                 = VK_SAMPLE_COUNT_1_BIT;
            attachment.loadOp                  = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
            attachment.storeOp                 = VK_ATTACHMENT_STORE_OP_DONT_CARE;
            attachment.stencilLoadOp           = description.stencilLoad;
            attachment.stencilStoreOp          = VK_ATTACHMENT_STORE_OP_STORE;
            attachment.initialLayout           = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
            attachment.finalLayout             = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
            attachments.push_back(attachment);
        }

        VkSubpassDescription subpass    = {};
        subpass.pipelineBindPoint       = VK_PIPELINE_BIND_POINT_GRAPHICS;
        subpass.colorAttachmentCount    = static_cast<uint32_t>(colorReferences.size());
        subpass.pColorAttachments       = colorReferences.data();
        subpass.pDepthStencilAttachment = hasStencil ? &stencilReference : nullptr;

        VkRenderPassCreateInfo info = {};
        info.sType                  = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
        info.attachmentCount        = static_cast<uint32_t>(attachments.size());
        info.pAttachments           = attachments.data();
        info.subpassCount           = 1;
        info.pSubpasses             = &subpass;

        VkRenderPass renderPass = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateRenderPass(pLogicalDevice->device, &info, nullptr, &renderPass), "Creating a render pass");
        return keep(VK_OBJECT_TYPE_RENDER_PASS, renderPass);
    }

    VkFramebuffer DeviceObjects::createFramebuffer(VkRenderPass renderPass, const std::vector<VkImageView>& attachments, VkExtent2D extent)
    {
        VkFramebufferCreateInfo info = {};
        info.sType                   = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        info.renderPass              = renderPass;
        info.attachmentCount         = static_cast<uint32_t>(attachments.size());
        info.pAttachments            = attachments.data();
        info.width                   = extent.width;
        info.height                  = extent.height;
        info.layers                  = 1;

        VkFramebuffer framebuffer = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateFramebuffer(pLogicalDevice->device, &info, nullptr, &framebuffer), "Creating a framebuffer");
        return keep(VK_OBJECT_TYPE_FRAMEBUFFER, framebuffer);
    }

    VkDescriptorSetLayout DeviceObjects::createDescriptorSetLayout(const std::vector<VkDescriptorSetLayoutBinding>& bindings)
    {
        VkDescriptorSetLayoutCreateInfo info = {};
        info.sType                           = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        info.bindingCount                    = static_cast<uint32_t>(bindings.size());
        info.pBindings                       = bindings.data();

        VkDescriptorSetLayout layout = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateDescriptorSetLayout(pLogicalDevice->device, &info, nullptr, &layout),
                    "Creating a descriptor set layout");
        return keep(VK_OBJECT_TYPE_DESCRIPTOR_SET_LAYOUT, layout);
    }

    VkDescriptorPool DeviceObjects::createDescriptorPool(uint32_t maxSets, const std::vector<VkDescriptorPoolSize>& sizes)
    {
        VkDescriptorPoolCreateInfo info = {};
        info.sType                      = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
        info.maxSets                    = maxSets;
        info.poolSizeCount              = static_cast<uint32_t>(sizes.size());
        info.pPoolSizes                 = sizes.data();

        VkDescriptorPool pool = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateDescriptorPool(pLogicalDevice->device, &info, nullptr, &pool), "Creating a descriptor pool");
        return keep(VK_OBJECT_TYPE_DESCRIPTOR_POOL, pool);
    }

    VkDescriptorSet DeviceObjects::allocateDescriptorSet(VkDescriptorPool pool, VkDescriptorSetLayout layout)
    {
        VkDescriptorSetAllocateInfo info = {};
        info.sType                       = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
        info.descriptorPool              = pool;
        info.descriptorSetCount          = 1;
        info.pSetLayouts                 = &layout;

        VkDescriptorSet set = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.AllocateDescriptorSets(pLogicalDevice->device, &info, &set), "Allocating a descriptor set");
        return set;
    }

    VkPipelineLayout DeviceObjects::createPipelineLayout(const std::vector<VkDescriptorSetLayout>& layouts)
    {
        VkPipelineLayoutCreateInfo info = {};
        info.sType                      = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        info.setLayoutCount             = static_cast<uint32_t>(layouts.size());
        info.pSetLayouts                = layouts.data();

        VkPipelineLayout layout = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreatePipelineLayout(pLogicalDevice->device, &info, nullptr, &layout), "Creating a pipeline layout");
        return keep(VK_OBJECT_TYPE_PIPELINE_LAYOUT, layout);
    }

    VkPipeline DeviceObjects::createGraphicsPipeline(const VkGraphicsPipelineCreateInfo& info)
    {
        VkPipeline pipeline = VK_NULL_HANDLE;
        VkResult   result   = pLogicalDevice->vkd.CreateGraphicsPipelines(
            pLogicalDevice->device, pLogicalDevice->pipelineCache, 1, &info, nullptr, &pipeline);
        if (pipeline != VK_NULL_HANDLE)
            keep(VK_OBJECT_TYPE_PIPELINE, pipeline);
        checkVulkan(result, "Creating a graphics pipeline");
        return pipeline;
    }

    VkPipeline DeviceObjects::createComputePipeline(const VkComputePipelineCreateInfo& info)
    {
        VkPipeline pipeline = VK_NULL_HANDLE;
        VkResult   result   = pLogicalDevice->vkd.CreateComputePipelines(
            pLogicalDevice->device, pLogicalDevice->pipelineCache, 1, &info, nullptr, &pipeline);
        if (pipeline != VK_NULL_HANDLE)
            keep(VK_OBJECT_TYPE_PIPELINE, pipeline);
        checkVulkan(result, "Creating a compute pipeline");
        return pipeline;
    }

    VkCommandPool DeviceObjects::createCommandPool(uint32_t queueFamilyIndex)
    {
        VkCommandPoolCreateInfo info = {};
        info.sType                   = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
        info.flags                   = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
        info.queueFamilyIndex        = queueFamilyIndex;

        VkCommandPool pool = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateCommandPool(pLogicalDevice->device, &info, nullptr, &pool), "Creating a command pool");
        return keep(VK_OBJECT_TYPE_COMMAND_POOL, pool);
    }

    VkCommandBuffer DeviceObjects::allocateCommandBuffer(VkCommandPool pool)
    {
        VkCommandBufferAllocateInfo info = {};
        info.sType                       = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
        info.commandPool                 = pool;
        info.level                       = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        info.commandBufferCount          = 1;

        VkCommandBuffer commandBuffer = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.AllocateCommandBuffers(pLogicalDevice->device, &info, &commandBuffer), "Allocating a command buffer");
        initializeDispatchTable(commandBuffer, pLogicalDevice->device);
        return commandBuffer;
    }

    VkSemaphore DeviceObjects::createSemaphore()
    {
        VkSemaphoreCreateInfo info = {};
        info.sType                 = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;

        VkSemaphore semaphore = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateSemaphore(pLogicalDevice->device, &info, nullptr, &semaphore), "Creating a semaphore");
        return keep(VK_OBJECT_TYPE_SEMAPHORE, semaphore);
    }

    VkFence DeviceObjects::createFence()
    {
        VkFenceCreateInfo info = {};
        info.sType             = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;

        VkFence fence = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateFence(pLogicalDevice->device, &info, nullptr, &fence), "Creating a fence");
        return keep(VK_OBJECT_TYPE_FENCE, fence);
    }

    VkQueryPool DeviceObjects::createTimestampQueryPool(uint32_t count)
    {
        VkQueryPoolCreateInfo info = {};
        info.sType                 = VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO;
        info.queryType             = VK_QUERY_TYPE_TIMESTAMP;
        info.queryCount            = count;

        VkQueryPool pool = VK_NULL_HANDLE;
        checkVulkan(pLogicalDevice->vkd.CreateQueryPool(pLogicalDevice->device, &info, nullptr, &pool), "Creating a query pool");
        return keep(VK_OBJECT_TYPE_QUERY_POOL, pool);
    }

    void writeImageDescriptor(LogicalDevice*   pLogicalDevice,
                              VkDescriptorSet  set,
                              uint32_t         binding,
                              VkImageView      view,
                              VkSampler        sampler,
                              VkImageLayout    layout,
                              VkDescriptorType type)
    {
        VkDescriptorImageInfo image = {sampler, view, layout};

        VkWriteDescriptorSet write = {};
        write.sType                = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
        write.dstSet               = set;
        write.dstBinding           = binding;
        write.descriptorCount      = 1;
        write.descriptorType       = type;
        write.pImageInfo           = &image;
        pLogicalDevice->vkd.UpdateDescriptorSets(pLogicalDevice->device, 1, &write, 0, nullptr);
    }
} // namespace vkBasalt
