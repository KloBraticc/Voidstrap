#ifndef INPUT_STATE_HPP_INCLUDED
#define INPUT_STATE_HPP_INCLUDED

#include <array>

namespace vkBasalt
{
    struct InputState
    {
        std::array<bool, 256> keysDown       = {};
        std::array<bool, 256> keysPressed    = {};
        std::array<bool, 5>   buttonsDown    = {};
        std::array<bool, 5>   buttonsPressed = {};
        float                 mouseX         = 0.0f;
        float                 mouseY         = 0.0f;
        float                 mouseDeltaX    = 0.0f;
        float                 mouseDeltaY    = 0.0f;
        float                 mouseWheel     = 0.0f;
    };
} // namespace vkBasalt

#endif // INPUT_STATE_HPP_INCLUDED
