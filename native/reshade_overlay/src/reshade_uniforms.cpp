#include "reshade_uniforms.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <map>

#include "effects/effect_compiler.hpp"

namespace vkBasalt
{
    bool EffectUniforms::sourceFromName(const std::string& name, Source& source)
    {
        static const auto* const sources = new std::map<std::string, Source>{
            {"frametime", Source::FrameTime},
            {"framecount", Source::FrameCount},
            {"random", Source::Random},
            {"pingpong", Source::PingPong},
            {"date", Source::Date},
            {"timer", Source::Timer},
            {"key", Source::Key},
            {"mousepoint", Source::MousePoint},
            {"mousedelta", Source::MouseDelta},
            {"mousebutton", Source::MouseButton},
            {"mousewheel", Source::MouseWheel},
            {"bufready_depth", Source::DepthReady},
            {"overlay_open", Source::OverlayOpen},
            {"ui_open", Source::OverlayOpen},
        };
        const auto found = sources->find(name);
        if (found == sources->end())
            return false;
        source = found->second;
        return true;
    }

    EffectUniforms::EffectUniforms(const reshadefx::effect_module& module, const std::vector<std::unique_ptr<EffectParam>>& parameters)
        : values(module.total_uniform_size, 0)
    {
        for (const auto& uniform : module.uniforms)
        {
            const std::string sourceName = annotationString(uniform.annotations, "source");
            if (sourceName.empty())
            {
                const auto parameter =
                    std::find_if(parameters.begin(), parameters.end(), [&uniform](const auto& candidate) { return candidate->name == uniform.name; });
                if (parameter == parameters.end())
                    continue;
                for (uint32_t i = 0; i < (*parameter)->getComponentCount(); i++)
                {
                    const uint32_t bits   = (*parameter)->getComponentBits(i);
                    const size_t   offset = uniform.offset + i * sizeof(bits);
                    if (offset + sizeof(bits) <= values.size())
                        std::memcpy(values.data() + offset, &bits, sizeof(bits));
                }
                continue;
            }

            Runtime runtime;
            if (!sourceFromName(sourceName, runtime.source))
                continue;
            const std::string mode = annotationString(uniform.annotations, "mode");
            const bool        toggles = mode == "toggle" || annotationInt(uniform.annotations, "toggle", 0, 0) != 0;
            runtime.uniform   = uniform;
            runtime.keyMode   = toggles ? KeyMode::Toggle : mode == "press" ? KeyMode::Press : KeyMode::Hold;
            runtime.keyCode   = annotationInt(uniform.annotations, "keycode", 0, 0);
            runtime.minimum   = annotationFloat(uniform.annotations, "min", 0, 0.0f);
            runtime.maximum   = annotationFloat(uniform.annotations, "max", 0, runtime.source == Source::PingPong ? 1.0f : 0.0f);
            runtime.stepMin   = annotationFloat(uniform.annotations, "step", 0, 0.0f);
            runtime.stepMax   = 0.0f;
            runtime.smoothing = annotationFloat(uniform.annotations, "smoothing", 0, 0.0f);
            for (const auto& annotation : uniform.annotations)
                if (annotation.name == "step" && annotation.type.components() > 1)
                    runtime.stepMax = annotationFloat(uniform.annotations, "step", 1, 0.0f);
            if (runtime.source == Source::Random)
            {
                const bool limited = std::any_of(
                    uniform.annotations.begin(), uniform.annotations.end(), [](const auto& annotation) { return annotation.name == "max"; });
                runtime.minimum = static_cast<float>(annotationInt(uniform.annotations, "min", 0, 0));
                runtime.maximum = limited ? static_cast<float>(annotationInt(uniform.annotations, "max", 0, 0)) : static_cast<float>(RAND_MAX);
            }
            runtimes.push_back(std::move(runtime));
        }
    }

    bool EffectUniforms::usesInput() const
    {
        return std::any_of(runtimes.begin(), runtimes.end(), [](const Runtime& runtime) {
            return runtime.source >= Source::Key && runtime.source <= Source::MouseWheel;
        });
    }

    void EffectUniforms::store(const reshadefx::uniform& uniform, std::initializer_list<double> components)
    {
        const uint32_t capacity = std::max<uint32_t>(uniform.type.components(), 1);
        uint32_t       index    = 0;
        for (double component : components)
        {
            const size_t offset = uniform.offset + index * sizeof(uint32_t);
            if (index++ >= capacity || offset + sizeof(uint32_t) > values.size())
                return;

            uint32_t bits = 0;
            if (uniform.type.is_floating_point())
                bits = std::bit_cast<uint32_t>(static_cast<float>(component));
            else if (uniform.type.is_boolean())
                bits = component != 0.0 ? 1 : 0;
            else
                bits = static_cast<uint32_t>(static_cast<int64_t>(component));
            std::memcpy(values.data() + offset, &bits, sizeof(bits));
        }
    }

