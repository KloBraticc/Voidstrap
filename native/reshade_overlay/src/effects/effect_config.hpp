#ifndef EFFECT_CONFIG_HPP_INCLUDED
#define EFFECT_CONFIG_HPP_INCLUDED

#include <string>
#include <vector>
#include <memory>

#include "params/effect_param.hpp"

namespace vkBasalt
{
    enum class EffectType
    {
        BuiltIn,  // cas, dls, fxaa, smaa, deband, lut
        ReShade   // .fx files
    };

    // Preprocessor definition extracted from ReShade shader
    // These are user-configurable compile-time constants (#define macros)
    struct PreprocessorDefinition
    {
        std::string name;           // Macro name, e.g., "ENABLE_SCANLINES"
        std::string value;          // Current value (will be passed to compiler)
        std::string defaultValue;   // Default from shader or "1"
        std::string effectName;     // Which effect this belongs to

        bool hasChanged() const { return value != defaultValue; }
    };

    struct TechniqueInfo
    {
        std::string name;
        std::string label;
        std::string tooltip;
        bool        hidden              = false;
        bool        enabledByDefault    = false;
        uint32_t    timeoutMilliseconds = 0;
    };

    struct EffectConfig
    {
        std::string name;       // Instance name: "cas", "cas.2", "Clarity", etc.
        std::string effectType; // Base type: "cas", "Clarity" (for finding shader/identifying built-in)
        std::string filePath;   // For ReShade: path to .fx file, empty for built-in
        EffectType type = EffectType::BuiltIn;
        bool enabled = true;
        bool loaded = false;
        std::vector<std::unique_ptr<EffectParam>> parameters;
        std::vector<PreprocessorDefinition> preprocessorDefs;  // ReShade: user-configurable macros
        std::vector<TechniqueInfo> techniques;
        std::vector<std::string> chosenTechniques;
        std::string compileError;  // Empty if compiled successfully, error message if failed
        std::string warnings;
        bool hasFailed() const { return !compileError.empty(); }
    };

} // namespace vkBasalt

#endif // EFFECT_CONFIG_HPP_INCLUDED
