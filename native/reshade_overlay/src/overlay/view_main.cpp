#include "imgui_overlay.hpp"

#include <algorithm>
#include <cstdio>

#include "config_serializer.hpp"
#include "params/field_editor.hpp"
#include "settings_manager.hpp"
#include "util.hpp"

#include "imgui/imgui.h"

namespace vkBasalt
{
    namespace
    {
        const ImVec4 errorColor(1.0f, 0.35f, 0.35f, 1.0f);
        const ImVec4 warningColor(1.0f, 0.75f, 0.3f, 1.0f);

        void showTooltip(const std::string& text)
        {
            if (text.empty() || !ImGui::IsItemHovered(ImGuiHoveredFlags_DelayNormal))
                return;
            ImGui::BeginTooltip();
            ImGui::PushTextWrapPos(ImGui::GetFontSize() * 40.0f);
            ImGui::TextUnformatted(text.c_str());
            ImGui::PopTextWrapPos();
            ImGui::EndTooltip();
        }
    } // namespace

    void ImGuiOverlay::drawHome()
    {
        drawConfigBar();
        ImGui::Separator();

        const bool enabled = session.effectsEnabled();
        if (ImGui::Button(enabled ? "Effects ON" : "Effects OFF"))
            session.toggleEffects();
        ImGui::SameLine();
        ImGui::TextDisabled("(%s)", settingsManager.getToggleKey().c_str());
        ImGui::SameLine();
        if (ImGui::Button("Add Effects..."))
        {
            insertPosition = session.effects().getSelectedEffects().size();
            homeView       = HomeView::AddEffects;
        }
        ImGui::SameLine();
        if (ImGui::Button("Clear All"))
        {
            session.effects().setSelectedEffects({});
            session.changed();
        }

        const float footer = ImGui::GetFrameHeightWithSpacing() + ImGui::GetStyle().ItemSpacing.y;
        ImGui::BeginChild("HomeContent", ImVec2(0.0f, -footer));
        drawEffectList();
        ImGui::Separator();
        drawActiveEffects();
        ImGui::EndChild();

        ImGui::Separator();
        bool autoApply = settingsManager.getAutoApply();
        if (ImGui::Checkbox("Apply automatically", &autoApply))
        {
            settingsManager.setAutoApply(autoApply);
            session.settingsChanged();
            session.changed();
        }
        ImGui::SameLine();
        ImGui::BeginDisabled(autoApply);
        if (ImGui::Button("Apply"))
            session.applyNow();
        ImGui::EndDisabled();
    }

    void ImGuiOverlay::drawConfigBar()
    {
        const std::string& path = session.config().getConfigFilePath();
        if (shownConfig != path)
        {
            shownConfig           = path;
            const bool isSaved    = path.find("/configs/") != std::string::npos;
            const std::string own = isSaved ? session.configName() : "";
            std::snprintf(configName.data(), configName.size(), "%s", own.c_str());
        }
        ImGui::SetNextItemWidth(ImGui::GetContentRegionAvail().x * 0.5f);
        ImGui::InputTextWithHint("##configName", "Config name", configName.data(), configName.size());
        ImGui::SameLine();
        const bool isValid = ConfigSerializer::isValidConfigName(configName.data());
        ImGui::BeginDisabled(!isValid);
        if (ImGui::Button("Save"))
            message = session.saveConfig(configName.data()) ? "Saved" : "The config could not be saved";
        ImGui::EndDisabled();
        ImGui::SameLine();
        if (ImGui::Button("..."))
        {
            refreshConfigs();
            homeView = HomeView::Configs;
        }
        showTooltip("Manage configs");
        if (!message.empty())
        {
            ImGui::SameLine();
            ImGui::TextDisabled("%s", message.c_str());
        }
    }

