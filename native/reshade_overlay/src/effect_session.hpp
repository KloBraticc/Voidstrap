#ifndef EFFECT_SESSION_HPP_INCLUDED
#define EFFECT_SESSION_HPP_INCLUDED

#include <chrono>
#include <cstdint>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

#include "config.hpp"
#include "effects/effect_catalog.hpp"
#include "effects/effect_library.hpp"
#include "effects/effect_registry.hpp"
#include "game_input.hpp"
#include "home_screen_signal.hpp"

namespace vkBasalt
{
    class EffectSession
    {
    public:
        static EffectSession& instance();

        void initialize();
        bool capturesDepth() const { return depthCapture; }

        void beginFrame(uint64_t renderer, bool effectsUseInput);

        bool         effectsEnabled() const { return enabled; }
        bool         menuVisible() const { return menuOpen; }
        bool         homeScreenVisible() const { return onHomeScreen; }
        bool         needsHomeScreen(const std::string& effect) const;
        uint64_t     revision() const { return currentRevision; }
        uint64_t     recompilations() const { return recompileCount; }
        ChainRequest chainRequest(const PictureFormat& picture) const;

        EffectRegistry&    effects() { return registry; }
        GameInput&         gameInput() { return input; }
        const Config&      config() const { return *currentConfig; }
        std::string        configName() const;
        const std::vector<AvailableEffect>& availableEffects();

        void toggleEffects() { enabled = !enabled; }
        void setMenuVisible(bool visible);
        void setKeysCaptured(bool captured) { keysCaptured = captured; }
        void changed();
        void applyNow();
        void recompile();
        void retryFailed();
        void openConfig(const std::string& path);
        bool saveConfig(const std::string& name) const;
        void settingsChanged();
        void shaderPathsChanged();

    private:
        using Clock = std::chrono::steady_clock;

        std::once_flag                              initialized;
        std::shared_ptr<const Config>               baseConfig;
        std::shared_ptr<Config>                     currentConfig;
        EffectRegistry                              registry;
        GameInput                                   input;
        std::unique_ptr<HomeScreenSignal>           homeScreen;
        std::optional<std::vector<AvailableEffect>> catalog;
        Clock::time_point                           nextConfigCheck = {};
        std::optional<Clock::time_point>            applyAt;
        Clock::time_point                           lastLeaderFrame = {};
        uint64_t                                    leader          = 0;
        uint64_t                                    currentRevision = 1;
        uint64_t                                    recompileCount  = 0;
        bool                                        depthCapture    = false;
        bool                                        enabled         = true;
        bool                                        menuOpen        = false;
        bool                                        keysCaptured    = false;
        bool                                        onHomeScreen    = false;

        void loadConfigs();
        void readConfigAgain();
        void useConfig(const std::string& path);
    };
} // namespace vkBasalt

#endif // EFFECT_SESSION_HPP_INCLUDED
