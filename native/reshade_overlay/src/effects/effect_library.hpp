#ifndef EFFECT_LIBRARY_HPP_INCLUDED
#define EFFECT_LIBRARY_HPP_INCLUDED

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "builtin/builtin_effects.hpp"
#include "config.hpp"
#include "effect.hpp"
#include "effect_compiler.hpp"
#include "effect_config.hpp"
#include "logical_device.hpp"
#include "parameter_values.hpp"

namespace vkBasalt
{
    struct EffectRequest
    {
        std::string                   name;
        std::string                   type;
        std::string                   path;
        bool                          enabled = true;
        bool                          loaded  = false;
        ParameterValues               values;
        std::vector<ShaderDefinition> definitions;
        std::vector<std::string>      techniques;
    };

    struct ChainRequest
    {
        std::vector<EffectRequest>            effects;
        PictureFormat                         picture;
        std::shared_ptr<const Config>         config;
        std::chrono::steady_clock::time_point startAt = {};
    };

    struct BuiltEffect
    {
        std::string                               name;
        std::shared_ptr<const Effect>             effect;
        std::vector<std::unique_ptr<EffectParam>> parameters;
        std::vector<PreprocessorDefinition>       definitions;
        std::vector<TechniqueInfo>                techniques;
        std::vector<std::string>                  chosenTechniques;
        std::string                               error;
        std::string                               warnings;
    };

    struct ChainResult
    {
        PictureFormat            picture;
        std::vector<BuiltEffect> effects;
    };

    struct ShaderTestResult
    {
        std::string path;
        std::string error;
        std::string warnings;
    };

    class EffectLibrary
    {
    public:
        struct TestState
        {
            size_t                        remaining = 0;
            std::vector<ShaderTestResult> results;
        };

        explicit EffectLibrary(LogicalDevice* pLogicalDevice);
        ~EffectLibrary();

        void                         request(uint64_t client, ChainRequest request);
        std::unique_ptr<ChainResult> takeResult(uint64_t client, std::chrono::milliseconds longestWait);
        void                         forgetClient(uint64_t client);
        void                         forgetEverything();
        void                         startTest(std::vector<std::string> paths);
        void                         readTest(TestState& state);
        void                         stop();
        void                         stopWithin(std::chrono::milliseconds limit);

    private:
        struct EffectKey
        {
            CompileOptions           source;
            FileStamp                stamp;
            std::string              builtInType;
            BuiltInOptions           builtInOptions;
            PictureFormat            picture;
            ParameterValues          values;
            std::vector<std::string> techniques;
            uint32_t                 duplicate = 0;

            auto operator<=>(const EffectKey&) const = default;
        };

        struct ShaderTest
        {
            std::vector<std::string>      pending;
            std::vector<ShaderTestResult> results;
        };

        struct PreparedEffect
        {
            const EffectRequest*                  request = nullptr;
            EffectKey                             key;
            std::shared_ptr<const CompiledEffect> compiled;
            BuiltEffect                           built;
        };

        LogicalDevice*                                  pLogicalDevice;
        TexturePool                                     textures;
        std::map<EffectKey, std::weak_ptr<const Effect>> knownEffects;
        std::vector<std::shared_ptr<const Effect>>      recentEffects;

        std::mutex                                       mutex;
        std::condition_variable                          changed;
        std::thread                                      worker;
        std::map<uint64_t, ChainRequest>                 waiting;
        std::map<uint64_t, std::unique_ptr<ChainResult>> finished;
        ShaderTest                                       test;
        uint64_t                                         activeClient    = 0;
        bool                                             forgetting      = false;
        bool                                             finishedRunning = false;
        std::atomic<bool>                                stopping        = false;

        void                          run();
        void                          testNext(std::unique_lock<std::mutex>& lock);
        bool                          startWorker();
        std::unique_ptr<ChainResult>  build(const ChainRequest& request);
        void                          prepare(PreparedEffect& prepared, const ChainRequest& chain, const ShaderSearchPaths& paths);
        std::shared_ptr<const Effect> buildEffect(PreparedEffect& prepared, const ChainRequest& chain, const ShaderSearchPaths& paths);
        std::shared_ptr<const Effect> findKnown(const EffectKey& key) const;
    };
} // namespace vkBasalt

#endif // EFFECT_LIBRARY_HPP_INCLUDED