    void ImGuiOverlay::drawEffectList()
    {
        ImGui::SetNextItemWidth(-1.0f);
        ImGui::InputTextWithHint("##effectSearch", "Search effects...", effectSearch.data(), effectSearch.size());
        const std::string search = toLower(effectSearch.data());

        EffectRegistry&                     registry = session.effects();
        std::vector<const AvailableEffect*> shown;
        for (const auto& effect : session.availableEffects())
            if (search.empty() || effect.searchText.find(search) != std::string::npos)
                shown.push_back(&effect);

        const auto selectedName = [&registry](const AvailableEffect& effect) -> std::string {
            for (const auto& name : registry.getSelectedEffects())
            {
                const EffectConfig* known = registry.find(name);
                if (known != nullptr && (known->filePath == effect.path || (known->filePath.empty() && known->effectType == effect.path)))
                    return name;
            }
            return "";
        };

        ImGui::BeginChild("AvailableEffects", ImVec2(0.0f, 180.0f), ImGuiChildFlags_Borders | ImGuiChildFlags_ResizeY);
        const AvailableEffect* clicked = nullptr;
        ImGuiListClipper       clipper;
        clipper.Begin(static_cast<int>(shown.size()));
        while (clipper.Step())
        {
            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                bool selected = !selectedName(*shown[i]).empty();
                ImGui::PushID(i);
                if (ImGui::Checkbox(shown[i]->name.c_str(), &selected))
                    clicked = shown[i];
                ImGui::PopID();
            }
        }
        if (shown.empty())
            ImGui::TextDisabled("No effects found");
        ImGui::EndChild();
        if (clicked == nullptr)
            return;

