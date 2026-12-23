#include "parameter_values.hpp"

#include <bit>

namespace vkBasalt
{
    namespace
    {
        template<typename Value>
        void applyOption(EffectParam& parameter, uint32_t component, const Config& config, const std::string& option)
        {
            const Value current = std::bit_cast<Value>(parameter.getComponentBits(component));
            parameter.setComponentBits(component, std::bit_cast<uint32_t>(config.getOption<Value>(option, current)));
        }
    } // namespace

    ParameterValues valuesOf(const std::vector<std::unique_ptr<EffectParam>>& parameters)
    {
        ParameterValues values;
        for (const auto& parameter : parameters)
        {
            auto& components = values[parameter->name];
            for (uint32_t i = 0; i < parameter->getComponentCount(); i++)
                components.push_back(parameter->getComponentBits(i));
        }
        return values;
    }

    void applyValues(const std::vector<std::unique_ptr<EffectParam>>& parameters, const ParameterValues& values)
    {
        for (const auto& parameter : parameters)
        {
            const auto value = values.find(parameter->name);
            if (value == values.end() || value->second.size() != parameter->getComponentCount())
                continue;
            for (uint32_t i = 0; i < parameter->getComponentCount(); i++)
                parameter->setComponentBits(i, value->second[i]);
        }
    }

    void applyConfig(EffectParam& parameter, const Config& config, const std::string& effect, bool builtIn)
    {
        const uint32_t components = parameter.getComponentCount();
        for (uint32_t i = 0; i < components; i++)
        {
            const std::string name   = components == 1 ? parameter.name : parameter.name + "[" + std::to_string(i) + "]";
            std::string       option = effect + "." + name;
            if (!config.hasOption(option))
            {
                if (!builtIn || !config.hasOption(name))
                    continue;
                option = name;
            }
            switch (parameter.getType())
            {
                case ParamType::Float:
                case ParamType::FloatVec: applyOption<float>(parameter, i, config, option); break;
                case ParamType::Int:
                case ParamType::IntVec: applyOption<int32_t>(parameter, i, config, option); break;
                case ParamType::Uint:
                case ParamType::UintVec: applyOption<uint32_t>(parameter, i, config, option); break;
                case ParamType::Bool: parameter.setComponentBits(i, config.getOption<bool>(option, parameter.getComponentBits(i) != 0) ? 1 : 0); break;
            }
        }
    }
} // namespace vkBasalt
