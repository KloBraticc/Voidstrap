#include "builtin_effects.hpp"

#include <algorithm>
#include <bit>
#include <map>
#include <stdexcept>

#include "AreaTex.h"
#include "SearchTex.h"
#include "graphics_pipeline.hpp"
#include "shader_sources.hpp"

namespace vkBasalt
{
    namespace
    {
        struct ParameterDefinition
        {
            const char* name;
            const char* label;
            bool        integer;
            float       defaultValue;
            float       minimum;
            float       maximum;
        };

        using Definitions = std::map<std::string, std::vector<ParameterDefinition>>;

        const Definitions& definitions()
        {
            static const auto* const effects = new Definitions{
                {"cas", {{"casSharpness", "Sharpness", false, 0.4f, 0.0f, 1.0f}}},
                {"dls",
                 {{"dlsSharpness", "Sharpness", false, 0.5f, 0.0f, 1.0f}, {"dlsDenoise", "Denoise", false, 0.17f, 0.0f, 1.0f}}},
                {"fxaa",
                 {{"fxaaQualitySubpix", "Quality Subpix", false, 0.75f, 0.0f, 1.0f},
                  {"fxaaQualityEdgeThreshold", "Edge Threshold", false, 0.125f, 0.0f, 0.5f},
                  {"fxaaQualityEdgeThresholdMin", "Edge Threshold Min", false, 0.0312f, 0.0f, 0.1f}}},
                {"smaa",
                 {{"smaaThreshold", "Threshold", false, 0.05f, 0.0f, 0.5f},
                  {"smaaMaxSearchSteps", "Max Search Steps", true, 32, 0, 112},
                  {"smaaMaxSearchStepsDiag", "Max Search Steps Diag", true, 16, 0, 20},
                  {"smaaCornerRounding", "Corner Rounding", true, 25, 0, 100}}},
                {"deband",
                 {{"debandAvgdiff", "Avg Diff", false, 3.4f, 0.0f, 255.0f},
                  {"debandMaxdiff", "Max Diff", false, 6.8f, 0.0f, 255.0f},
                  {"debandMiddiff", "Mid Diff", false, 3.3f, 0.0f, 255.0f},
                  {"debandRange", "Range", false, 16.0f, 1.0f, 64.0f},
                  {"debandIterations", "Iterations", true, 4, 1, 16}}},
                {"lut", {}},
            };
            return *effects;
        }

        class BuiltInEffectBuilder
        {
        public:
            explicit BuiltInEffectBuilder(const EffectBuildContext& context)
                : context(context), effect(std::make_shared<Effect>(context.pLogicalDevice)), shaderObjects(context.pLogicalDevice)
            {
                effect->inputSetIndex = 0;
                sampler               = effect->objects.createLinearSampler();
                vertexModule          = shaderObjects.createShaderModule(full_screen_triangle_vert);
            }

            std::shared_ptr<const Effect> build(const std::string& type, const BuiltInOptions& options)
            {
                if (type == "smaa")
                    return buildSmaa(options.smaaDetectsColor);

                const bool srgb = type == "fxaa";
                addPictureInput(srgb);
                if (type == "lut")
                    addLut(options.lutFile);
                else if (type == "deband")
                    addScreenConstants(true);
                addParameterConstants();
                if (type == "fxaa")
                    addScreenConstants(false);

                finishLayout();
                addPass(type, vertexModule, shaderObjects.createShaderModule(fragmentCode(type)));
                EffectPass& pass   = effect->passes.back();
                pass.readsPicture  = true;
                pass.writesPicture = true;
                pass.coversPicture = true;
                pass.srgbPicture   = srgb;
                finishPass(pass, context.picture.viewFormat(srgb));
                return effect;
            }

        private:
            const EffectBuildContext& context;
            std::shared_ptr<Effect>   effect;
            DeviceObjects             shaderObjects;
            VkSampler                 sampler      = VK_NULL_HANDLE;
            VkShaderModule            vertexModule = VK_NULL_HANDLE;
            std::vector<uint32_t>     constants;

            struct PassModules
            {
                VkShaderModule vertex;
                VkShaderModule fragment;
            };
            std::vector<PassModules> modules;

