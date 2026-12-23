#include "field_editor.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>

#include "imgui/imgui.h"

namespace vkBasalt
{
    namespace
    {
        using Components = std::array<uint32_t, 4>;

        ImGuiDataType dataTypeOf(ParamType type)
        {
            switch (type)
            {
                case ParamType::Float:
                case ParamType::FloatVec: return ImGuiDataType_Float;
                case ParamType::Uint:
                case ParamType::UintVec: return ImGuiDataType_U32;
                default: return ImGuiDataType_S32;
            }
        }

        bool chooseItem(const EffectParam& parameter, const char* label, uint32_t& bits)
        {
            const int count   = static_cast<int>(parameter.items.size());
            int       current = static_cast<int>(bits);
            bool      changed = false;
            if (parameter.uiType == "radio")
            {
                ImGui::TextUnformatted(label);
                for (int i = 0; i < count; i++)
                {
                    ImGui::PushID(i);
                    changed |= ImGui::RadioButton(parameter.items[i].c_str(), &current, i);
                    ImGui::PopID();
                }
            }
            else
            {
                const char* preview = current >= 0 && current < count ? parameter.items[current].c_str() : "";
                if (ImGui::BeginCombo(label, preview))
                {
                    for (int i = 0; i < count; i++)
                    {
                        ImGui::PushID(i);
                        if (ImGui::Selectable(parameter.items[i].c_str(), i == current))
                        {
                            current = i;
                            changed = true;
                        }
                        ImGui::PopID();
                    }
                    ImGui::EndCombo();
                }
            }
            if (changed)
                bits = static_cast<uint32_t>(current);
            return changed;
        }

        bool editSwitch(const EffectParam& parameter, const char* label, uint32_t& bits)
        {
            bool value   = bits != 0;
            bool changed = false;
            if (parameter.uiType == "button")
            {
                changed = ImGui::Button(label);
                value   = changed ? !value : value;
            }
            else if (parameter.items.size() >= 2)
            {
                return chooseItem(parameter, label, bits);
            }
            else
            {
                changed = ImGui::Checkbox(label, &value);
            }
            bits = value ? 1 : 0;
            return changed;
        }

        bool editNumbers(const EffectParam& parameter, const char* label, Components& values)
        {
            const ImGuiDataType type    = dataTypeOf(parameter.getType());
            const bool          isFloat = type == ImGuiDataType_Float;
            const int           count   = static_cast<int>(parameter.getComponentCount());
            const char*         format  = isFloat ? (parameter.step > 0.0f && parameter.step < 0.001f ? "%.5f" : "%.3f") : nullptr;
            const bool          slides  = parameter.hasRange && parameter.uiType != "drag" && parameter.uiType != "input";
            bool                changed = false;

            ImGui::BeginGroup();
            const float gap   = ImGui::GetStyle().ItemInnerSpacing.x;
            const float width = (ImGui::CalcItemWidth() - gap * static_cast<float>(count - 1)) / static_cast<float>(count);
            for (int i = 0; i < count; i++)
            {
                const uint32_t lowest  = parameter.getMinimumBits(i);
                const uint32_t highest = parameter.getMaximumBits(i);
                const float    speed   = parameter.step > 0.0f ? parameter.step : isFloat ? 0.005f : 0.1f;
                bool           edited  = false;
                ImGui::PushID(i);
                if (i > 0)
                    ImGui::SameLine(0.0f, gap);
                ImGui::SetNextItemWidth(width);
                if (slides)
                    edited = ImGui::SliderScalar("##value", type, &values[i], &lowest, &highest, format, ImGuiSliderFlags_AlwaysClamp);
                else if (parameter.uiType == "input")
                    edited = ImGui::InputScalar("##value", type, &values[i], nullptr, nullptr, format);
                else
                    edited = ImGui::DragScalar("##value",
                                               type,
                                               &values[i],
                                               speed,
                                               parameter.hasRange ? &lowest : nullptr,
                                               parameter.hasRange ? &highest : nullptr,
                                               format);
                if (edited && slides && isFloat && parameter.step > 0.0f)
                {
                    const float start   = std::bit_cast<float>(lowest);
                    const float rounded = start + std::round((std::bit_cast<float>(values[i]) - start) / parameter.step) * parameter.step;
                    values[i]           = std::bit_cast<uint32_t>(std::min(rounded, std::bit_cast<float>(highest)));
                }
                changed |= edited;
                ImGui::PopID();
            }
            ImGui::SameLine(0.0f, gap);
            ImGui::TextUnformatted(label);
            ImGui::EndGroup();
            return changed;
        }

