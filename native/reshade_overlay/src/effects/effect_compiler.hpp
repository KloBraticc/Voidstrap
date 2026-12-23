#ifndef EFFECT_COMPILER_HPP_INCLUDED
#define EFFECT_COMPILER_HPP_INCLUDED

#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "config.hpp"
#include "config_serializer.hpp"
#include "effect_config.hpp"
#include "effect_source.hpp"

namespace vkBasalt
{
    struct CompiledEffect
    {
        std::string                                  error;
        std::string                                  warnings;
        reshadefx::effect_module                     module;
        std::map<std::string, std::vector<uint32_t>> shaders;
        std::set<std::string>                        fullScreenVertexShaders;
        std::vector<std::unique_ptr<EffectParam>>    parameters;
        std::vector<PreprocessorDefinition>          definitions;
        std::vector<TechniqueInfo>                   techniques;
    };

    class EffectCompiler
    {
    public:
        static EffectCompiler& instance();

        std::shared_ptr<const CompiledEffect> compile(const CompileOptions& options, const ShaderSearchPaths& paths);
        void                                  forgetEverything();

    private:
        using Key = std::pair<CompileOptions, FileStamp>;

        struct Entry
        {
            std::shared_ptr<const CompiledEffect> effect;
            uint64_t                              lastUse = 0;
        };

        std::mutex           mutex;
        std::map<Key, Entry> entries;
        uint64_t             uses        = 0;
        uint64_t             generation  = 0;

        void dropOldest();
    };

    float    annotationFloat(const std::vector<reshadefx::annotation>& annotations, const std::string& name, uint32_t component, float fallback);
    int32_t  annotationInt(const std::vector<reshadefx::annotation>& annotations, const std::string& name, uint32_t component, int32_t fallback);
    std::string annotationString(const std::vector<reshadefx::annotation>& annotations, const std::string& name);
} // namespace vkBasalt

#endif // EFFECT_COMPILER_HPP_INCLUDED
