#ifndef RESHADE_UNIFORMS_HPP_INCLUDED
#define RESHADE_UNIFORMS_HPP_INCLUDED

#include <cstdint>
#include <memory>
#include <string>
#include <vector>

#include "effects/params/effect_param.hpp"
#include "input_state.hpp"
#include "reshade/effect_module.hpp"

namespace vkBasalt
{
    struct FrameState
    {
        double     frameMilliseconds = 0.0;
        double     timerMilliseconds = 0.0;
        uint64_t   frameCount        = 0;
        bool       depthAvailable    = false;
        bool       overlayOpen       = false;
        InputState input;
    };

    class EffectUniforms
    {
    public:
        EffectUniforms() = default;
        EffectUniforms(const reshadefx::effect_module& module, const std::vector<std::unique_ptr<EffectParam>>& parameters);

        uint32_t size() const { return static_cast<uint32_t>(values.size()); }
        bool     usesInput() const;
        void     update(const FrameState& state);

        const uint8_t* data() const { return values.data(); }

    private:
        enum class Source
        {
            FrameTime,
            FrameCount,
            Random,
            PingPong,
            Date,
            Timer,
            Key,
            MousePoint,
            MouseDelta,
            MouseButton,
            MouseWheel,
            DepthReady,
            OverlayOpen,
        };

        enum class KeyMode
        {
            Hold,
            Press,
            Toggle,
        };

        struct Runtime
        {
            Source             source;
            reshadefx::uniform uniform;
            KeyMode            keyMode   = KeyMode::Hold;
            int                keyCode   = 0;
            float              minimum   = 0.0f;
            float              maximum   = 0.0f;
            float              stepMin   = 0.0f;
            float              stepMax   = 0.0f;
            float              smoothing = 0.0f;
            float              value     = 0.0f;
            float              direction = 1.0f;
            bool               active    = false;
        };

        std::vector<uint8_t> values;
        std::vector<Runtime> runtimes;

        void store(const reshadefx::uniform& uniform, std::initializer_list<double> components);
        void updateDate(const Runtime& runtime);
        void updatePingPong(Runtime& runtime, float seconds);
        void updateButton(Runtime& runtime, bool down, bool pressed);
        void updateWheel(Runtime& runtime, float delta);

        static bool sourceFromName(const std::string& name, Source& source);
    };
} // namespace vkBasalt

#endif // RESHADE_UNIFORMS_HPP_INCLUDED