        bool editColor(const EffectParam& parameter, const char* label, Components& values)
        {
            auto  colors  = std::bit_cast<std::array<float, 4>>(values);
            bool  changed = parameter.getComponentCount() == 4 ? ImGui::ColorEdit4(label, colors.data(), ImGuiColorEditFlags_AlphaBar)
                                                               : ImGui::ColorEdit3(label, colors.data());
            values        = std::bit_cast<Components>(colors);
            return changed;
        }

        bool beginCategory(const EffectParam& parameter)
        {
            if (parameter.category.empty())
                return true;
            ImGui::PushStyleColor(ImGuiCol_Header, ImVec4(0.2f, 0.2f, 0.25f, 0.6f));
            const bool open =
                ImGui::CollapsingHeader(parameter.category.c_str(), parameter.categoryClosed ? 0 : ImGuiTreeNodeFlags_DefaultOpen);
            ImGui::PopStyleColor();
            return open;
        }
    } // namespace

    bool editParameter(EffectParam& parameter)
    {
        const ParamType type  = parameter.getType();
        const uint32_t  count = parameter.getComponentCount();
        const char*     label = parameter.label.empty() ? parameter.name.c_str() : parameter.label.c_str();
        Components      values = {};
        for (uint32_t i = 0; i < count; i++)
            values[i] = parameter.getComponentBits(i);

        for (int i = 0; i < std::min(parameter.spacing, 10); i++)
            ImGui::Spacing();
        if (!parameter.text.empty())
            ImGui::TextWrapped("%s", parameter.text.c_str());

        ImGui::PushID(parameter.name.c_str());
        bool changed = false;
        if (type == ParamType::Bool)
            changed = editSwitch(parameter, label, values[0]);
        else if (!parameter.items.empty() && count == 1 && type != ParamType::Float)
            changed = chooseItem(parameter, label, values[0]);
        else if (parameter.uiType == "color" && type == ParamType::FloatVec && count >= 3)
            changed = editColor(parameter, label, values);
        else
            changed = editNumbers(parameter, label, values);

        if (ImGui::IsItemHovered(ImGuiHoveredFlags_DelayNormal) && !parameter.tooltip.empty())
        {
            ImGui::BeginTooltip();
            ImGui::PushTextWrapPos(ImGui::GetFontSize() * 35.0f);
            ImGui::TextUnformatted(parameter.tooltip.c_str());
            ImGui::PopTextWrapPos();
            ImGui::EndTooltip();
        }
        if (changed)
            for (uint32_t i = 0; i < count; i++)
                parameter.setComponentBits(i, values[i]);
        if (parameter.hasChanged())
        {
            ImGui::SameLine();
            if (ImGui::SmallButton("Reset"))
            {
                parameter.resetToDefault();
                changed = true;
            }
        }
        ImGui::PopID();
        return changed;
    }

    bool editParameters(const std::vector<std::unique_ptr<EffectParam>>& parameters)
    {
        const std::string* category = nullptr;
        bool               open     = true;
        bool               changed  = false;
        ImGui::PushItemWidth(ImGui::GetContentRegionAvail().x * 0.5f);
        for (const auto& parameter : parameters)
        {
            if (parameter->hidden)
                continue;
            if (category == nullptr || *category != parameter->category)
            {
                category = &parameter->category;
                open     = beginCategory(*parameter);
            }
            if (open)
                changed |= editParameter(*parameter);
        }
        ImGui::PopItemWidth();
        return changed;
    }
} // namespace vkBasalt
