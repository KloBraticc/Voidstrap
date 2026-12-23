#ifndef GAME_INPUT_HPP_INCLUDED
#define GAME_INPUT_HPP_INCLUDED

#include <cstdint>
#include <memory>
#include <string>
#include <vector>

#include "input_state.hpp"

namespace vkBasalt
{
    struct InputEvent
    {
        enum class Kind
        {
            Key,
            Character,
            Button,
            Wheel,
        };

        Kind     kind  = Kind::Key;
        uint32_t code  = 0;
        bool     down  = false;
        float    wheel = 0.0f;
    };

    class GameInput
    {
    public:
        GameInput();
        ~GameInput();

        void setWindow(uint64_t window);
        void setMenuOpen(bool open);
        void setGameBlocked(bool blocked);

        void update(bool effectsUseInput);
        bool wasPressed(const std::string& keyName);

        const InputState&              state() const { return currentState; }
        const std::vector<InputEvent>& events() const { return menuEvents; }
        const std::string&             pressedKeyName() const { return lastKeyName; }

    private:
        struct Connection;

        std::unique_ptr<Connection> connection;
        bool                        connected   = false;
        uint64_t                    gameWindow  = 0;
        bool                        menuOpen    = false;
        bool                        gameBlocked = false;
        bool                        watching    = false;
        InputState                  currentState;
        std::vector<InputEvent>     menuEvents;
        std::string                 lastKeyName;

        void connect();
        void readEvents();
        void keyChanged(uint32_t keyCode, bool down, bool repeated);
        void buttonChanged(uint32_t button, bool down);
        void readKeyMap();
        void readPointer();
        void updateGrab();
        void releaseEverything();
    };
} // namespace vkBasalt

#endif // GAME_INPUT_HPP_INCLUDED
