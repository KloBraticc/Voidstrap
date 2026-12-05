#include "depth_resolve.hpp"
#include "descriptor_set.hpp"
#include "framebuffer.hpp"
#include "graphics_pipeline.hpp"
#include "image.hpp"
#include "image_view.hpp"
#include "sampler.hpp"
#include "shader.hpp"
#include "shader_sources.hpp"
#include "util.hpp"

#include <cstddef>
#include <cstdlib>

namespace vkBasalt
{
    DepthResolver::DepthResolver(LogicalDevice* pLogicalDevice, VkImageView depthView, VkExtent2D extent, bool multisampled)
        : pLogicalDevice(pLogicalDevice), inputView(depthView), extent(extent)
    {
        outputImage = createImages(pLogicalDevice, 1, {extent.width, extent.height, 1}, VK_FORMAT_R32_SFLOAT,
                                   VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT,
                                   VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, outputMemory)[0];
        outputView = createImageViews(pLogicalDevice, VK_FORMAT_R32_SFLOAT, {outputImage})[0];
        sampler = createSampler(pLogicalDevice);

        VkDescriptorSetLayoutBinding binding = {};
        binding.binding = 0;
        binding.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
        binding.descriptorCount = 1;
        binding.stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT;
        VkDescriptorSetLayoutCreateInfo layoutInfo = {};
        layoutInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        layoutInfo.bindingCount = 1;
        layoutInfo.pBindings = &binding;
        ASSERT_VULKAN(pLogicalDevice->vkd.CreateDescriptorSetLayout(pLogicalDevice->device, &layoutInfo, nullptr, &setLayout));

        pool = createDescriptorPool(pLogicalDevice, {{VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1}});
        VkDescriptorSetAllocateInfo allocInfo = {};
        allocInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
        allocInfo.descriptorPool = pool;
        allocInfo.descriptorSetCount = 1;
        allocInfo.pSetLayouts = &setLayout;
        ASSERT_VULKAN(pLogicalDevice->vkd.AllocateDescriptorSets(pLogicalDevice->device, &allocInfo, &set));

        VkDescriptorImageInfo imageInfo = {};
        imageInfo.sampler = sampler;
        imageInfo.imageView = inputView;
        imageInfo.imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
        VkWriteDescriptorSet write = {};
        write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
        write.dstSet = set;
        write.dstBinding = 0;
        write.descriptorCount = 1;
        write.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
        write.pImageInfo = &imageInfo;
        pLogicalDevice->vkd.UpdateDescriptorSets(pLogicalDevice->device, 1, &write, 0, nullptr);

        VkAttachmentDescription attachment = {};
        attachment.format = VK_FORMAT_R32_SFLOAT;
        attachment.samples = VK_SAMPLE_COUNT_1_BIT;
        attachment.loadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        attachment.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        attachment.stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        attachment.stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        attachment.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        attachment.finalLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
        VkAttachmentReference reference = {0, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL};
        VkSubpassDescription subpass = {};
        subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
        subpass.colorAttachmentCount = 1;
        subpass.pColorAttachments = &reference;
        VkSubpassDependency dependencies[2] = {};
        dependencies[0].srcSubpass = VK_SUBPASS_EXTERNAL;
        dependencies[0].dstSubpass = 0;
        dependencies[0].srcStageMask = VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
        dependencies[0].dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT | VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        dependencies[0].srcAccessMask = VK_ACCESS_MEMORY_WRITE_BIT;
        dependencies[0].dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT | VK_ACCESS_SHADER_READ_BIT;
        dependencies[1].srcSubpass = 0;
        dependencies[1].dstSubpass = VK_SUBPASS_EXTERNAL;
        dependencies[1].srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
        dependencies[1].dstStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        dependencies[1].srcAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
        dependencies[1].dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
        VkRenderPassCreateInfo renderPassInfo = {};
        renderPassInfo.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
        renderPassInfo.attachmentCount = 1;
        renderPassInfo.pAttachments = &attachment;
        renderPassInfo.subpassCount = 1;
        renderPassInfo.pSubpasses = &subpass;
        renderPassInfo.dependencyCount = 2;
        renderPassInfo.pDependencies = dependencies;
        ASSERT_VULKAN(pLogicalDevice->vkd.CreateRenderPass(pLogicalDevice->device, &renderPassInfo, nullptr, &renderPass));

        framebuffer = createFramebuffers(pLogicalDevice, renderPass, extent, {{outputView}})[0];
        layout = createGraphicsPipelineLayout(pLogicalDevice, {setLayout});
        createShaderModule(pLogicalDevice, full_screen_triangle_vert, &vertexModule);
        createShaderModule(pLogicalDevice, multisampled ? depth_resolve_ms_frag : depth_resolve_ss_frag, &fragmentModule);

        // VOIDSTRAP_RESHADE_DEPTH_FLIP=0 turns the flip off for games that store
        // depth upright, VOIDSTRAP_RESHADE_DEPTH_CONVERT=0 keeps the raw values,
        // and VOIDSTRAP_RESHADE_DEPTH_NEAR sets the game's near plane.
        struct Constants
        {
            VkBool32 flip;
            VkBool32 convert;
            float    nearPlane;
            float    farPlane;
        } constants = {VK_TRUE, VK_TRUE, 0.1f, 1000.0f};
        if (const char* flipSetting = std::getenv("VOIDSTRAP_RESHADE_DEPTH_FLIP"); flipSetting && flipSetting[0] == '0')
            constants.flip = VK_FALSE;
        if (const char* convertSetting = std::getenv("VOIDSTRAP_RESHADE_DEPTH_CONVERT"); convertSetting && convertSetting[0] == '0')
            constants.convert = VK_FALSE;
        if (const char* nearSetting = std::getenv("VOIDSTRAP_RESHADE_DEPTH_NEAR"))
        {
            float value = std::strtof(nearSetting, nullptr);
            if (value > 0.0f)
                constants.nearPlane = value;
        }
        VkSpecializationMapEntry entries[4] = {
            {0, offsetof(Constants, flip), sizeof(VkBool32)},
            {1, offsetof(Constants, convert), sizeof(VkBool32)},
            {2, offsetof(Constants, nearPlane), sizeof(float)},
            {3, offsetof(Constants, farPlane), sizeof(float)},
        };
        VkSpecializationInfo specialization = {4, entries, sizeof(Constants), &constants};
        pipeline = createGraphicsPipeline(pLogicalDevice, vertexModule, nullptr, "main", fragmentModule, &specialization, "main", extent, renderPass, layout);
    }

