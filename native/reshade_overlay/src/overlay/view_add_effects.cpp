#include "imgui_overlay.hpp"

#include <algorithm>

#include "effects/builtin/builtin_effects.hpp"
#include "util.hpp"

#include "imgui/imgui.h"

namespace vkBasalt
{
    void ImGuiOverlay::addEffect(const std::string& name, const std::string& source)
    {
        EffectRegistry&   registry = session.effects();
        const std::string free     = registry.freeName(name);
        registry.ensureEffect(free, source, session.config()).enabled = true;
        auto names     = registry.getSelectedEffects();
        insertPosition = std::min(insertPosition, names.size());
        names.insert(names.begin() + static_cast<std::ptrdiff_t>(insertPosition), free);
        insertPosition++;
        registry.setSelectedEffects(std::move(names));
        session.changed();
    }

    void ImGuiOverlay::drawAddEffects()
    {
        if (ImGui::Button("Done") || ImGui::IsKeyPressed(ImGuiKey_Escape))
            homeView = HomeView::Effects;
        ImGui::SameLine();
        ImGui::SetNextItemWidth(-1.0f);
        ImGui::InputTextWithHint("##addSearch", "Search effects...", addSearch.data(), addSearch.size());
        const std::string search = toLower(addSearch.data());

        const float half = ImGui::GetContentRegionAvail().x * 0.5f;
        ImGui::BeginChild("AddableEffects", ImVec2(half, 0.0f), ImGuiChildFlags_Borders);
        ImGui::TextDisabled("Click to add");
        for (const auto& type : builtInEffectTypes())
            if (type != "lut" && (search.empty() || type.find(search) != std::string::npos) && ImGui::Selectable((type + " (built in)").c_str()))
                addEffect(type, type);
        ImGui::Separator();
        std::vector<const AvailableEffect*> shown;
        for (const auto& effect : session.availableEffects())
            if (search.empty() || effect.searchText.find(search) != std::string::npos)
                shown.push_back(&effect);
        const AvailableEffect* clicked = nullptr;
        ImGuiListClipper       clipper;
        clipper.Begin(static_cast<int>(shown.size()));
        while (clipper.Step())
            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                if (ImGui::Selectable(shown[i]->name.c_str()))
                    clicked = shown[i];
        if (clicked != nullptr)
            addEffect(clicked->name, clicked->path);
        ImGui::EndChild();

        ImGui::SameLine();
        ImGui::BeginChild("ChosenEffects", ImVec2(0.0f, 0.0f), ImGuiChildFlags_Borders);
        ImGui::TextDisabled("Active, in order");
        auto   names   = session.effects().getSelectedEffects();
        size_t removed = names.size();
        for (size_t i = 0; i < names.size(); i++)
        {
            ImGui::PushID(static_cast<int>(i));
            if (i == insertPosition)
                ImGui::SeparatorText("New effects go here");
            if (ImGui::SmallButton("X"))
                removed = i;
            ImGui::SameLine();
            if (ImGui::Selectable(displayName(names[i]).c_str()))
                insertPosition = i;
            ImGui::PopID();
        }
        ImGui::EndChild();
        if (removed == names.size())
            return;
        names.erase(names.begin() + static_cast<std::ptrdiff_t>(removed));
        if (insertPosition > removed)
            insertPosition--;
        session.effects().setSelectedEffects(std::move(names));
        session.changed();
    }
} // namespace vkBasalt