            static std::span<const uint32_t> fragmentCode(const std::string& type)
            {
                if (type == "cas")
                    return cas_frag;
                if (type == "dls")
                    return dls_frag;
                if (type == "fxaa")
                    return fxaa_frag;
                if (type == "deband")
                    return deband_frag;
                if (type == "lut")
                    return lut_frag;
                throw std::runtime_error("the built-in effect " + type + " does not exist");
            }

            void addFloat(float value) { constants.push_back(std::bit_cast<uint32_t>(value)); }

            void addScreenConstants(bool withReciprocals)
            {
                const float width  = static_cast<float>(context.picture.width);
                const float height = static_cast<float>(context.picture.height);
                addFloat(width);
                addFloat(height);
                if (!withReciprocals)
                    return;
                addFloat(1.0f / width);
                addFloat(1.0f / height);
            }

            void addParameterConstants()
            {
                for (const auto& parameter : context.parameters)
                    constants.push_back(parameter->getComponentBits(0));
            }

            void addPictureInput(bool srgb)
            {
                EffectInput input;
                input.source  = EffectInput::Source::Picture;
                input.srgb    = srgb;
                input.sampler = sampler;
                effect->inputs.push_back(input);
            }

            uint32_t addTexture(const std::string&          name,
                                reshadefx::texture_format   format,
                                const TextureSize&          size,
                                uint32_t                    binding,
                                const std::vector<uint8_t>& pixels = {},
                                reshadefx::texture_type     type   = reshadefx::texture_type::texture_2d)
            {
                TextureDescription description;
                description.name      = name;
                description.type      = type;
                description.format    = format;
                description.size      = size;
                description.duplicate = context.duplicate;
                effect->textures.push_back({description, context.textures.acquire(description, pixels)});

                EffectInput input;
                input.binding = binding;
                input.sampler = sampler;
                input.view    = effect->textures.back().texture->sampledView(false);
                effect->inputs.push_back(input);
                return static_cast<uint32_t>(effect->textures.size() - 1);
            }

            void addLut(const std::string& file)
            {
                if (file.empty())
                    throw std::runtime_error("choose a LUT with lutFile in the config to use this effect");
                const TextureFile lut    = readTextureFile(file);
                const uint32_t    size   = lut.size.height;
                const bool        isCube = lut.size.depth > 1;
                if (size < 2 || (!isCube && lut.size.width != size * size))
                    throw std::runtime_error("the LUT image has to be a strip of square slices: " + file);
                addTexture("lut " + file, reshadefx::texture_format::rgba8, {size, size, size}, 1, lut.pixels, reshadefx::texture_type::texture_3d);
                constants.push_back(size);
                constants.push_back(isCube ? 0 : 1);
            }

            void finishLayout()
            {
                std::vector<VkDescriptorSetLayoutBinding> bindings;
                for (const auto& input : effect->inputs)
                    bindings.push_back({input.binding,
                                        VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                                        1,
                                        VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT,
                                        nullptr});
                effect->inputLayout    = effect->objects.createDescriptorSetLayout(bindings);
                effect->pipelineLayout = effect->objects.createPipelineLayout({effect->inputLayout});
            }

            void addPass(const std::string& name, VkShaderModule vertex, VkShaderModule fragment)
            {
                EffectPass pass;
                pass.name   = name;
                pass.extent = context.picture.extent();
                effect->passes.push_back(pass);
                modules.push_back({vertex, fragment});
            }

            void finishPass(EffectPass& pass, VkFormat format)
            {
                std::vector<VkSpecializationMapEntry> entries;
                for (uint32_t i = 0; i < constants.size(); i++)
                    entries.push_back({i, i * static_cast<uint32_t>(sizeof(uint32_t)), sizeof(uint32_t)});
                const VkSpecializationInfo specialization = {
                    static_cast<uint32_t>(entries.size()), entries.data(), constants.size() * sizeof(uint32_t), constants.data()};

                RenderPassDescription renderPass;
                renderPass.colorFormats = {format};
                renderPass.colorLoad    = pass.clearsTargets ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
                pass.renderPass         = effect->objects.createRenderPass(renderPass);

                DrawPipeline pipeline;
                pipeline.vertexModule   = modules.back().vertex;
                pipeline.fragmentModule = modules.back().fragment;
                pipeline.specialization = &specialization;
                pipeline.extent         = pass.extent;
                pipeline.renderPass     = pass.renderPass;
                pipeline.layout         = effect->pipelineLayout;
                pass.pipeline           = createDrawPipeline(effect->objects, pipeline);
            }

