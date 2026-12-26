#include "effect_library.hpp"

#include <algorithm>
#include <csignal>
#include <filesystem>
#include <sys/resource.h>
#include <sys/syscall.h>
#include <system_error>
#include <unistd.h>

#include "config_serializer.hpp"
#include "logger.hpp"
#include "reshade_effect.hpp"

namespace vkBasalt
{
    namespace
    {
        constexpr int workerNiceness = 5;

        uint32_t colorBitsOf(VkFormat format)
        {
            switch (format)
            {
                case VK_FORMAT_A2R10G10B10_UNORM_PACK32:
                case VK_FORMAT_A2B10G10R10_UNORM_PACK32: return 10;
                case VK_FORMAT_R16G16B16A16_SFLOAT:
                case VK_FORMAT_R16G16B16A16_UNORM: return 16;
                default: return 8;
            }
        }

        std::vector<std::string> chooseTechniques(const std::vector<TechniqueInfo>& techniques, const std::vector<std::string>& wanted)
        {
            std::vector<std::string> chosen;
            for (const auto& technique : techniques)
                if (std::find(wanted.begin(), wanted.end(), technique.name) != wanted.end())
                    chosen.push_back(technique.name);
            if (!chosen.empty())
                return chosen;
            for (const auto& technique : techniques)
                if (technique.enabledByDefault)
                    chosen.push_back(technique.name);
            return chosen;
        }

        std::string instanceOption(const Config& config, const std::string& effect, const std::string& name)
        {
            return config.getOption<std::string>(effect + "." + name, config.getOption<std::string>(name));
        }

        std::vector<std::string> textureFolders(const EffectRequest& request, const ShaderSearchPaths& paths)
        {
            std::vector<std::string> folders = paths.textures;
            if (!request.path.empty())
                folders.push_back(std::filesystem::path(request.path).parent_path().string());
            return folders;
        }
    } // namespace

    EffectLibrary::EffectLibrary(LogicalDevice* pLogicalDevice) : pLogicalDevice(pLogicalDevice), textures(pLogicalDevice)
    {
    }

    EffectLibrary::~EffectLibrary()
    {
        stop();
    }

    void EffectLibrary::stop()
    {
        {
            std::lock_guard<std::mutex> lock(mutex);
            stopping = true;
            waiting.clear();
            test.pending.clear();
        }
        changed.notify_all();
        if (worker.joinable())
            worker.join();
    }

    void EffectLibrary::stopWithin(std::chrono::milliseconds limit)
    {
        std::unique_lock<std::mutex> lock(mutex);
        stopping = true;
        waiting.clear();
        test.pending.clear();
        changed.notify_all();
        if (worker.joinable())
            changed.wait_for(lock, limit, [this] { return finishedRunning; });
    }

    bool EffectLibrary::startWorker()
    {
        if (worker.joinable())
            return true;

        sigset_t everySignal;
        sigset_t previousSignals;
        sigfillset(&everySignal);
        for (int fault : {SIGSEGV, SIGBUS, SIGFPE, SIGILL, SIGABRT, SIGTRAP})
            sigdelset(&everySignal, fault);
        pthread_sigmask(SIG_SETMASK, &everySignal, &previousSignals);
        try
        {
            worker = std::thread([this] { run(); });
        }
        catch (const std::system_error& e)
        {
            Logger::warn(std::string("effects load on the game's own thread: ") + e.what());
        }
        pthread_sigmask(SIG_SETMASK, &previousSignals, nullptr);
        return worker.joinable();
    }

    void EffectLibrary::request(uint64_t client, ChainRequest request)
    {
        std::unique_lock<std::mutex> lock(mutex);
        if (stopping)
            return;
        finished.erase(client);
        if (startWorker())
        {
            waiting[client] = std::move(request);
            lock.unlock();
            changed.notify_all();
            return;
        }
        lock.unlock();
        auto result = build(request);
        lock.lock();
        finished[client] = std::move(result);
    }

    std::unique_ptr<ChainResult> EffectLibrary::takeResult(uint64_t client, std::chrono::milliseconds longestWait)
    {
        std::unique_lock<std::mutex> lock(mutex);
        if (longestWait.count() > 0)
            changed.wait_for(lock, longestWait, [&] { return stopping || (waiting.count(client) == 0 && activeClient != client); });
        const auto result = finished.find(client);
        if (result == finished.end())
            return nullptr;
        auto taken = std::move(result->second);
        finished.erase(result);
        return taken;
    }