    void EffectUniforms::updateDate(const Runtime& runtime)
    {
        const std::time_t now   = std::time(nullptr);
        std::tm           local = {};
        localtime_r(&now, &local);
        store(runtime.uniform,
              {local.tm_year + 1900.0, local.tm_mon + 1.0, static_cast<double>(local.tm_mday), local.tm_hour * 3600.0 + local.tm_min * 60.0 + local.tm_sec});
    }

    void EffectUniforms::updatePingPong(Runtime& runtime, float seconds)
    {
        const float range     = runtime.stepMax - runtime.stepMin + 1.0f;
        float       increment = runtime.stepMin;
        if (runtime.stepMax != 0.0f && range > 0.0f)
            increment += std::fmod(static_cast<float>(std::rand()), range);

        const float distance = runtime.direction >= 0.0f ? runtime.maximum - runtime.value : runtime.value - runtime.minimum;
        increment            = std::max(increment - std::max(0.0f, runtime.smoothing - distance), 0.05f) * seconds;
        runtime.value += runtime.direction >= 0.0f ? increment : -increment;
        if (runtime.value >= runtime.maximum && runtime.direction >= 0.0f)
        {
            runtime.value     = runtime.maximum;
            runtime.direction = -1.0f;
        }
        else if (runtime.value <= runtime.minimum && runtime.direction < 0.0f)
        {
            runtime.value     = runtime.minimum;
            runtime.direction = 1.0f;
        }
        store(runtime.uniform, {runtime.value, runtime.direction});
    }

    void EffectUniforms::updateButton(Runtime& runtime, bool down, bool pressed)
    {
        switch (runtime.keyMode)
        {
            case KeyMode::Hold: runtime.active = down; break;
            case KeyMode::Press: runtime.active = pressed; break;
            case KeyMode::Toggle: runtime.active = runtime.active != pressed; break;
        }
        store(runtime.uniform, {runtime.active ? 1.0 : 0.0});
    }

    void EffectUniforms::updateWheel(Runtime& runtime, float delta)
    {
        runtime.value += delta * (runtime.stepMin != 0.0f ? runtime.stepMin : 1.0f);
        if (runtime.minimum < runtime.maximum)
            runtime.value = std::clamp(runtime.value, runtime.minimum, runtime.maximum);
        store(runtime.uniform, {runtime.value, delta});
    }

    void EffectUniforms::update(const FrameState& state)
    {
        for (auto& runtime : runtimes)
        {
            const auto& input = state.input;
            switch (runtime.source)
            {
                case Source::FrameTime: store(runtime.uniform, {state.frameMilliseconds}); break;
                case Source::FrameCount:
                    if (runtime.uniform.type.is_boolean())
                        store(runtime.uniform, {state.frameCount % 2 == 0 ? 1.0 : 0.0});
                    else
                        store(runtime.uniform, {static_cast<double>(state.frameCount % INT32_MAX)});
                    break;
                case Source::Random:
                {
                    const int64_t minimum = static_cast<int64_t>(runtime.minimum);
                    const int64_t span    = std::abs(static_cast<int64_t>(runtime.maximum) - minimum) + 1;
                    store(runtime.uniform, {static_cast<double>(minimum + std::rand() % span)});
                    break;
                }
                case Source::PingPong: updatePingPong(runtime, static_cast<float>(state.frameMilliseconds / 1000.0)); break;
                case Source::Date: updateDate(runtime); break;
                case Source::Timer: store(runtime.uniform, {std::fmod(state.timerMilliseconds, 4294967296.0)}); break;
                case Source::Key:
                    if (runtime.keyCode > 7 && runtime.keyCode < 256)
                        updateButton(runtime, input.keysDown[runtime.keyCode], input.keysPressed[runtime.keyCode]);
                    break;
                case Source::MousePoint: store(runtime.uniform, {input.mouseX, input.mouseY}); break;
                case Source::MouseDelta: store(runtime.uniform, {input.mouseDeltaX, input.mouseDeltaY}); break;
                case Source::MouseButton:
                    if (runtime.keyCode >= 0 && runtime.keyCode < 5)
                        updateButton(runtime, input.buttonsDown[runtime.keyCode], input.buttonsPressed[runtime.keyCode]);
                    break;
                case Source::MouseWheel: updateWheel(runtime, input.mouseWheel); break;
                case Source::DepthReady: store(runtime.uniform, {state.depthAvailable ? 1.0 : 0.0}); break;
                case Source::OverlayOpen: store(runtime.uniform, {state.overlayOpen ? 1.0 : 0.0}); break;
            }
        }
    }
} // namespace vkBasalt
