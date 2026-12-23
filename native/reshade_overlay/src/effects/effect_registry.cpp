#include "effect_registry.hpp"

#include <algorithm>
#include <filesystem>

#include "builtin/builtin_effects.hpp"
#include "config_serializer.hpp"
#include "logger.hpp"

namespace vkBasalt
{
    namespace
    {
        bool fileExists(const std::string& path)
        {
            std::error_code error;
            return !path.empty() && std::filesystem::is_regular_file(path, error);
        }

        std::string findShader(const std::string& name)
        {
            const auto paths = ConfigSerializer::shaderSearchPaths();
            for (const auto& directory : paths->shaders)
                for (const auto& path : {directory + "/" + name + ".fx", directory + "/" + name})
                    if (fileExists(path))
                        return path;
            return "";
        }

        std::unique_ptr<EffectConfig> resolve(const std::string& name, const std::string& source, const Config& config)
        {
            auto effect  = std::make_unique<EffectConfig>();
            effect->name = name;

            const std::string stored = config.getOption<std::string>(name);
            for (const auto& type : {source, stored, name})
            {
                if (!isBuiltInEffect(type))
                    continue;
                effect->effectType = type;
                effect->parameters = builtInParameters(type);
                return effect;
            }

            effect->type = EffectType::ReShade;
            for (const auto& path : {source, stored})
                if (effect->filePath.empty() && fileExists(path))
                    effect->filePath = path;
            for (const auto& wanted : {source, name})
                if (effect->filePath.empty() && !wanted.empty())
                    effect->filePath = findShader(wanted);
            effect->effectType = std::filesystem::path(effect->filePath).stem().string();
            if (effect->filePath.empty())
            {
                effect->compileError = "The shader file was not found.";
                Logger::err("the shader file of " + name + " was not found");
            }
            return effect;
        }

        void applyDefinitions(EffectConfig& effect, const Config& config)
        {
            for (auto& definition : effect.preprocessorDefs)
                definition.value = config.getOption<std::string>(effect.name + "@" + definition.name, definition.value);
            const auto techniques = config.getOption<std::vector<std::string>>(effect.name + ".techniques");
            if (!techniques.empty())
                effect.chosenTechniques = techniques;
        }
    } // namespace

    void EffectRegistry::load(const Config& config)
    {
        effects.clear();
        refresh(config);
    }

    void EffectRegistry::refresh(const Config& config)
    {
        const auto disabled = config.getOption<std::vector<std::string>>("disabledEffects");
        selectedEffects.clear();
        for (const auto& name : config.getOption<std::vector<std::string>>("effects"))
        {
            if (std::find(selectedEffects.begin(), selectedEffects.end(), name) != selectedEffects.end())
                continue;
            selectedEffects.push_back(name);

            auto          wanted = resolve(name, "", config);
            EffectConfig* known  = find(name);
            if (known == nullptr)
            {
                effects.push_back(std::move(wanted));
                known = effects.back().get();
            }
            else if (known->filePath != wanted->filePath || known->effectType != wanted->effectType)
            {
                *known = std::move(*wanted);
            }
            known->enabled = std::find(disabled.begin(), disabled.end(), name) == disabled.end();
            if (!known->loaded)
                continue;
            for (const auto& parameter : known->parameters)
                applyConfig(*parameter, config, name, known->type == EffectType::BuiltIn);
            applyDefinitions(*known, config);
        }
    }

    EffectConfig* EffectRegistry::find(const std::string& name) const
    {
        const auto known = std::find_if(effects.begin(), effects.end(), [&name](const auto& effect) { return effect->name == name; });
        return known != effects.end() ? known->get() : nullptr;
    }

    EffectConfig& EffectRegistry::ensureEffect(const std::string& name, const std::string& source, const Config& config)
    {
        EffectConfig* known = find(name);
        if (known != nullptr && (source.empty() || source == known->filePath || source == known->effectType))
            return *known;
        auto effect = resolve(name, source, config);
        if (known != nullptr)
        {
            *known = std::move(*effect);
            return *known;
        }
        effects.push_back(std::move(effect));
        return *effects.back();
    }

    std::string EffectRegistry::freeName(const std::string& name) const
    {
        const auto isUsed = [this](const std::string& wanted) {
            return std::find(selectedEffects.begin(), selectedEffects.end(), wanted) != selectedEffects.end();
        };
        std::string result = name;
        for (int copy = 2; isUsed(result); copy++)
            result = name + "." + std::to_string(copy);
        return result;
    }

    void EffectRegistry::retryFailed(const Config& config)
    {
        for (auto& effect : effects)
        {
            if (!effect->hasFailed())
                continue;
            effect->compileError.clear();
            if (effect->type != EffectType::ReShade || !effect->filePath.empty())
                continue;
            const bool enabled = effect->enabled;
            effect             = resolve(effect->name, "", config);
            effect->enabled    = enabled;
        }
    }

    std::vector<EffectRequest> EffectRegistry::requests() const
    {
        std::vector<EffectRequest> requests;
        for (const auto& name : selectedEffects)
        {
            const EffectConfig* effect = find(name);
            if (effect == nullptr || (effect->type == EffectType::ReShade && effect->filePath.empty()))
                continue;

            EffectRequest request;
            request.name       = name;
            request.type       = effect->effectType;
            request.path       = effect->filePath;
            request.enabled    = effect->enabled;
            request.loaded     = effect->loaded;
            request.techniques = effect->chosenTechniques;
            if (effect->loaded)
                request.values = valuesOf(effect->parameters);
            for (const auto& definition : effect->preprocessorDefs)
                if (definition.hasChanged())
                    request.definitions.push_back({definition.name, definition.value});
            requests.push_back(std::move(request));
        }
        return requests;
    }

    void EffectRegistry::merge(ChainResult& result)
    {
        for (auto& built : result.effects)
        {
            EffectConfig* effect = find(built.name);
            if (effect == nullptr)
                continue;
            effect->compileError = built.error;
            effect->warnings     = built.warnings;
            if (built.parameters.empty() && built.techniques.empty() && !built.error.empty())
                continue;

            if (effect->loaded)
            {
                applyValues(built.parameters, valuesOf(effect->parameters));
                for (auto& definition : built.definitions)
                    for (const auto& known : effect->preprocessorDefs)
                        if (known.name == definition.name)
                            definition.value = known.value;
            }
            const bool keepsTechniques = std::any_of(built.techniques.begin(), built.techniques.end(), [effect](const TechniqueInfo& technique) {
                return std::find(effect->chosenTechniques.begin(), effect->chosenTechniques.end(), technique.name) != effect->chosenTechniques.end();
            });
            if (!effect->loaded || !keepsTechniques)
                effect->chosenTechniques = std::move(built.chosenTechniques);
            effect->parameters       = std::move(built.parameters);
            effect->preprocessorDefs = std::move(built.definitions);
            effect->techniques       = std::move(built.techniques);
            effect->loaded           = true;
        }
    }
} // namespace vkBasalt
