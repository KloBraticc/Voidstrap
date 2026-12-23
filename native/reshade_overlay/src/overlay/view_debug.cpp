#include "imgui_overlay.hpp"

#include "util.hpp"

#include "imgui/imgui.h"

namespace vkBasalt
{
    namespace
    {
        constexpr auto logReadInterval = std::chrono::milliseconds(250);

        ImVec4 levelColor(LogLevel level)
        {
            switch (level)
            {
                case LogLevel::Error: return ImVec4(1.0f, 0.35f, 0.35f, 1.0f);
                case LogLevel::Warn: return ImVec4(1.0f, 0.75f, 0.3f, 1.0f);
                case LogLevel::Info: return ImVec4(0.9f, 0.9f, 0.9f, 1.0f);
                default: return ImVec4(0.6f, 0.6f, 0.6f, 1.0f);
            }
        }
    } // namespace

    void ImGuiOverlay::drawDebugWindow()
    {
        ImGui::SetNextWindowSize(ImVec2(600.0f, 400.0f), ImGuiCond_FirstUseEver);
        if (ImGui::Begin("Debug Window") && ImGui::BeginTabBar("DebugTabs"))
        {
            if (ImGui::BeginTabItem("Effects"))
            {
                for (const auto& effect : session.effects().getAllEffects())
                {
                    if (!ImGui::TreeNode(effect->name.c_str()))
                        continue;
                    ImGui::Text("Type: %s", effect->effectType.c_str());
                    ImGui::TextWrapped("File: %s", effect->filePath.c_str());
                    ImGui::Text("Enabled: %s, loaded: %s", effect->enabled ? "yes" : "no", effect->loaded ? "yes" : "no");
                    if (effect->hasFailed())
                        ImGui::TextWrapped("Error: %s", effect->compileError.c_str());
                    for (const auto& parameter : effect->parameters)
                        for (const auto& [component, value] : parameter->serialize())
                            ImGui::Text("%s %s = %s", parameter->getTypeName(), component.empty() ? parameter->name.c_str() : component.c_str(), value.c_str());
                    ImGui::TreePop();
                }
                ImGui::EndTabItem();
            }
            if (ImGui::BeginTabItem("Log"))
            {
                drawLog();
                ImGui::EndTabItem();
            }
            ImGui::EndTabBar();
        }
        ImGui::End();
    }

    void ImGuiOverlay::drawLog()
    {
        const auto now = Clock::now();
        if (now >= nextLogRead)
        {
            nextLogRead = now + logReadInterval;
            logEntries  = Logger::getHistory();
        }
        ImGui::SetNextItemWidth(110.0f);
        ImGui::Combo("##level", &lowestLogLevel, "Trace\0Debug\0Info\0Warning\0Error\0");
        ImGui::SameLine();
        ImGui::SetNextItemWidth(200.0f);
        ImGui::InputTextWithHint("##logSearch", "Search...", logSearch.data(), logSearch.size());
        ImGui::SameLine();
        if (ImGui::Button("Clear"))
        {
            Logger::clearHistory();
            logEntries.clear();
        }

        const std::string search = toLower(logSearch.data());
        ImGui::BeginChild("LogContent", ImVec2(0.0f, 0.0f), ImGuiChildFlags_Borders, ImGuiWindowFlags_HorizontalScrollbar);
        for (const auto& entry : logEntries)
        {
            if (static_cast<int>(entry.level) < lowestLogLevel || (!search.empty() && toLower(entry.message).find(search) == std::string::npos))
                continue;
            ImGui::PushStyleColor(ImGuiCol_Text, levelColor(entry.level));
            ImGui::Text("[%s] %s", Logger::levelName(entry.level), entry.message.c_str());
            ImGui::PopStyleColor();
        }
        if (ImGui::GetScrollY() >= ImGui::GetScrollMaxY())
            ImGui::SetScrollHereY(1.0f);
        ImGui::EndChild();
    }
} // namespace vkBasalt
