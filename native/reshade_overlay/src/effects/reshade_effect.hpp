#ifndef RESHADE_EFFECT_HPP_INCLUDED
#define RESHADE_EFFECT_HPP_INCLUDED

#include <memory>
#include <string>
#include <vector>

#include "effect.hpp"
#include "effect_compiler.hpp"

namespace vkBasalt
{
    void announceStorageTextures(TexturePool&                    pool,
                                 const CompiledEffect&           compiled,
                                 const std::vector<std::string>& techniques,
                                 const std::vector<std::string>& texturePaths,
                                 uint32_t                        duplicate);

    std::shared_ptr<const Effect> buildReshadeEffect(const EffectBuildContext&       context,
                                                     const CompiledEffect&           compiled,
                                                     const std::vector<std::string>& techniques,
                                                     const std::vector<std::string>& texturePaths);
} // namespace vkBasalt

#endif // RESHADE_EFFECT_HPP_INCLUDED
