#ifndef FIELD_EDITOR_HPP_INCLUDED
#define FIELD_EDITOR_HPP_INCLUDED

#include <memory>
#include <vector>

#include "effects/params/effect_param.hpp"

namespace vkBasalt
{
    bool editParameter(EffectParam& parameter);
    bool editParameters(const std::vector<std::unique_ptr<EffectParam>>& parameters);
} // namespace vkBasalt

#endif // FIELD_EDITOR_HPP_INCLUDED