        const std::string known = selectedName(*clicked);
        if (known.empty())
        {
            insertPosition = registry.getSelectedEffects().size();
            addEffect(clicked->name, clicked->path);
            return;
        }
        auto names = registry.getSelectedEffects();
        std::erase(names, known);
        registry.setSelectedEffects(std::move(names));
        session.changed();
    }

    void ImGuiOverlay::drawActiveEffects()
    {
        auto names = session.effects().getSelectedEffects();
        if (names.empty())
            ImGui::TextDisabled("No effects are active. Tick one above to start.");
        for (size_t i = 0; i < names.size(); i++)
        {
            ImGui::PushID(names[i].c_str());
            const bool listChanged = drawActiveEffect(i, names);
            ImGui::PopID();
            if (!listChanged)
                continue;
            session.effects().setSelectedEffects(std::move(names));
            session.changed();
            return;
        }
    }

    bool ImGuiOverlay::drawActiveEffect(size_t index, std::vector<std::string>& names)
    {
        const std::string name   = names[index];
        EffectConfig*     effect = session.effects().find(name);
        if (effect == nullptr)
            return false;

        if (ImGui::Checkbox("##enabled", &effect->enabled))
            session.changed();
        ImGui::SameLine();
        if (effect->hasFailed())
            ImGui::PushStyleColor(ImGuiCol_Text, errorColor);
        const std::string label = displayName(name) + (effect->hasFailed() ? " (FAILED)" : !effect->loaded ? " (Loading)" : "");
        const bool        open  = ImGui::TreeNodeEx("##effect", ImGuiTreeNodeFlags_SpanAvailWidth, "%s", label.c_str());
        if (effect->hasFailed())
            ImGui::PopStyleColor();

        bool listChanged = false;
        if (ImGui::BeginDragDropSource())
        {
            ImGui::SetDragDropPayload("ACTIVE_EFFECT", &index, sizeof(index));
            ImGui::TextUnformatted(label.c_str());
            ImGui::EndDragDropSource();
        }
        if (ImGui::BeginDragDropTarget())
        {
            const ImGuiPayload* payload = ImGui::AcceptDragDropPayload("ACTIVE_EFFECT");
            const size_t        from    = payload != nullptr ? *static_cast<const size_t*>(payload->Data) : names.size();
            if (from < names.size() && from != index)
            {
                const std::string moved = names[from];
                names.erase(names.begin() + static_cast<std::ptrdiff_t>(from));
                names.insert(names.begin() + static_cast<std::ptrdiff_t>(index), moved);
                listChanged = true;
            }
            ImGui::EndDragDropTarget();
        }
        if (ImGui::BeginPopupContextItem("##effectMenu"))
        {
            if (ImGui::MenuItem(effect->enabled ? "Disable" : "Enable"))
            {
                effect->enabled = !effect->enabled;
                session.changed();
            }
            if (ImGui::MenuItem("Reset to Defaults"))
            {
                for (const auto& parameter : effect->parameters)
                    parameter->resetToDefault();
                for (auto& definition : effect->preprocessorDefs)
                    definition.value = definition.defaultValue;
                session.changed();
            }
            if (ImGui::MenuItem("Insert effects here..."))
            {
                insertPosition = index;
                homeView       = HomeView::AddEffects;
            }
            if (!listChanged && ImGui::MenuItem("Remove"))
            {
                names.erase(names.begin() + static_cast<std::ptrdiff_t>(index));
                listChanged = true;
            }
            ImGui::EndPopup();
        }
        if (open)
        {
            drawEffectDetails(*effect);
            ImGui::TreePop();
        }
        return listChanged;
    }

    void ImGuiOverlay::drawEffectDetails(EffectConfig& effect)
    {
        if (effect.hasFailed())
        {
            ImGui::PushStyleColor(ImGuiCol_Text, errorColor);
            ImGui::TextWrapped("%s", effect.compileError.c_str());
            ImGui::PopStyleColor();
            if (ImGui::Button("Retry"))
                session.retryFailed();
        }
        else if (!effect.warnings.empty() && ImGui::TreeNode("Warnings"))
        {
            ImGui::PushStyleColor(ImGuiCol_Text, warningColor);
            ImGui::TextWrapped("%s", effect.warnings.c_str());
            ImGui::PopStyleColor();
            ImGui::TreePop();
        }
        drawTechniques(effect);
        drawDefinitions(effect);
        if (editParameters(effect.parameters))
            session.changed();
        if (effect.loaded && effect.parameters.empty())
            ImGui::TextDisabled("This effect has no settings");
    }

    void ImGuiOverlay::drawTechniques(EffectConfig& effect)
    {
        const auto visible =
            std::count_if(effect.techniques.begin(), effect.techniques.end(), [](const TechniqueInfo& technique) { return !technique.hidden; });
        if (visible < 2 || !ImGui::TreeNode("Techniques"))
            return;
        for (const auto& technique : effect.techniques)
        {
            if (technique.hidden)
                continue;
            auto&      chosen = effect.chosenTechniques;
            const auto known  = std::find(chosen.begin(), chosen.end(), technique.name);
            bool       active = known != chosen.end();
            ImGui::BeginDisabled(active && chosen.size() == 1);
            if (ImGui::Checkbox((technique.label.empty() ? technique.name : technique.label).c_str(), &active))
            {
                if (active)
                    chosen.push_back(technique.name);
                else
                    chosen.erase(known);
                session.changed();
            }
            ImGui::EndDisabled();
            showTooltip(technique.tooltip);
        }
        ImGui::TreePop();
    }

    void ImGuiOverlay::drawDefinitions(EffectConfig& effect)
    {
        if (effect.preprocessorDefs.empty() || !ImGui::TreeNode("Preprocessor Definitions"))
            return;
        ImGui::PushStyleColor(ImGuiCol_ChildBg, ImVec4(0.05f, 0.05f, 0.05f, 0.5f));
        ImGui::BeginChild("Definitions", ImVec2(0.0f, 0.0f), ImGuiChildFlags_AutoResizeY | ImGuiChildFlags_AlwaysUseWindowPadding);
        for (auto& definition : effect.preprocessorDefs)
        {
            char text[256];
            std::snprintf(text, sizeof(text), "%s", definition.value.c_str());
            ImGui::PushID(definition.name.c_str());
            ImGui::SetNextItemWidth(ImGui::GetContentRegionAvail().x * 0.35f);
            const bool entered = ImGui::InputText(definition.name.c_str(), text, sizeof(text), ImGuiInputTextFlags_EnterReturnsTrue);
            if ((entered || ImGui::IsItemDeactivatedAfterEdit()) && definition.value != text)
            {
                definition.value = text;
                session.changed();
            }
            if (definition.hasChanged())
            {
                ImGui::SameLine();
                if (ImGui::SmallButton("Reset"))
                {
                    definition.value = definition.defaultValue;
                    session.changed();
                }
            }
            ImGui::PopID();
        }
        ImGui::EndChild();
        ImGui::PopStyleColor();
        ImGui::TreePop();
    }
} // namespace vkBasalt
