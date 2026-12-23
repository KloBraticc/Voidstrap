#include "reshade_effect.hpp"

#include <algorithm>
#include <map>
#include <set>
#include <stdexcept>

#include "format.hpp"
#include "graphics_pipeline.hpp"
#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr size_t targetCount = 8;

        VkCompareOp convertCompareOp(reshadefx::stencil_func function)
        {
            switch (function)
            {
                case reshadefx::stencil_func::never: return VK_COMPARE_OP_NEVER;
                case reshadefx::stencil_func::less: return VK_COMPARE_OP_LESS;
                case reshadefx::stencil_func::equal: return VK_COMPARE_OP_EQUAL;
                case reshadefx::stencil_func::less_equal: return VK_COMPARE_OP_LESS_OR_EQUAL;
                case reshadefx::stencil_func::greater: return VK_COMPARE_OP_GREATER;
                case reshadefx::stencil_func::not_equal: return VK_COMPARE_OP_NOT_EQUAL;
                case reshadefx::stencil_func::greater_equal: return VK_COMPARE_OP_GREATER_OR_EQUAL;
                default: return VK_COMPARE_OP_ALWAYS;
            }
        }

        VkStencilOp convertStencilOp(reshadefx::stencil_op operation)
        {
            switch (operation)
            {
                case reshadefx::stencil_op::zero: return VK_STENCIL_OP_ZERO;
                case reshadefx::stencil_op::replace: return VK_STENCIL_OP_REPLACE;
                case reshadefx::stencil_op::increment_saturate: return VK_STENCIL_OP_INCREMENT_AND_CLAMP;
                case reshadefx::stencil_op::decrement_saturate: return VK_STENCIL_OP_DECREMENT_AND_CLAMP;
                case reshadefx::stencil_op::invert: return VK_STENCIL_OP_INVERT;
                case reshadefx::stencil_op::increment: return VK_STENCIL_OP_INCREMENT_AND_WRAP;
                case reshadefx::stencil_op::decrement: return VK_STENCIL_OP_DECREMENT_AND_WRAP;
                default: return VK_STENCIL_OP_KEEP;
            }
        }

        VkBlendOp convertBlendOp(reshadefx::blend_op operation)
        {
            switch (operation)
            {
                case reshadefx::blend_op::subtract: return VK_BLEND_OP_SUBTRACT;
                case reshadefx::blend_op::reverse_subtract: return VK_BLEND_OP_REVERSE_SUBTRACT;
                case reshadefx::blend_op::min: return VK_BLEND_OP_MIN;
                case reshadefx::blend_op::max: return VK_BLEND_OP_MAX;
                default: return VK_BLEND_OP_ADD;
            }
        }

        VkBlendFactor convertBlendFactor(reshadefx::blend_factor factor)
        {
            switch (factor)
            {
                case reshadefx::blend_factor::one: return VK_BLEND_FACTOR_ONE;
                case reshadefx::blend_factor::source_color: return VK_BLEND_FACTOR_SRC_COLOR;
                case reshadefx::blend_factor::source_alpha: return VK_BLEND_FACTOR_SRC_ALPHA;
                case reshadefx::blend_factor::one_minus_source_color: return VK_BLEND_FACTOR_ONE_MINUS_SRC_COLOR;
                case reshadefx::blend_factor::one_minus_source_alpha: return VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
                case reshadefx::blend_factor::dest_alpha: return VK_BLEND_FACTOR_DST_ALPHA;
                case reshadefx::blend_factor::one_minus_dest_alpha: return VK_BLEND_FACTOR_ONE_MINUS_DST_ALPHA;
                case reshadefx::blend_factor::dest_color: return VK_BLEND_FACTOR_DST_COLOR;
                case reshadefx::blend_factor::one_minus_dest_color: return VK_BLEND_FACTOR_ONE_MINUS_DST_COLOR;
                default: return VK_BLEND_FACTOR_ZERO;
            }
        }

        VkPrimitiveTopology convertTopology(reshadefx::primitive_topology topology)
        {
            switch (topology)
            {
                case reshadefx::primitive_topology::point_list: return VK_PRIMITIVE_TOPOLOGY_POINT_LIST;
                case reshadefx::primitive_topology::line_list: return VK_PRIMITIVE_TOPOLOGY_LINE_LIST;
                case reshadefx::primitive_topology::line_strip: return VK_PRIMITIVE_TOPOLOGY_LINE_STRIP;
                case reshadefx::primitive_topology::triangle_strip: return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP;
                default: return VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
            }
        }

        VkSamplerAddressMode convertAddressMode(reshadefx::texture_address_mode mode)
        {
            switch (mode)
            {
                case reshadefx::texture_address_mode::mirror: return VK_SAMPLER_ADDRESS_MODE_MIRRORED_REPEAT;
                case reshadefx::texture_address_mode::clamp: return VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
                case reshadefx::texture_address_mode::border: return VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_BORDER;
                default: return VK_SAMPLER_ADDRESS_MODE_REPEAT;
            }
        }

        template<typename Visitor>
        void visitInstructions(const std::vector<uint32_t>& code, Visitor visit)
        {
            constexpr size_t headerWords = 5;
            for (size_t i = headerWords; i < code.size();)
            {
                const uint32_t opcode = code[i] & 0xFFFF;
                const size_t   length = code[i] >> 16;
                if (length == 0 || i + length > code.size())
                    return;
                visit(opcode, code.data() + i, length);
                i += length;
            }
        }

        bool discardsPixels(const std::vector<uint32_t>& code)
        {
            constexpr uint32_t opKill                     = 252;
            constexpr uint32_t opTerminateInvocation      = 4416;
            constexpr uint32_t opDemoteToHelperInvocation = 5380;

            bool found = false;
            visitInstructions(code, [&found](uint32_t opcode, const uint32_t*, size_t) {
                found = found || opcode == opKill || opcode == opTerminateInvocation || opcode == opDemoteToHelperInvocation;
            });
            return found;
        }

        void checkDeviceSupport(const LogicalDevice& device, const std::vector<uint32_t>& code)
        {
            constexpr uint32_t opExecutionMode             = 16;
            constexpr uint32_t opCapability                = 17;
            constexpr uint32_t localSize                   = 17;
            constexpr uint32_t storageImageExtendedFormats = 49;
            constexpr uint32_t storageImageReadAnyFormat   = 55;
            constexpr uint32_t storageImageWriteAnyFormat  = 56;

            const auto& features  = device.features;
            const auto& limits    = device.properties.limits;
            bool        supported = true;
            visitInstructions(code, [&](uint32_t opcode, const uint32_t* words, size_t length) {
                if (opcode == opCapability && length == 2)
                {
                    supported = supported && (words[1] != storageImageExtendedFormats || features.shaderStorageImageExtendedFormats)
                                && (words[1] != storageImageReadAnyFormat || features.shaderStorageImageReadWithoutFormat)
                                && (words[1] != storageImageWriteAnyFormat || features.shaderStorageImageWriteWithoutFormat);
                }
                else if (opcode == opExecutionMode && length == 6 && words[2] == localSize)
                {
                    const uint64_t invocations = static_cast<uint64_t>(words[3]) * words[4] * words[5];
                    supported = supported && invocations <= limits.maxComputeWorkGroupInvocations && words[3] <= limits.maxComputeWorkGroupSize[0]
                                && words[4] <= limits.maxComputeWorkGroupSize[1] && words[5] <= limits.maxComputeWorkGroupSize[2];
                }
            });
            if (!supported)
                throw std::runtime_error("this effect needs compute shader features this graphics card does not support");
        }

        const reshadefx::texture& textureNamed(const reshadefx::effect_module& module, const std::string& name)
        {
            const auto found =
                std::find_if(module.textures.begin(), module.textures.end(), [&name](const auto& texture) { return texture.unique_name == name; });
            if (found == module.textures.end())
                throw std::runtime_error("the texture " + name + " is not declared");
            return *found;
        }

        TextureDescription describeTexture(const reshadefx::texture& texture, const std::vector<std::string>& texturePaths, uint32_t duplicate)
        {
            TextureDescription description;
            description.name      = texture.unique_name;
            description.type      = texture.type;
            description.format    = texture.format;
            description.size      = {std::max(texture.width, 1u), std::max(texture.height, 1u), std::max<uint32_t>(texture.depth, 1)};
            description.levels    = std::max<uint32_t>(texture.levels, 1);
            description.duplicate = duplicate;

            const std::string source = annotationString(texture.annotations, "source");
            if (!source.empty())
                description.file = findTextureFile(source, texturePaths);
            return description;
        }

        bool isActive(const std::vector<std::string>& techniques, const reshadefx::technique& technique)
        {
            return std::find(techniques.begin(), techniques.end(), technique.name) != techniques.end();
        }

        class ReshadeEffectBuilder
        {
        public:
            ReshadeEffectBuilder(const EffectBuildContext&       context,
                                 const CompiledEffect&           compiled,
                                 const std::vector<std::string>& techniques,
                                 const std::vector<std::string>& texturePaths)
                : context(context), compiled(compiled), module(compiled.module), techniques(techniques), texturePaths(texturePaths),
                  device(*context.pLogicalDevice), effect(std::make_shared<Effect>(context.pLogicalDevice)), shaderObjects(context.pLogicalDevice)
            {
            }

            std::shared_ptr<const Effect> build()
            {
                effect->uniforms = EffectUniforms(module, context.parameters);
                effect->techniqueTimeouts.clear();
                collectConstants();
                createInputs();
                createLayouts();
                for (size_t i = 0; i < module.techniques.size(); i++)
                {
                    const auto& technique = module.techniques[i];
                    const auto  timeout   = i < compiled.techniques.size() ? compiled.techniques[i].timeoutMilliseconds : 0;
                    effect->techniqueTimeouts.push_back(timeout);
                    if (!isActive(techniques, technique))
                        continue;
                    bool stencilCleared = false;
                    for (const auto& pass : technique.passes)
                    {
                        if (context.stopping)
                            throw std::runtime_error("loading was stopped");
                        addPass(pass, technique.name, static_cast<uint32_t>(i), stencilCleared);
                    }
                }
                return effect;
            }

        private:
            const EffectBuildContext&       context;
            const CompiledEffect&           compiled;
            const reshadefx::effect_module& module;
            const std::vector<std::string>& techniques;
            const std::vector<std::string>& texturePaths;
            LogicalDevice&                  device;
            std::shared_ptr<Effect>         effect;
            DeviceObjects                   shaderObjects;

            std::map<std::string, VkShaderModule> shaderModules;
            std::map<std::string, uint32_t>       textureIndices;
            std::map<size_t, uint32_t>            inputTextures;
            std::vector<uint32_t>                 constants;
            std::vector<VkSpecializationMapEntry> constantEntries;
            VkSpecializationInfo                  specialization = {};

            template<typename Visitor>
            void visitActivePasses(Visitor visit) const
            {
                for (const auto& technique : module.techniques)
                    if (isActive(techniques, technique))
                        for (const auto& pass : technique.passes)
                            visit(pass);
            }

            void collectConstants()
            {
                const auto& declared = module.spec_constants;
                for (size_t first = 0; first < declared.size();)
                {
                    size_t next = first;
                    while (next < declared.size() && declared[next].name == declared[first].name)
                        next++;
                    const auto parameter = std::find_if(context.parameters.begin(), context.parameters.end(), [&](const auto& candidate) {
                        return candidate->name == declared[first].name && candidate->getComponentCount() == next - first;
                    });
                    for (size_t i = first; i < next; i++)
                    {
                        constants.push_back(parameter != context.parameters.end() ? (*parameter)->getComponentBits(static_cast<uint32_t>(i - first))
                                                                                  : declared[i].initializer_value.as_uint[0]);
                        constantEntries.push_back({static_cast<uint32_t>(i), static_cast<uint32_t>(i * sizeof(uint32_t)), sizeof(uint32_t)});
                    }
                    first = next;
                }
                specialization.mapEntryCount = static_cast<uint32_t>(constantEntries.size());
                specialization.pMapEntries   = constantEntries.data();
                specialization.dataSize      = constants.size() * sizeof(uint32_t);
                specialization.pData         = constants.data();
            }

            uint32_t textureIndex(const std::string& name)
            {
                const auto known = textureIndices.find(name);
                if (known != textureIndices.end())
                    return known->second;

                const auto& texture     = textureNamed(module, name);
                const auto  description = describeTexture(texture, texturePaths, context.duplicate);
                const auto  source      = annotationString(texture.annotations, "source");
                if (!source.empty() && description.file.empty())
                    context.warnings += "The texture " + source + " was not found\n";

                const uint32_t index = static_cast<uint32_t>(effect->textures.size());
                effect->textures.push_back({description, context.textures.acquire(description, context.warnings)});
                textureIndices[name] = index;
                return index;
            }

            VkImageView blankView(const reshadefx::texture& texture)
            {
                TextureDescription description;
                description.type      = texture.type;
                description.format    = texture.format == reshadefx::texture_format::unknown ? reshadefx::texture_format::rgba8 : texture.format;
                const uint32_t    index = static_cast<uint32_t>(effect->textures.size());
                const std::string name  = "blank " + std::to_string(static_cast<int>(texture.type)) + " " + std::to_string(static_cast<int>(description.format));
                const auto        known = textureIndices.find(name);
                if (known != textureIndices.end())
                    return effect->textures[known->second].texture->sampledView(false);
                effect->textures.push_back({description, context.textures.acquire(description, context.warnings)});
                textureIndices[name] = index;
                return effect->textures.back().texture->sampledView(false);
            }

            VkSampler createSampler(const reshadefx::sampler& description, VkFormat format)
            {
                const uint32_t filter    = static_cast<uint32_t>(description.filter);
                const auto&    limits    = device.properties.limits;
                const bool     canBlend  = device.supportsFormat(format, VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT);
                const auto     filterFor = [canBlend, filter](uint32_t bit) {
                    return canBlend && (filter & bit) != 0 ? VK_FILTER_LINEAR : VK_FILTER_NEAREST;
                };

                VkSamplerCreateInfo info = {};
                info.sType               = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
                info.minFilter           = filterFor(0x10);
                info.magFilter           = filterFor(0x04);
                info.mipmapMode          = canBlend && (filter & 0x01) != 0 ? VK_SAMPLER_MIPMAP_MODE_LINEAR : VK_SAMPLER_MIPMAP_MODE_NEAREST;
                info.addressModeU        = convertAddressMode(description.address_u);
                info.addressModeV        = convertAddressMode(description.address_v);
                info.addressModeW        = convertAddressMode(description.address_w);
                info.mipLodBias          = std::clamp(description.lod_bias, -limits.maxSamplerLodBias, limits.maxSamplerLodBias);
                info.maxAnisotropy       = 1.0f;
                info.compareOp           = VK_COMPARE_OP_ALWAYS;
                info.minLod              = std::clamp(description.min_lod, 0.0f, VK_LOD_CLAMP_NONE);
                info.maxLod              = std::clamp(description.max_lod, info.minLod, VK_LOD_CLAMP_NONE);
                info.borderColor         = VK_BORDER_COLOR_FLOAT_TRANSPARENT_BLACK;
                return effect->objects.createSampler(info);
            }

            void createInputs()
            {
                std::set<size_t> used;
                visitActivePasses([&used](const reshadefx::pass& pass) {
                    for (const auto& binding : pass.sampler_bindings)
                        used.insert(binding.index);
                });
                if (used.size() > device.properties.limits.maxPerStageDescriptorSamplers)
                    throw std::runtime_error("this effect uses more textures than this graphics card supports");

                for (size_t index : used)
                {
                    const auto& sampler  = module.samplers.at(index);
                    const auto& texture  = textureNamed(module, sampler.texture_name);
                    const auto  semantic = toLower(texture.semantic);

                    EffectInput input;
                    input.binding = static_cast<uint32_t>(index);
                    input.srgb    = sampler.srgb;
                    if (semantic == "color")
                    {
                        input.source  = EffectInput::Source::Picture;
                        input.sampler = createSampler(sampler, context.picture.viewFormat(sampler.srgb));
                    }
                    else if (semantic == "depth")
                    {
                        input.source  = EffectInput::Source::Depth;
                        input.sampler = createSampler(sampler, VK_FORMAT_R32_SFLOAT);
                    }
                    else if (!semantic.empty())
                    {
                        input.view    = blankView(texture);
                        input.sampler = createSampler(sampler, convertReshadeFormat(texture.format));
                    }
                    else
                    {
                        const uint32_t target = textureIndex(texture.unique_name);
                        inputTextures[index]  = target;
                        input.view            = effect->textures[target].texture->sampledView(sampler.srgb);
                        input.sampler         = createSampler(sampler, effect->textures[target].texture->format());
                    }
                    effect->inputs.push_back(input);
                }
            }

            void createLayouts()
            {
                constexpr VkShaderStageFlags stages = VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT | VK_SHADER_STAGE_COMPUTE_BIT;
                auto&                        objects = effect->objects;

                std::vector<VkDescriptorSetLayoutBinding> uniformBindings;
                if (effect->uniforms.size() > device.properties.limits.maxUniformBufferRange)
                    throw std::runtime_error("this effect uses more settings than this graphics card supports");
                if (effect->uniforms.size() > 0)
                    uniformBindings.push_back({0, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, 1, stages, nullptr});

                std::vector<VkDescriptorSetLayoutBinding> inputBindings;
                for (const auto& input : effect->inputs)
                    inputBindings.push_back({input.binding, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1, stages, nullptr});

                std::set<size_t> storages;
                visitActivePasses([&storages](const reshadefx::pass& pass) {
                    for (const auto& binding : pass.storage_bindings)
                        storages.insert(binding.index);
                });
                if (storages.size() > device.properties.limits.maxPerStageDescriptorStorageImages)
                    throw std::runtime_error("this effect writes to more textures than this graphics card supports");
                std::vector<VkDescriptorSetLayoutBinding> storageBindings;
                for (size_t index : storages)
                    storageBindings.push_back(
                        {static_cast<uint32_t>(index), VK_DESCRIPTOR_TYPE_STORAGE_IMAGE, 1, VK_SHADER_STAGE_COMPUTE_BIT, nullptr});

                effect->uniformLayout = objects.createDescriptorSetLayout(uniformBindings);
                effect->inputLayout   = objects.createDescriptorSetLayout(inputBindings);
                std::vector<VkDescriptorSetLayout> layouts = {effect->uniformLayout, effect->inputLayout};
                if (!storages.empty())
                {
                    layouts.push_back(objects.createDescriptorSetLayout(storageBindings));
                    const VkDescriptorPool pool =
                        objects.createDescriptorPool(1, {{VK_DESCRIPTOR_TYPE_STORAGE_IMAGE, static_cast<uint32_t>(storages.size())}});
                    effect->storageSet = objects.allocateDescriptorSet(pool, layouts.back());
                    for (size_t index : storages)
                    {
                        const auto& storage = module.storages.at(index);
                        auto&       texture = *effect->textures[textureIndex(storage.texture_name)].texture;
                        writeImageDescriptor(&device,
                                             effect->storageSet,
                                             static_cast<uint32_t>(index),
                                             texture.storageView(storage.level),
                                             VK_NULL_HANDLE,
                                             VK_IMAGE_LAYOUT_GENERAL,
                                             VK_DESCRIPTOR_TYPE_STORAGE_IMAGE);
                    }
                }
                effect->pipelineLayout = objects.createPipelineLayout(layouts);
            }

            VkShaderModule shaderModule(const std::string& entryPoint)
            {
                VkShaderModule& known = shaderModules[entryPoint];
                if (known != VK_NULL_HANDLE)
                    return known;
                const auto code = compiled.shaders.find(entryPoint);
                if (code == compiled.shaders.end())
                    throw std::runtime_error("the shader " + entryPoint + " is missing");
                checkDeviceSupport(device, code->second);
                known = shaderObjects.createShaderModule(code->second);
                return known;
            }

            void addPass(const reshadefx::pass& source, const std::string& techniqueName, uint32_t technique, bool& stencilCleared)
            {
                EffectPass pass;
                pass.name      = techniqueName + (source.name.empty() ? "" : " " + source.name);
                pass.technique = technique;

                std::set<uint32_t> written;
                for (const auto& binding : source.storage_bindings)
                    written.insert(textureIndex(module.storages.at(binding.index).texture_name));
                pass.storedTextures.assign(written.begin(), written.end());

                const bool compute = !source.cs_entry_point.empty();
                for (size_t i = 0; !compute && i < targetCount && !source.render_target_names[i].empty(); i++)
                {
                    const uint32_t target = textureIndex(source.render_target_names[i]);
                    pass.targetTextures.push_back(target);
                    written.insert(target);
                }
                if (source.generate_mipmaps)
                    std::copy_if(written.begin(), written.end(), std::back_inserter(pass.mipMappedTextures), [this](uint32_t index) {
                        return effect->textures[index].texture->levels() > 1;
                    });

                std::set<uint32_t> sampled;
                for (const auto& binding : source.sampler_bindings)
                {
                    const uint32_t index = static_cast<uint32_t>(binding.index);
                    const auto     input =
                        std::find_if(effect->inputs.begin(), effect->inputs.end(), [index](const auto& candidate) { return candidate.binding == index; });
                    pass.readsPicture = pass.readsPicture || input->source == EffectInput::Source::Picture;
                    pass.readsDepth   = pass.readsDepth || input->source == EffectInput::Source::Depth;
                    const auto texture = inputTextures.find(binding.index);
                    if (texture == inputTextures.end())
                        continue;
                    if (written.count(texture->second) == 0)
                    {
                        sampled.insert(texture->second);
                        continue;
                    }
                    input->blankView = blankView(textureNamed(module, module.samplers.at(binding.index).texture_name));
                    pass.blankBindings.push_back(index);
                }
                pass.sampledTextures.assign(sampled.begin(), sampled.end());

                if (compute)
                    addComputeState(pass, source);
                else
                    addDrawState(pass, source, stencilCleared);
                effect->passes.push_back(std::move(pass));
            }

            void addComputeState(EffectPass& pass, const reshadefx::pass& source)
            {
                const auto& limits = device.properties.limits.maxComputeWorkGroupCount;
                pass.bindPoint     = VK_PIPELINE_BIND_POINT_COMPUTE;
                pass.groups        = {std::min(source.viewport_width, limits[0]),
                                      std::min(source.viewport_height, limits[1]),
                                      std::min(source.viewport_dispatch_z, limits[2])};

                VkComputePipelineCreateInfo info = {};
                info.sType                       = VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO;
                info.stage.sType                 = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
                info.stage.stage                 = VK_SHADER_STAGE_COMPUTE_BIT;
                info.stage.module                = shaderModule(source.cs_entry_point);
                info.stage.pName                 = source.cs_entry_point.c_str();
                info.stage.pSpecializationInfo   = &specialization;
                info.layout                      = effect->pipelineLayout;
                info.basePipelineIndex           = -1;
                pass.pipeline                    = effect->objects.createComputePipeline(info);
            }

            VkPipelineColorBlendAttachmentState blendState(const reshadefx::pass& source, size_t target, VkFormat format) const
            {
                VkPipelineColorBlendAttachmentState state = {};
                state.blendEnable         = source.blend_enable[target] && device.supportsFormat(format, VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BLEND_BIT);
                state.srcColorBlendFactor = convertBlendFactor(source.source_color_blend_factor[target]);
                state.dstColorBlendFactor = convertBlendFactor(source.dest_color_blend_factor[target]);
                state.colorBlendOp        = convertBlendOp(source.color_blend_op[target]);
                state.srcAlphaBlendFactor = convertBlendFactor(source.source_alpha_blend_factor[target]);
                state.dstAlphaBlendFactor = convertBlendFactor(source.dest_alpha_blend_factor[target]);
                state.alphaBlendOp        = convertBlendOp(source.alpha_blend_op[target]);
                state.colorWriteMask      = source.render_target_write_mask[target] & 0xF;
                return state;
            }

            void addDrawState(EffectPass& pass, const reshadefx::pass& source, bool& stencilCleared)
            {
                const VkExtent2D picture = context.picture.extent();
                pass.writesPicture       = pass.targetTextures.empty();
                pass.srgbPicture         = pass.writesPicture && source.srgb_write_enable;
                pass.clearsTargets       = source.clear_render_targets;
                pass.vertexCount         = source.num_vertices;
                pass.extent              = picture;

                RenderPassDescription renderPass;
                if (pass.writesPicture)
                {
                    renderPass.colorFormats.push_back(context.picture.viewFormat(source.srgb_write_enable));
                }
                else
                {
                    if (pass.targetTextures.size() > device.properties.limits.maxColorAttachments)
                        throw std::runtime_error("this effect draws to more textures at once than this graphics card supports");
                    for (uint32_t index : pass.targetTextures)
                    {
                        auto&          texture = *effect->textures[index].texture;
                        const VkFormat format  = source.srgb_write_enable ? convertToSRGB(texture.format()) : texture.format();
                        if (!device.supportsFormat(format, VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT))
                            throw std::runtime_error("this effect draws to a texture format this graphics card does not support");
                        renderPass.colorFormats.push_back(format);
                        pass.targetViews.push_back(texture.targetView(source.srgb_write_enable));
                        pass.extent = {texture.extent().width, texture.extent().height};
                    }
                }
                if (source.viewport_width != 0 && source.viewport_height != 0)
                    pass.extent = {std::min(source.viewport_width, pass.extent.width), std::min(source.viewport_height, pass.extent.height)};

                const bool fullSize = pass.extent.width == picture.width && pass.extent.height == picture.height;
                pass.usesStencil    = source.stencil_enable && fullSize;
                pass.clearsStencil  = pass.usesStencil && !stencilCleared;
                stencilCleared      = stencilCleared || pass.usesStencil;

                renderPass.colorLoad     = pass.clearsTargets ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
                renderPass.stencilFormat = pass.usesStencil ? getStencilFormat(&device) : VK_FORMAT_UNDEFINED;
                renderPass.stencilLoad   = pass.clearsStencil ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
                pass.renderPass          = effect->objects.createRenderPass(renderPass);

                DrawPipeline pipeline;
                pipeline.vertexModule   = shaderModule(source.vs_entry_point);
                pipeline.fragmentModule = shaderModule(source.ps_entry_point);
                pipeline.vertexEntry    = source.vs_entry_point;
                pipeline.fragmentEntry  = source.ps_entry_point;
                pipeline.specialization = &specialization;
                pipeline.topology       = convertTopology(source.topology);
                pipeline.extent         = pass.extent;
                pipeline.renderPass     = pass.renderPass;
                pipeline.layout         = effect->pipelineLayout;
                for (size_t i = 0; i < renderPass.colorFormats.size(); i++)
                    pipeline.blending.push_back(blendState(source, device.features.independentBlend ? i : 0, renderPass.colorFormats[i]));
                if (pass.usesStencil)
                {
                    pipeline.stencil.stencilTestEnable = VK_TRUE;
                    pipeline.stencil.front.failOp      = convertStencilOp(source.stencil_fail_op);
                    pipeline.stencil.front.passOp      = convertStencilOp(source.stencil_pass_op);
                    pipeline.stencil.front.depthFailOp = convertStencilOp(source.stencil_depth_fail_op);
                    pipeline.stencil.front.compareOp   = convertCompareOp(source.stencil_comparison_func);
                    pipeline.stencil.front.compareMask = source.stencil_read_mask;
                    pipeline.stencil.front.writeMask   = source.stencil_write_mask;
                    pipeline.stencil.front.reference   = source.stencil_reference_value;
                    pipeline.stencil.back              = pipeline.stencil.front;
                }

                pass.coversPicture = pass.writesPicture && fullSize && !pass.usesStencil && !pipeline.blending[0].blendEnable
                                     && pipeline.blending[0].colorWriteMask == 0xF && pass.vertexCount == 3
                                     && pipeline.topology == VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST
                                     && compiled.fullScreenVertexShaders.count(source.vs_entry_point) != 0
                                     && !discardsPixels(compiled.shaders.at(source.ps_entry_point));
                pass.pipeline      = createDrawPipeline(effect->objects, pipeline);
            }
        };
    } // namespace

    void announceStorageTextures(TexturePool&                    pool,
                                 const CompiledEffect&           compiled,
                                 const std::vector<std::string>& techniques,
                                 const std::vector<std::string>& texturePaths,
                                 uint32_t                        duplicate)
    {
        for (const auto& technique : compiled.module.techniques)
        {
            if (!isActive(techniques, technique))
                continue;
            for (const auto& pass : technique.passes)
                for (const auto& binding : pass.storage_bindings)
                {
                    const auto& storage = compiled.module.storages.at(binding.index);
                    pool.needStorage(describeTexture(textureNamed(compiled.module, storage.texture_name), texturePaths, duplicate));
                }
        }
    }

    std::shared_ptr<const Effect> buildReshadeEffect(const EffectBuildContext&       context,
                                                     const CompiledEffect&           compiled,
                                                     const std::vector<std::string>& techniques,
                                                     const std::vector<std::string>& texturePaths)
    {
        return ReshadeEffectBuilder(context, compiled, techniques, texturePaths).build();
    }
} // namespace vkBasalt
