#ifndef PARAMETER_VALUES_HPP_INCLUDED
#define PARAMETER_VALUES_HPP_INCLUDED

#include <cstdint>
#include <map>
#include <memory>
#include <string>
#include <vector>

#include "config.hpp"
#include "params/effect_param.hpp"

namespace vkBasalt
{
    using ParameterValues = std::map<std::string, std::vector<uint32_t>>;

    ParameterValues valuesOf(const std::vector<std::unique_ptr<EffectParam>>& parameters);
    void            applyValues(const std::vector<std::unique_ptr<EffectParam>>& parameters, const ParameterValues& values);
    void            applyConfig(EffectParam& parameter, const Config& config, const std::string& effect, bool builtIn);
} // namespace vkBasalt

#endif // PARAMETER_VALUES_HPP_INCLUDED