            void drawToTexture(uint32_t target, const std::vector<uint32_t>& sampled)
            {
                EffectPass& pass     = effect->passes.back();
                auto&       texture  = *effect->textures[target].texture;
                pass.clearsTargets   = true;
                pass.clearColor      = {{0.0f, 0.0f, 0.0f, 1.0f}};
                pass.targetTextures  = {target};
                pass.sampledTextures = sampled;
                pass.targetViews     = {texture.targetView(false)};
                finishPass(pass, texture.format());
            }

            std::shared_ptr<const Effect> buildSmaa(bool detectsColor)
            {
                const TextureSize          screen = {context.picture.width, context.picture.height, 1};
                const std::vector<uint8_t> areaPixels(areaTexBytes, areaTexBytes + AREATEX_SIZE);
                const std::vector<uint8_t> searchPixels(searchTexBytes, searchTexBytes + SEARCHTEX_SIZE);

                addPictureInput(false);
                const uint32_t edges   = addTexture("smaa edges", reshadefx::texture_format::rg8, screen, 1);
                const uint32_t area    = addTexture("smaa area", reshadefx::texture_format::rg8, {AREATEX_WIDTH, AREATEX_HEIGHT, 1}, 2, areaPixels);
                const uint32_t search  = addTexture("smaa search", reshadefx::texture_format::r8, {SEARCHTEX_WIDTH, SEARCHTEX_HEIGHT, 1}, 3, searchPixels);
                const uint32_t weights = addTexture("smaa weights", reshadefx::texture_format::rgba8, screen, 4);
                addScreenConstants(true);
                addParameterConstants();
                finishLayout();

                addPass("smaa edges",
                        shaderObjects.createShaderModule(smaa_edge_vert),
                        shaderObjects.createShaderModule(detectsColor ? std::span<const uint32_t>(smaa_edge_color_frag)
                                                                      : std::span<const uint32_t>(smaa_edge_luma_frag)));
                effect->passes.back().readsPicture = true;
                drawToTexture(edges, {});

                addPass("smaa weights", shaderObjects.createShaderModule(smaa_blend_vert), shaderObjects.createShaderModule(smaa_blend_frag));
                drawToTexture(weights, {edges, area, search});

                addPass("smaa blend", shaderObjects.createShaderModule(smaa_neighbor_vert), shaderObjects.createShaderModule(smaa_neighbor_frag));
                EffectPass& pass     = effect->passes.back();
                pass.readsPicture    = true;
                pass.writesPicture   = true;
                pass.coversPicture   = true;
                pass.sampledTextures = {weights};
                finishPass(pass, context.picture.format);
                return effect;
            }
        };
    } // namespace

    bool isBuiltInEffect(const std::string& type)
    {
        return definitions().count(type) != 0;
    }

    std::vector<std::string> builtInEffectTypes()
    {
        std::vector<std::string> types;
        for (const auto& [type, parameters] : definitions())
            types.push_back(type);
        return types;
    }

    std::vector<std::unique_ptr<EffectParam>> builtInParameters(const std::string& type)
    {
        std::vector<std::unique_ptr<EffectParam>> parameters;
        const auto                                known = definitions().find(type);
        if (known == definitions().end())
            return parameters;

        const auto add = [&parameters](auto parameter, const ParameterDefinition& definition) {
            using Value             = decltype(parameter->value);
            parameter->name         = definition.name;
            parameter->label        = definition.label;
            parameter->uiType       = "slider";
            parameter->hasRange     = true;
            parameter->value        = static_cast<Value>(definition.defaultValue);
            parameter->defaultValue = parameter->value;
            parameter->minValue     = static_cast<Value>(definition.minimum);
            parameter->maxValue     = static_cast<Value>(definition.maximum);
            parameters.push_back(std::move(parameter));
        };
        for (const auto& definition : known->second)
        {
            if (definition.integer)
                add(std::make_unique<IntParam>(), definition);
            else
                add(std::make_unique<FloatParam>(), definition);
        }
        return parameters;
    }

    std::shared_ptr<const Effect> buildBuiltInEffect(const EffectBuildContext& context, const std::string& type, const BuiltInOptions& options)
    {
        return BuiltInEffectBuilder(context).build(type, options);
    }
} // namespace vkBasalt
