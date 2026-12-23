#ifndef SETTINGS_MANAGER_HPP_INCLUDED
#define SETTINGS_MANAGER_HPP_INCLUDED

#include <string>

#include "config_serializer.hpp"

namespace vkBasalt
{
    // Single source of truth for all vkBasalt settings.
    // Similar to EffectRegistry for effect parameters.
    //
    // Usage:
    // - Call initialize() once at startup to load from config
    // - Read/write settings directly via getters/setters
    // - Call save() to persist changes to vkBasalt.conf
    class SettingsManager
    {
    public:
        void initialize();
        bool isInitialized() const { return initialized; }
        bool save();

        bool getOverlayBlockInput() const { return settings.overlayBlockInput; }
        const std::string& getToggleKey() const { return settings.toggleKey; }
        const std::string& getReloadKey() const { return settings.reloadKey; }
        const std::string& getOverlayKey() const { return settings.overlayKey; }
        bool getEnableOnLaunch() const { return settings.enableOnLaunch; }
        bool getDepthCapture() const { return settings.depthCapture; }
        bool getAutoApply() const { return settings.autoApply; }
        int getAutoApplyDelay() const { return settings.autoApplyDelay; }
        bool getShowDebugWindow() const { return settings.showDebugWindow; }

        void setOverlayBlockInput(bool value) { settings.overlayBlockInput = value; }
        void setToggleKey(const std::string& value) { settings.toggleKey = value; }
        void setReloadKey(const std::string& value) { settings.reloadKey = value; }
        void setOverlayKey(const std::string& value) { settings.overlayKey = value; }
        void setEnableOnLaunch(bool value) { settings.enableOnLaunch = value; }
        void setDepthCapture(bool value) { settings.depthCapture = value; }
        void setAutoApply(bool value) { settings.autoApply = value; }
        void setAutoApplyDelay(int value) { settings.autoApplyDelay = value; }
        void setShowDebugWindow(bool value) { settings.showDebugWindow = value; }

    private:
        VkBasaltSettings settings;
        bool initialized = false;
    };

    extern SettingsManager& settingsManager;
} // namespace vkBasalt

#endif // SETTINGS_MANAGER_HPP_INCLUDED
