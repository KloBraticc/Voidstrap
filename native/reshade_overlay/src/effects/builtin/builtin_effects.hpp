#ifndef BUILTIN_EFFECTS_HPP_INCLUDED
#define BUILTIN_EFFECTS_HPP_INCLUDED

#include <memory>
#include <string>
#include <vector>

#include "../effect.hpp"
#include "../params/effect_param.hpp"

namespace vkBasalt
{
    struct BuiltInOptions
    {
        std::string lutFile;
        bool        smaaDetectsColor = false;

        auto operator<=>(const BuiltInOptions&) const = default;
    };

    bool                                      isBuiltInEffect(const std::string& type);
    std::vector<std::string>                  builtInEffectTypes();
    std::vector<std::unique_ptr<EffectParam>> builtInParameters(const std::string& type);
    std::shared_ptr<const Effect> buildBuiltInEffect(const EffectBuildContext& context, const std::string& type, const BuiltInOptions& options);
} // namespace vkBasalt

#endif // BUILTIN_EFFECTS_HPP_INCLUDED
