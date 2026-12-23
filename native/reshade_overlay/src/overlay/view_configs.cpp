#include "imgui_overlay.hpp"

#include "config_serializer.hpp"

#include "imgui/imgui.h"

namespace vkBasalt
{
    void ImGuiOverlay::refreshConfigs()
    {
        configNames   = ConfigSerializer::listConfigs();
        defaultConfig = ConfigSerializer::getDefaultConfig();
        message.clear();
    }

    void ImGuiOverlay::drawConfigs()
    {
        if (ImGui::Button("Back"))
            homeView = HomeView::Effects;
        ImGui::SameLine();
        ImGui::TextDisabled("Click a config to load it");
        ImGui::Separator();

        std::string deleted;
        for (const auto& name : configNames)
        {
            ImGui::PushID(name.c_str());
            if (ImGui::Button("Set Default") && ConfigSerializer::setDefaultConfig(name))
                defaultConfig = name;
            ImGui::SameLine();
            if (ImGui::Button("Delete"))
                ImGui::OpenPopup("ConfirmDelete");
            if (ImGui::BeginPopup("ConfirmDelete"))
            {
                ImGui::Text("Delete %s?", name.c_str());
                if (ImGui::Button("Delete"))
                {
                    deleted = name;
                    ImGui::CloseCurrentPopup();
                }
                ImGui::SameLine();
                if (ImGui::Button("Cancel"))
                    ImGui::CloseCurrentPopup();
                ImGui::EndPopup();
            }
            ImGui::SameLine();
            if (ImGui::Selectable((name + (name == defaultConfig ? " (default)" : "")).c_str()))
            {
                session.openConfig(ConfigSerializer::getConfigsDir() + "/" + name + ".conf");
                homeView = HomeView::Effects;
            }
            ImGui::PopID();
        }
        if (configNames.empty())
            ImGui::TextDisabled("No saved configs");
        if (!deleted.empty() && ConfigSerializer::deleteConfig(deleted))
            refreshConfigs();
    }
} // namespace vkBasalt