    void EffectLibrary::forgetClient(uint64_t client)
    {
        std::unique_ptr<ChainResult> unwanted;
        std::lock_guard<std::mutex>  lock(mutex);
        waiting.erase(client);
        if (activeClient == client)
            activeClient = 0;
        const auto result = finished.find(client);
        if (result == finished.end())
            return;
        unwanted = std::move(result->second);
        finished.erase(result);
    }

    void EffectLibrary::forgetEverything()
    {
        EffectCompiler::instance().forgetEverything();
        std::lock_guard<std::mutex> lock(mutex);
        forgetting = true;
    }

    void EffectLibrary::startTest(std::vector<std::string> paths)
    {
        std::lock_guard<std::mutex> lock(mutex);
        if (stopping || !startWorker())
            return;
        test         = {};
        test.pending = std::move(paths);
        changed.notify_all();
    }

    void EffectLibrary::readTest(TestState& state)
    {
        std::lock_guard<std::mutex> lock(mutex);
        state.remaining = test.pending.size();
        if (state.results.size() != test.results.size())
            state.results = test.results;
    }

    void EffectLibrary::testNext(std::unique_lock<std::mutex>& lock)
    {
        const std::string path = std::move(test.pending.back());
        test.pending.pop_back();
        lock.unlock();

        CompileOptions options;
        options.path              = path;
        const auto   paths        = ConfigSerializer::shaderSearchPaths();
        EffectSource source       = compileEffectSource(options, paths->shaders);
        lock.lock();
        test.results.push_back({path, std::move(source.error), std::move(source.warnings)});
    }

    void EffectLibrary::run()
    {
        pthread_setname_np(pthread_self(), "reshade-effects");
        setpriority(PRIO_PROCESS, static_cast<id_t>(syscall(SYS_gettid)), workerNiceness);

        std::unique_lock<std::mutex> lock(mutex);
        while (!stopping)
        {
            const auto next = std::min_element(
                waiting.begin(), waiting.end(), [](const auto& a, const auto& b) { return a.second.startAt < b.second.startAt; });
            const bool ready = next != waiting.end() && next->second.startAt <= std::chrono::steady_clock::now();
            if (!ready)
            {
                if (!test.pending.empty())
                    testNext(lock);
                else if (next == waiting.end())
                    changed.wait(lock);
                else
                    {
                    const auto startAt = next->second.startAt;
                    changed.wait_until(lock, startAt);
                }
                continue;
            }

            const uint64_t     client  = next->first;
            const ChainRequest request = std::move(next->second);
            waiting.erase(next);
            activeClient      = client;
            const bool forget = std::exchange(forgetting, false);
            lock.unlock();

            if (forget)
            {
                knownEffects.clear();
                recentEffects.clear();
                textures.forgetEverything();
            }
            auto result = build(request);

            lock.lock();
            if (activeClient == client && waiting.count(client) == 0 && !stopping)
                finished[client] = std::move(result);
            activeClient = 0;
            changed.notify_all();
        }
        finishedRunning = true;
        changed.notify_all();
    }

