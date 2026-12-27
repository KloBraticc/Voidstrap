#include "effect_session.hpp"

#include <algorithm>
#include <cstdlib>
#include <filesystem>
#include <map>

#include "config_serializer.hpp"
#include "logger.hpp"
#include "settings_manager.hpp"
#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr auto configCheckInterval = std::chrono::milliseconds(250);
        constexpr auto leaderTimeout       = std::chrono::milliseconds(500);
    }

    EffectSession& EffectSession::instance()
    {
        static auto* const session = new EffectSession();
        return *session;
    }

    void EffectSession::initialize()
    {
        std::call_once(initialized, [this] {
            try
            {
                loadConfigs();
            }
            catch (const std::exception& e)
            {
                Logger::err(std::string("the settings could not be read: ") + e.what());
            }
            if (!baseConfig)
                baseConfig = std::make_shared<Config>("");
            if (!currentConfig)
                currentConfig = std::make_shared<Config>("");
        });
    }

    void EffectSession::loadConfigs()
    {
        ConfigSerializer::ensureConfigExists();
        settingsManager.initialize();
        baseConfig = std::make_shared<Config>();

        std::string path;
        if (const char* wanted = std::getenv("VKBASALT_CONFIG_FILE"))
            path = wanted;
        const std::string name = ConfigSerializer::getDefaultConfig();
        if (path.empty() && !name.empty())
            path = ConfigSerializer::getConfigsDir() + "/" + name + ".conf";
        std::error_code error;
        if (path.empty() || !std::filesystem::is_regular_file(path, error))
            path = baseConfig->getConfigFilePath();
        useConfig(path);

        enabled      = settingsManager.getEnableOnLaunch();
        depthCapture = settingsManager.getDepthCapture() && currentConfig->getOption<bool>("depthCapture", true);
        Logger::setHistoryEnabled(settingsManager.getShowDebugWindow());
        input.setGameBlocked(settingsManager.getOverlayBlockInput());
        registry.load(*currentConfig);
        Logger::info("using the config " + path);
    }

    void EffectSession::useConfig(const std::string& path)
    {
        auto config = std::make_shared<Config>(path);
        if (path != baseConfig->getConfigFilePath())
            config->setFallback(baseConfig);
        if (currentConfig && config->getConfigFilePath().empty())
            return;
        currentConfig = std::move(config);
        catalog.reset();

        const auto signal = currentConfig->getOption<std::string>("homeScreenSignal");
        if (signal.empty())
            homeScreen.reset();
        else if (!homeScreen || homeScreen->filePath() != signal)
            homeScreen = std::make_unique<HomeScreenSignal>(signal);
    }

    bool EffectSession::needsHomeScreen(const std::string& effect) const
    {
        const auto wanted = currentConfig->getOption<std::vector<std::string>>("homeScreenEffects");
        return std::find(wanted.begin(), wanted.end(), effect) != wanted.end();
    }

    void EffectSession::readConfigAgain()
    {
        baseConfig = std::make_shared<Config>(baseConfig->getConfigFilePath());
        useConfig(currentConfig->getConfigFilePath());
        registry.refresh(*currentConfig);
        registry.retryFailed(*currentConfig);
        applyNow();
    }

    void EffectSession::beginFrame(uint64_t renderer, bool effectsUseInput)
    {
        onHomeScreen   = homeScreen && homeScreen->isHome();
        const auto now = Clock::now();
        if (leader != renderer && now - lastLeaderFrame < leaderTimeout)
            return;
        leader          = renderer;
        lastLeaderFrame = now;
        input.update(effectsUseInput);
        if (!keysCaptured)
        {
            if (input.wasPressed(settingsManager.getToggleKey()))
                toggleEffects();
            if (!menuIsOff() && input.wasPressed(settingsManager.getReloadKey()))
                recompile();
            if (!menuIsOff() && input.wasPressed(settingsManager.getOverlayKey()))
                setMenuVisible(!menuOpen);
        }

        if (now >= nextConfigCheck)
        {
            nextConfigCheck = now + configCheckInterval;
            if (currentConfig->hasConfigChanged())
            {
                Logger::info("the config changed, applying it");
                readConfigAgain();
            }
        }
        if (applyAt && now >= *applyAt)
            applyNow();
    }

    ChainRequest EffectSession::chainRequest(const PictureFormat& picture) const
    {
        ChainRequest request;
        request.effects = registry.requests();
        request.picture = picture;
        request.config  = currentConfig;
        return request;
    }

    std::string EffectSession::configName() const
    {
        return std::filesystem::path(currentConfig->getConfigFilePath()).stem().string();
    }

    const std::vector<AvailableEffect>& EffectSession::availableEffects()
    {
        if (!catalog)
            catalog = findAvailableEffects(*currentConfig);
        return *catalog;
    }

    void EffectSession::setMenuVisible(bool visible)
    {
        menuOpen     = visible;
        keysCaptured = false;
        input.setMenuOpen(visible);
    }

    void EffectSession::changed()
    {
        if (settingsManager.getAutoApply())
            applyAt = Clock::now() + std::chrono::milliseconds(settingsManager.getAutoApplyDelay());
    }

    void EffectSession::applyNow()
    {
        applyAt.reset();
        currentRevision++;
    }

    void EffectSession::recompile()
    {
        ConfigSerializer::forgetShaderSearchPaths();
        recompileCount++;
        readConfigAgain();
    }

    void EffectSession::retryFailed()
    {
        ConfigSerializer::forgetShaderSearchPaths();
        recompileCount++;
        registry.retryFailed(*currentConfig);
        applyNow();
    }

    void EffectSession::openConfig(const std::string& path)
    {
        useConfig(path);
        registry.load(*currentConfig);
        applyNow();
        Logger::info("switched to the config " + path);
    }

    bool EffectSession::saveConfig(const std::string& name) const
    {
        std::vector<std::string>            disabled;
        std::vector<ConfigParam>            parameters;
        std::map<std::string, std::string>  sources;
        std::vector<PreprocessorDefinition> definitions;
        for (const auto& selected : registry.getSelectedEffects())
        {
            const EffectConfig* effect = registry.find(selected);
            if (effect == nullptr)
                continue;
            if (!effect->enabled)
                disabled.push_back(selected);
            const std::string source = effect->type == EffectType::BuiltIn ? effect->effectType : effect->filePath;
            if (!source.empty())
                sources[selected] = source;

            for (const auto& parameter : effect->parameters)
                for (const auto& [component, value] : parameter->serialize())
                    if (parameter->hasChanged() || currentConfig->hasOption(parameter->name))
                        parameters.push_back({selected, component.empty() ? parameter->name : component, value});
            for (const char* option : {"lutFile", "smaaEdgeDetection"})
            {
                const auto value = currentConfig->getOption<std::string>(selected + "." + option, currentConfig->getOption<std::string>(option));
                if (effect->type == EffectType::BuiltIn && !value.empty() && std::string(option).starts_with(effect->effectType))
                    parameters.push_back({selected, option, value});
            }

            std::string chosen;
            bool        isDefault = true;
            for (const auto& technique : effect->techniques)
            {
                const auto& names  = effect->chosenTechniques;
                const bool  active = std::find(names.begin(), names.end(), technique.name) != names.end();
                isDefault          = isDefault && active == technique.enabledByDefault;
                if (active)
                    chosen += (chosen.empty() ? "" : ":") + technique.name;
            }
            if (!isDefault)
                parameters.push_back({selected, "techniques", chosen});
            definitions.insert(definitions.end(), effect->preprocessorDefs.begin(), effect->preprocessorDefs.end());
        }
        return ConfigSerializer::saveConfig(name, registry.getSelectedEffects(), disabled, parameters, sources, definitions);
    }

    void EffectSession::settingsChanged()
    {
        settingsManager.save();
        input.setGameBlocked(settingsManager.getOverlayBlockInput());
        Logger::setHistoryEnabled(settingsManager.getShowDebugWindow());
    }

    void EffectSession::shaderPathsChanged()
    {
        ConfigSerializer::forgetShaderSearchPaths();
        catalog.reset();
    }
} // namespace vkBasalt
