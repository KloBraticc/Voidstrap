#ifndef EFFECT_SOURCE_HPP_INCLUDED
#define EFFECT_SOURCE_HPP_INCLUDED

#include <compare>
#include <cstdint>
#include <memory>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "effect_codegen.hpp"

namespace vkBasalt
{
    struct ShaderDefinition
    {
        std::string name;
        std::string value;

        auto operator<=>(const ShaderDefinition&) const = default;
    };

    struct CompileOptions
    {
        std::string                   path;
        uint32_t                      width      = 1920;
        uint32_t                      height     = 1080;
        uint32_t                      colorBits  = 8;
        uint32_t                      colorSpace = 1;
        std::vector<ShaderDefinition> definitions;

        auto operator<=>(const CompileOptions&) const = default;
    };

    struct EffectSource
    {
        std::unique_ptr<reshadefx::codegen>              codegen;
        std::vector<std::pair<std::string, std::string>> macros;
        std::set<std::string>                            fullScreenVertexShaders;
        std::string                                      error;
        std::string                                      warnings;
    };

    EffectSource compileEffectSource(const CompileOptions& options, const std::vector<std::string>& includePaths);
} // namespace vkBasalt

#endif // EFFECT_SOURCE_HPP_INCLUDED
