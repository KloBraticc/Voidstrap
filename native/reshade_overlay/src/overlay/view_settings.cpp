#include "imgui_overlay.hpp"

#include "settings_manager.hpp"

#include "imgui/imgui.h"

namespace vkBasalt
{
    void ImGuiOverlay::drawKeyBinding(KeyBinding binding, const char* label, const std::string& key)
    {
        const bool isListening = listeningFor == binding;
        ImGui::TextUnformatted(label);
        ImGui::SameLine(150.0f);
        ImGui::PushID(label);
        if (ImGui::Button(isListening ? "Press a key..." : key.c_str(), ImVec2(130.0f, 0.0f)))
            listeningFor = isListening ? KeyBinding::None : binding;
        ImGui::PopID();

        const std::string pressed = session.gameInput().pressedKeyName();
        if (!isListening || pressed.empty())
            return;
        listeningFor = KeyBinding::None;
        if (pressed == "Escape")
            return;
        switch (binding)
        {
            case KeyBinding::Toggle: settingsManager.setToggleKey(pressed); break;
            case KeyBinding::Reload: settingsManager.setReloadKey(pressed); break;
            case KeyBinding::Overlay: settingsManager.setOverlayKey(pressed); break;
            case KeyBinding::None: break;
        }
        session.settingsChanged();
    }

    void ImGuiOverlay::drawSettings()
    {
        ImGui::BeginChild("SettingsContent");
        const auto option = [this](const char* label, const char* tooltip, bool value, void (SettingsManager::*store)(bool)) {
            if (ImGui::Checkbox(label, &value))
            {
                (settingsManager.*store)(value);
                session.settingsChanged();
            }
            if (ImGui::IsItemHovered())
                ImGui::SetTooltip("%s", tooltip);
        };

        ImGui::SeparatorText("Key Bindings");
        ImGui::TextDisabled("Click a button and press a key. Escape cancels.");
        drawKeyBinding(KeyBinding::Toggle, "Toggle Effects", settingsManager.getToggleKey());
        drawKeyBinding(KeyBinding::Reload, "Reload Effects", settingsManager.getReloadKey());
        drawKeyBinding(KeyBinding::Overlay, "Open Menu", settingsManager.getOverlayKey());

        ImGui::SeparatorText("Menu");
        option("Block Input While the Menu Is Open",
               "Keeps the keyboard and mouse away from the game.\nThis also blocks input for every other window until the menu closes.",
               settingsManager.getOverlayBlockInput(),
               &SettingsManager::setOverlayBlockInput);
        option("Apply Changes Automatically",
               "Applies changes after a short delay.\nTurn this off to use the Apply button.",
               settingsManager.getAutoApply(),
               &SettingsManager::setAutoApply);
        if (settingsManager.getAutoApply())
        {
            int delay = settingsManager.getAutoApplyDelay();
            ImGui::SetNextItemWidth(160.0f);
            if (ImGui::SliderInt("Delay", &delay, 20, 1000, "%d ms", ImGuiSliderFlags_AlwaysClamp))
                settingsManager.setAutoApplyDelay(delay);
            if (ImGui::IsItemDeactivatedAfterEdit())
                session.settingsChanged();
        }

        ImGui::SeparatorText("Startup");
        option("Enable Effects on Launch",
               "Turn this off to start without effects until you press the toggle key.",
               settingsManager.getEnableOnLaunch(),
               &SettingsManager::setEnableOnLaunch);
        option("Depth Capture (requires restart)",
               "Lets effects read the depth of the scene.",
               settingsManager.getDepthCapture(),
               &SettingsManager::setDepthCapture);

        ImGui::SeparatorText("Debug");
        option("Show Debug Window", "Shows the loaded effects and the log.", settingsManager.getShowDebugWindow(), &SettingsManager::setShowDebugWindow);
        ImGui::EndChild();
    }
} // namespace vkBasalt