    std::unique_ptr<ChainResult> EffectLibrary::build(const ChainRequest& request)
    {
        const auto started = std::chrono::steady_clock::now();
        auto       result  = std::make_unique<ChainResult>();
        result->picture    = request.picture;

        const auto                  searchPaths = ConfigSerializer::shaderSearchPaths();
        const ShaderSearchPaths&    paths       = *searchPaths;
        std::vector<PreparedEffect> prepared(request.effects.size());
        for (size_t i = 0; i < prepared.size() && !stopping; i++)
        {
            prepared[i].request = &request.effects[i];
            const auto sameFile = [&](const PreparedEffect& other) {
                return other.request->path == prepared[i].request->path && other.request->type == prepared[i].request->type;
            };
            prepared[i].key.duplicate = static_cast<uint32_t>(std::count_if(prepared.begin(), prepared.begin() + static_cast<std::ptrdiff_t>(i), sameFile));
            try
            {
                prepare(prepared[i], request, paths);
                if (prepared[i].compiled && prepared[i].built.error.empty() && prepared[i].request->enabled)
                    announceStorageTextures(
                        textures, *prepared[i].compiled, prepared[i].key.techniques, textureFolders(*prepared[i].request, paths), prepared[i].key.duplicate);
            }
            catch (const std::exception& e)
            {
                prepared[i].built.error = e.what();
            }
        }

        std::vector<std::shared_ptr<const Effect>> effects;
        for (auto& effect : prepared)
        {
            if (stopping)
                break;
            if (effect.built.error.empty() && effect.request->enabled)
                effect.built.effect = buildEffect(effect, request, paths);
            if (!effect.built.error.empty())
                Logger::err("effect " + effect.built.name + " cannot run: " + effect.built.error);
            else if (!effect.built.warnings.empty())
                Logger::debug("effect " + effect.built.name + ": " + effect.built.warnings);
            if (effect.built.effect)
                effects.push_back(effect.built.effect);
            result->effects.push_back(std::move(effect.built));
        }
        recentEffects = std::move(effects);
        std::erase_if(knownEffects, [](const auto& known) { return known.second.expired(); });

        const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - started);
        Logger::info("loaded " + std::to_string(recentEffects.size()) + " effects in " + std::to_string(elapsed.count()) + " ms");
        return result;
    }

    void EffectLibrary::prepare(PreparedEffect& prepared, const ChainRequest& chain, const ShaderSearchPaths& paths)
    {
        const EffectRequest& request = *prepared.request;
        BuiltEffect&         built   = prepared.built;
        EffectKey&           key     = prepared.key;
        built.name                   = request.name;
        key.picture                  = chain.picture;

        const bool builtIn = request.path.empty();
        if (builtIn)
        {
            key.builtInType                     = request.type;
            key.builtInOptions.lutFile          = request.type == "lut" ? instanceOption(*chain.config, request.name, "lutFile") : "";
            key.builtInOptions.smaaDetectsColor = request.type == "smaa" && instanceOption(*chain.config, request.name, "smaaEdgeDetection") == "color";
            built.parameters                    = builtInParameters(request.type);
        }
        else
        {
            key.source.path        = request.path;
            key.source.width       = chain.picture.width;
            key.source.height      = chain.picture.height;
            key.source.colorBits   = colorBitsOf(chain.picture.format);
            key.source.colorSpace  = chain.picture.colorSpace;
            key.source.definitions = request.definitions;
            key.stamp              = stampOf(request.path);
            if (!request.loaded)
                for (const auto& [name, value] : chain.config->getOptionsWithPrefix(request.name + "@"))
                    key.source.definitions.push_back({name, value});

            prepared.compiled = EffectCompiler::instance().compile(key.source, paths);
            built.error       = prepared.compiled->error;
            built.warnings    = prepared.compiled->warnings;
            built.definitions = prepared.compiled->definitions;
            built.techniques  = prepared.compiled->techniques;
            built.parameters  = cloneParams(prepared.compiled->parameters);
            for (auto& definition : built.definitions)
                definition.effectName = request.name;

            auto wanted = request.techniques;
            if (!request.loaded)
                wanted = chain.config->getOption<std::vector<std::string>>(request.name + ".techniques");
            built.chosenTechniques = chooseTechniques(built.techniques, wanted);
            key.techniques         = built.chosenTechniques;
        }

        for (auto& parameter : built.parameters)
        {
            parameter->effectName = request.name;
            if (!request.loaded)
                applyConfig(*parameter, *chain.config, request.name, builtIn);
        }
        applyValues(built.parameters, request.values);
        key.values = valuesOf(built.parameters);
    }

    std::shared_ptr<const Effect> EffectLibrary::findKnown(const EffectKey& key) const
    {
        const auto known  = knownEffects.find(key);
        auto       effect = known != knownEffects.end() ? known->second.lock() : nullptr;
        if (!effect)
            return nullptr;
        const bool current = std::all_of(effect->textures.begin(), effect->textures.end(), [this](const UsedTexture& used) {
            return textures.isCurrent(used.description, used.texture.get());
        });
        return current ? effect : nullptr;
    }

    std::shared_ptr<const Effect> EffectLibrary::buildEffect(PreparedEffect& prepared, const ChainRequest& chain, const ShaderSearchPaths& paths)
    {
        if (auto known = findKnown(prepared.key))
            return known;
        try
        {
            const EffectBuildContext context = {
                pLogicalDevice, textures, chain.picture, prepared.built.parameters, prepared.key.duplicate, prepared.built.warnings, stopping};
            auto effect = prepared.compiled ? buildReshadeEffect(context, *prepared.compiled, prepared.key.techniques, textureFolders(*prepared.request, paths))
                                            : buildBuiltInEffect(context, prepared.key.builtInType, prepared.key.builtInOptions);
            knownEffects[prepared.key] = effect;
            return effect;
        }
        catch (const std::exception& e)
        {
            prepared.built.error = e.what();
            return nullptr;
        }
    }
} // namespace vkBasalt
