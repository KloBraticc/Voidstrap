#ifndef EFFECT_REGISTRY_HPP_INCLUDED
#define EFFECT_REGISTRY_HPP_INCLUDED

#include <memory>
#include <string>
#include <vector>

#include "config.hpp"
#include "effect_config.hpp"
#include "effect_library.hpp"

namespace vkBasalt
{
    // EffectRegistry is the single source of truth for all effect configurations.
    // The menu reads and writes here, the effect library builds from here.
    class EffectRegistry
    {
    public:
        void load(const Config& config);
        void refresh(const Config& config);

        const std::vector<std::unique_ptr<EffectConfig>>& getAllEffects() const { return effects; }
        const std::vector<std::string>& getSelectedEffects() const { return selectedEffects; }

        EffectConfig* find(const std::string& name) const;
        EffectConfig& ensureEffect(const std::string& name, const std::string& source, const Config& config);
        std::string freeName(const std::string& name) const;
        void retryFailed(const Config& config);
        void setSelectedEffects(std::vector<std::string> names) { selectedEffects = std::move(names); }

        std::vector<EffectRequest> requests() const;
        void merge(ChainResult& result);

    private:
        std::vector<std::unique_ptr<EffectConfig>> effects;
        std::vector<std::string> selectedEffects;
    };
} // namespace vkBasalt

#endif // EFFECT_REGISTRY_HPP_INCLUDED
