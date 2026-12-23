#include "graphics_pipeline.hpp"

namespace vkBasalt
{
    VkPipelineColorBlendAttachmentState overwriteColors()
    {
        VkPipelineColorBlendAttachmentState attachment = {};
        attachment.colorWriteMask = VK_COLOR_COMPONENT_R_BIT | VK_COLOR_COMPONENT_G_BIT | VK_COLOR_COMPONENT_B_BIT | VK_COLOR_COMPONENT_A_BIT;
        return attachment;
    }

    VkPipeline createDrawPipeline(DeviceObjects& objects, const DrawPipeline& description)
    {
        VkPipelineShaderStageCreateInfo stages[2] = {};
        stages[0].sType                           = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        stages[0].stage                           = VK_SHADER_STAGE_VERTEX_BIT;
        stages[0].module                          = description.vertexModule;
        stages[0].pName                           = description.vertexEntry.c_str();
        stages[0].pSpecializationInfo             = description.specialization;
        stages[1].sType                           = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        stages[1].stage                           = VK_SHADER_STAGE_FRAGMENT_BIT;
        stages[1].module                          = description.fragmentModule;
        stages[1].pName                           = description.fragmentEntry.c_str();
        stages[1].pSpecializationInfo             = description.specialization;

        VkPipelineVertexInputStateCreateInfo vertexInput = {};
        vertexInput.sType                                = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;

        VkPipelineInputAssemblyStateCreateInfo inputAssembly = {};
        inputAssembly.sType                                  = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
        inputAssembly.topology                               = description.topology;

        const VkViewport viewport = {
            0.0f, 0.0f, static_cast<float>(description.extent.width), static_cast<float>(description.extent.height), 0.0f, 1.0f};
        const VkRect2D scissor = {{0, 0}, description.extent};

        VkPipelineViewportStateCreateInfo viewportState = {};
        viewportState.sType                             = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
        viewportState.viewportCount                     = 1;
        viewportState.pViewports                        = &viewport;
        viewportState.scissorCount                      = 1;
        viewportState.pScissors                         = &scissor;

        VkPipelineRasterizationStateCreateInfo rasterization = {};
        rasterization.sType                                  = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
        rasterization.polygonMode                            = VK_POLYGON_MODE_FILL;
        rasterization.cullMode                               = VK_CULL_MODE_NONE;
        rasterization.frontFace                              = VK_FRONT_FACE_COUNTER_CLOCKWISE;
        rasterization.lineWidth                              = 1.0f;

        VkPipelineMultisampleStateCreateInfo multisample = {};
        multisample.sType                                = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
        multisample.rasterizationSamples                 = VK_SAMPLE_COUNT_1_BIT;

        const std::vector<VkPipelineColorBlendAttachmentState> blending =
            description.blending.empty() ? std::vector<VkPipelineColorBlendAttachmentState>{overwriteColors()} : description.blending;

        VkPipelineColorBlendStateCreateInfo blend = {};
        blend.sType                               = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
        blend.attachmentCount                     = static_cast<uint32_t>(blending.size());
        blend.pAttachments                        = blending.data();

        VkPipelineDepthStencilStateCreateInfo stencil = description.stencil;
        stencil.sType                                 = VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO;
        stencil.depthCompareOp                        = VK_COMPARE_OP_ALWAYS;

        VkGraphicsPipelineCreateInfo info = {};
        info.sType                        = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
        info.stageCount                   = 2;
        info.pStages                      = stages;
        info.pVertexInputState            = &vertexInput;
        info.pInputAssemblyState          = &inputAssembly;
        info.pViewportState               = &viewportState;
        info.pRasterizationState          = &rasterization;
        info.pMultisampleState            = &multisample;
        info.pDepthStencilState           = &stencil;
        info.pColorBlendState             = &blend;
        info.layout                       = description.layout;
        info.renderPass                   = description.renderPass;
        info.basePipelineIndex            = -1;
        return objects.createGraphicsPipeline(info);
    }
} // namespace vkBasalt
