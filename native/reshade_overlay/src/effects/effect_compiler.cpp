#include "effect_compiler.hpp"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>

#include "logger.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr size_t maxCachedEffects = 48;

        const reshadefx::annotation* findAnnotation(const std::vector<reshadefx::annotation>& annotations, const std::string& name)
        {
            const auto found =
                std::find_if(annotations.begin(), annotations.end(), [&name](const auto& annotation) { return annotation.name == name; });
            return found != annotations.end() ? &*found : nullptr;
        }

        std::vector<std::string> splitItems(const std::string& text)
        {
            std::vector<std::string> items;
            size_t                   start = 0;
            while (start < text.size())
            {
                const size_t end = std::min(text.find('\0', start), text.size());
                if (end > start)
                    items.push_back(text.substr(start, end - start));
                start = end + 1;
            }
            return items;
        }

        template<typename Value>
        Value annotationValue(const std::vector<reshadefx::annotation>& annotations, const std::string& name, uint32_t component, Value fallback)
        {
            if constexpr (std::is_same_v<Value, float>)
                return annotationFloat(annotations, name, component, fallback);
            else if constexpr (std::is_same_v<Value, uint32_t>)
                return static_cast<uint32_t>(std::max(annotationInt(annotations, name, component, static_cast<int32_t>(fallback)), 0));
            else
                return annotationInt(annotations, name, component, fallback);
        }

        void describe(EffectParam& param, const reshadefx::uniform& uniform)
        {
            const auto& annotations = uniform.annotations;
            param.name              = uniform.name;
            param.label             = annotationString(annotations, "ui_label");
            param.tooltip           = annotationString(annotations, "ui_tooltip");
            param.uiType            = annotationString(annotations, "ui_type");
            param.category          = annotationString(annotations, "ui_category");
            param.text              = annotationString(annotations, "ui_text");
            param.items             = splitItems(annotationString(annotations, "ui_items"));
            param.step              = annotationFloat(annotations, "ui_step", 0, 0.0f);
            param.spacing           = std::clamp(annotationInt(annotations, "ui_spacing", 0, 0), 0, 10);
            param.categoryClosed    = annotationInt(annotations, "ui_category_closed", 0, 0) != 0;
            param.hidden            = annotationInt(annotations, "hidden", 0, 0) != 0;
            param.hasRange          = findAnnotation(annotations, "ui_min") != nullptr && findAnnotation(annotations, "ui_max") != nullptr;
            if (param.label.empty())
                param.label = uniform.name;
        }

        template<typename Param, typename Value>
        std::unique_ptr<EffectParam> makeScalar(const reshadefx::uniform& uniform, const std::vector<uint32_t>& defaults)
        {
            auto param = std::make_unique<Param>();
            describe(*param, uniform);
            param->setComponentBits(0, defaults[0]);
            param->defaultValue = param->value;
            if constexpr (!std::is_same_v<Value, bool>)
            {
                param->minValue = annotationValue<Value>(uniform.annotations, "ui_min", 0, Value(0));
                param->maxValue = annotationValue<Value>(uniform.annotations, "ui_max", 0, Value(1));
            }
            return param;
        }

        template<typename Param, typename Value>
        std::unique_ptr<EffectParam> makeVector(const reshadefx::uniform& uniform, const std::vector<uint32_t>& defaults)
        {
            auto param = std::make_unique<Param>();
            describe(*param, uniform);
            param->componentCount = static_cast<uint32_t>(defaults.size());
            for (uint32_t i = 0; i < param->componentCount; i++)
            {
                param->setComponentBits(i, defaults[i]);
                param->defaultValue[i] = param->value[i];
                param->minValue[i]     = annotationValue<Value>(uniform.annotations, "ui_min", i, Value(0));
                param->maxValue[i]     = annotationValue<Value>(uniform.annotations, "ui_max", i, Value(1));
            }
            return param;
        }

        std::unique_ptr<EffectParam> makeParameter(const reshadefx::uniform& uniform, const std::vector<uint32_t>& defaults)
        {
            if (uniform.name.empty() || uniform.type.is_array() || defaults.empty() || defaults.size() > 4
                || findAnnotation(uniform.annotations, "source") != nullptr)
                return nullptr;

            const bool scalar = defaults.size() == 1;
            if (uniform.type.is_floating_point())
                return scalar ? makeScalar<FloatParam, float>(uniform, defaults) : makeVector<FloatVecParam, float>(uniform, defaults);
            if (uniform.type.is_boolean())
                return scalar ? makeScalar<BoolParam, bool>(uniform, defaults) : nullptr;
            if (!uniform.type.is_integral())
                return nullptr;
            if (uniform.type.is_signed())
                return scalar ? makeScalar<IntParam, int32_t>(uniform, defaults) : makeVector<IntVecParam, int32_t>(uniform, defaults);
            return scalar ? makeScalar<UintParam, uint32_t>(uniform, defaults) : makeVector<UintVecParam, uint32_t>(uniform, defaults);
        }

        std::vector<std::unique_ptr<EffectParam>> collectParameters(const reshadefx::effect_module& module)
        {
            std::vector<std::unique_ptr<EffectParam>> parameters;
            const auto                                add = [&parameters](std::unique_ptr<EffectParam> parameter) {
                if (parameter)
                    parameters.push_back(std::move(parameter));
            };

            const auto& constants = module.spec_constants;
            for (size_t first = 0; first < constants.size();)
            {
                std::vector<uint32_t> defaults;
                size_t                next = first;
                for (; next < constants.size() && constants[next].name == constants[first].name; next++)
                    defaults.push_back(constants[next].initializer_value.as_uint[0]);
                add(makeParameter(constants[first], defaults));
                first = next;
            }
            for (const auto& uniform : module.uniforms)
                if (!uniform.type.is_matrix())
                    add(makeParameter(uniform, std::vector<uint32_t>(uniform.type.rows, 0)));
            return parameters;
        }

        std::vector<PreprocessorDefinition> collectDefinitions(const EffectSource& source, const CompileOptions& options)
        {
            std::vector<PreprocessorDefinition> definitions;
            for (const auto& [name, value] : source.macros)
            {
                PreprocessorDefinition definition;
                definition.name         = name;
                definition.defaultValue = value;
                definition.value        = definition.defaultValue;
                for (const auto& changed : options.definitions)
                    if (changed.name == name)
                        definition.value = changed.value;
                definitions.push_back(definition);
            }
            return definitions;
        }

        std::vector<TechniqueInfo> collectTechniques(const reshadefx::effect_module& module)
        {
            std::vector<TechniqueInfo> techniques;
            for (const auto& technique : module.techniques)
            {
                TechniqueInfo info;
                info.name                = technique.name;
                info.label               = annotationString(technique.annotations, "ui_label");
                info.tooltip             = annotationString(technique.annotations, "ui_tooltip");
                info.hidden              = annotationInt(technique.annotations, "hidden", 0, 0) != 0;
                info.enabledByDefault    = annotationInt(technique.annotations, "enabled", 0, 0) != 0;
                info.timeoutMilliseconds = static_cast<uint32_t>(std::max(annotationInt(technique.annotations, "timeout", 0, 0), 0));
                if (info.label.empty())
                    info.label = info.name;
                techniques.push_back(info);
            }

            const auto visible = [](const TechniqueInfo& technique) { return !technique.hidden; };
            if (std::any_of(techniques.begin(), techniques.end(), [&](const auto& t) { return visible(t) && t.enabledByDefault; }))
                return techniques;
            auto first = std::find_if(techniques.begin(), techniques.end(), visible);
            if (first == techniques.end())
                first = techniques.begin();
            first->enabledByDefault = true;
            return techniques;
        }

        void assembleShaders(CompiledEffect& effect, const reshadefx::codegen& codegen)
        {
            for (const auto& [entryPoint, type] : effect.module.entry_points)
            {
                std::string code;
                std::string assembly;
                std::string errors;
                if (!codegen.assemble_code_for_entry_point(entryPoint, code, assembly, errors) || code.size() < sizeof(uint32_t))
                    throw std::runtime_error("no code was generated for " + entryPoint);
                auto& words = effect.shaders[entryPoint];
                words.resize(code.size() / sizeof(uint32_t));
                std::memcpy(words.data(), code.data(), words.size() * sizeof(uint32_t));
            }
        }

        std::shared_ptr<const CompiledEffect> compileUncached(const CompileOptions& options, const ShaderSearchPaths& paths)
        {
            const auto started = std::chrono::steady_clock::now();
            auto       effect  = std::make_shared<CompiledEffect>();
            try
            {
                EffectSource source = compileEffectSource(options, paths.shaders);
                effect->error       = source.error;
                effect->warnings    = source.warnings;
                effect->definitions = collectDefinitions(source, options);
                if (!effect->error.empty())
                    return effect;

                effect->module     = source.codegen->module();
                effect->parameters = collectParameters(effect->module);
                effect->techniques = collectTechniques(effect->module);
                assembleShaders(*effect, *source.codegen);
                for (const auto& [entryPoint, type] : effect->module.entry_points)
                    for (const auto& name : source.fullScreenVertexShaders)
                        if (entryPoint == name || entryPoint.ends_with("__" + name))
                            effect->fullScreenVertexShaders.insert(entryPoint);
            }
            catch (const std::exception& e)
            {
                effect->error = std::string("The effect compiler failed: ") + e.what();
            }

            const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - started);
            Logger::debug("compiled " + options.path + " in " + std::to_string(elapsed.count()) + " ms");
            return effect;
        }
    } // namespace

    float annotationFloat(const std::vector<reshadefx::annotation>& annotations, const std::string& name, uint32_t component, float fallback)
    {
        const auto* annotation = findAnnotation(annotations, name);
        if (annotation == nullptr)
            return fallback;
        const uint32_t index = component < annotation->type.components() ? component : 0;
        const float    value = annotation->type.is_floating_point() ? annotation->value.as_float[index]
                               : annotation->type.is_signed()       ? static_cast<float>(annotation->value.as_int[index])
                                                                    : static_cast<float>(annotation->value.as_uint[index]);
        return std::isfinite(value) ? value : fallback;
    }

    int32_t annotationInt(const std::vector<reshadefx::annotation>& annotations, const std::string& name, uint32_t component, int32_t fallback)
    {
        const auto* annotation = findAnnotation(annotations, name);
        if (annotation == nullptr)
            return fallback;
        const uint32_t index = component < annotation->type.components() ? component : 0;
        if (!annotation->type.is_floating_point())
            return annotation->value.as_int[index];
        const float value = annotation->value.as_float[index];
        return std::isfinite(value) ? static_cast<int32_t>(std::clamp(value, -2.0e9f, 2.0e9f)) : fallback;
    }

    std::string annotationString(const std::vector<reshadefx::annotation>& annotations, const std::string& name)
    {
        const auto* annotation = findAnnotation(annotations, name);
        return annotation != nullptr ? annotation->value.string_data : "";
    }

    EffectCompiler& EffectCompiler::instance()
    {
        static auto* const compiler = new EffectCompiler();
        return *compiler;
    }

    std::shared_ptr<const CompiledEffect> EffectCompiler::compile(const CompileOptions& options, const ShaderSearchPaths& paths)
    {
        const Key key = {options, stampOf(options.path)};
        uint64_t  startedIn;
        {
            std::lock_guard<std::mutex> lock(mutex);
            const auto                  entry = entries.find(key);
            if (entry != entries.end())
            {
                entry->second.lastUse = ++uses;
                return entry->second.effect;
            }
            startedIn = generation;
        }

        auto                        effect = compileUncached(options, paths);
        std::lock_guard<std::mutex> lock(mutex);
        if (startedIn == generation)
        {
            entries[key] = {effect, ++uses};
            dropOldest();
        }
        return effect;
    }

    void EffectCompiler::dropOldest()
    {
        if (entries.size() <= maxCachedEffects)
            return;
        entries.erase(std::min_element(
            entries.begin(), entries.end(), [](const auto& a, const auto& b) { return a.second.lastUse < b.second.lastUse; }));
    }

    void EffectCompiler::forgetEverything()
    {
        std::lock_guard<std::mutex> lock(mutex);
        entries.clear();
        generation++;
    }
} // namespace vkBasalt