    DepthResolver::~DepthResolver()
    {
        auto& vkd = pLogicalDevice->vkd;
        VkDevice device = pLogicalDevice->device;
        vkd.DestroyPipeline(device, pipeline, nullptr);
        vkd.DestroyPipelineLayout(device, layout, nullptr);
        vkd.DestroyShaderModule(device, vertexModule, nullptr);
        vkd.DestroyShaderModule(device, fragmentModule, nullptr);
        vkd.DestroyFramebuffer(device, framebuffer, nullptr);
        vkd.DestroyRenderPass(device, renderPass, nullptr);
        vkd.DestroyDescriptorPool(device, pool, nullptr);
        vkd.DestroyDescriptorSetLayout(device, setLayout, nullptr);
        vkd.DestroySampler(device, sampler, nullptr);
        vkd.DestroyImageView(device, outputView, nullptr);
        vkd.DestroyImage(device, outputImage, nullptr);
        vkd.FreeMemory(device, outputMemory, nullptr);
    }

    void DepthResolver::record(VkCommandBuffer commandBuffer)
    {
        VkRenderPassBeginInfo begin = {};
        begin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
        begin.renderPass = renderPass;
        begin.framebuffer = framebuffer;
        begin.renderArea.extent = extent;
        pLogicalDevice->vkd.CmdBeginRenderPass(commandBuffer, &begin, VK_SUBPASS_CONTENTS_INLINE);
        pLogicalDevice->vkd.CmdBindPipeline(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline);
        pLogicalDevice->vkd.CmdBindDescriptorSets(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, layout, 0, 1, &set, 0, nullptr);
        pLogicalDevice->vkd.CmdDraw(commandBuffer, 3, 1, 0, 0);
        pLogicalDevice->vkd.CmdEndRenderPass(commandBuffer);
    }
}
