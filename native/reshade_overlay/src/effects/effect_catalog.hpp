#ifndef EFFECT_CATALOG_HPP_INCLUDED
#define EFFECT_CATALOG_HPP_INCLUDED

#include <string>
#include <vector>

#include "config.hpp"

namespace vkBasalt
{
    struct AvailableEffect
    {
        std::string name;
        std::string path;
        std::string searchText;
    };

    std::vector<std::string>     findShaderFiles();
    std::vector<AvailableEffect> findAvailableEffects(const Config& config);
    bool                         isVoidstrapEntry(const std::string& name);
    std::string                  displayName(const std::string& name);
} // namespace vkBasalt

#endif // EFFECT_CATALOG_HPP_INCLUDED
