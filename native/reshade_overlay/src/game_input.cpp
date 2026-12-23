#include "game_input.hpp"

#include <array>
#include <bitset>
#include <chrono>
#include <cstdlib>
#include <map>
#include <optional>

#include "logger.hpp"

#include <X11/XKBlib.h>
#include <X11/Xlib.h>
#include <X11/Xutil.h>
#include <X11/extensions/XInput2.h>
#include <X11/keysym.h>
#include <X11/Xlibint.h>
#undef min
#undef max

namespace vkBasalt
{
    namespace
    {
        constexpr int  keyCodeCount      = 256;
        constexpr int  deepestWindowTree = 32;
        constexpr auto grabRetryDelay    = std::chrono::milliseconds(250);
        constexpr auto heldKeyCheckDelay = std::chrono::milliseconds(250);

        int ignoreError(Display*, XErrorEvent*, xError*)
        {
            return 0;
        }

        uint8_t windowsKeyCode(KeySym symbol)
        {
            if (symbol >= XK_a && symbol <= XK_z)
                return static_cast<uint8_t>('A' + (symbol - XK_a));
            if (symbol >= XK_0 && symbol <= XK_9)
                return static_cast<uint8_t>('0' + (symbol - XK_0));
            if (symbol >= XK_F1 && symbol <= XK_F24)
                return static_cast<uint8_t>(0x70 + (symbol - XK_F1));
            if (symbol >= XK_KP_0 && symbol <= XK_KP_9)
                return static_cast<uint8_t>(0x60 + (symbol - XK_KP_0));

            static const auto* const others = new std::map<KeySym, uint8_t>{
                {XK_BackSpace, 0x08},   {XK_Tab, 0x09},          {XK_Return, 0x0D},      {XK_KP_Enter, 0x0D},   {XK_Shift_L, 0xA0},
                {XK_Shift_R, 0xA1},     {XK_Control_L, 0xA2},    {XK_Control_R, 0xA3},   {XK_Alt_L, 0xA4},      {XK_Alt_R, 0xA5},
                {XK_Pause, 0x13},       {XK_Caps_Lock, 0x14},    {XK_Escape, 0x1B},      {XK_space, 0x20},      {XK_Page_Up, 0x21},
                {XK_Page_Down, 0x22},   {XK_End, 0x23},          {XK_Home, 0x24},        {XK_Left, 0x25},       {XK_Up, 0x26},
                {XK_Right, 0x27},       {XK_Down, 0x28},         {XK_Print, 0x2C},       {XK_Insert, 0x2D},     {XK_Delete, 0x2E},
                {XK_KP_Insert, 0x60},   {XK_KP_End, 0x61},       {XK_KP_Down, 0x62},     {XK_KP_Page_Down, 0x63}, {XK_KP_Left, 0x64},
                {XK_KP_Begin, 0x65},    {XK_KP_Right, 0x66},     {XK_KP_Home, 0x67},     {XK_KP_Up, 0x68},      {XK_KP_Page_Up, 0x69},
                {XK_KP_Multiply, 0x6A}, {XK_KP_Add, 0x6B},       {XK_KP_Subtract, 0x6D}, {XK_KP_Delete, 0x6E},  {XK_KP_Decimal, 0x6E},
                {XK_KP_Divide, 0x6F},   {XK_Num_Lock, 0x90},     {XK_Scroll_Lock, 0x91}, {XK_semicolon, 0xBA},  {XK_equal, 0xBB},
                {XK_comma, 0xBC},       {XK_minus, 0xBD},        {XK_period, 0xBE},      {XK_slash, 0xBF},      {XK_grave, 0xC0},
                {XK_bracketleft, 0xDB}, {XK_backslash, 0xDC},    {XK_bracketright, 0xDD}, {XK_apostrophe, 0xDE},
            };
            const auto known = others->find(symbol);
            return known != others->end() ? known->second : 0;
        }

        uint8_t sharedKeyCode(uint8_t windowsCode)
        {
            switch (windowsCode)
            {
                case 0xA0:
                case 0xA1: return 0x10;
                case 0xA2:
                case 0xA3: return 0x11;
                case 0xA4:
                case 0xA5: return 0x12;
                default: return 0;
            }
        }

        uint32_t characterOf(KeySym symbol)
        {
            if ((symbol >= 0x20 && symbol <= 0x7E) || (symbol >= 0xA0 && symbol <= 0xFF))
                return static_cast<uint32_t>(symbol);
            if (symbol >= XK_KP_Multiply && symbol <= XK_KP_9)
                return static_cast<uint32_t>(symbol - XK_KP_Multiply + '*');
            if ((symbol & 0xFF000000) == 0x01000000)
                return static_cast<uint32_t>(symbol & 0x00FFFFFF);
            return 0;
        }

        bool isModifier(KeySym symbol)
        {
            return IsModifierKey(symbol) || symbol == XK_ISO_Level3_Shift;
        }

        int buttonIndex(uint32_t button)
        {
            switch (button)
            {
                case 1: return 0;
                case 2: return 2;
                case 3: return 1;
                case 8: return 3;
                case 9: return 4;
                default: return -1;
            }
        }
    } // namespace

    struct GameInput::Connection
    {
        explicit Connection(const char* name) : display(XOpenDisplay(name))
        {
            if (display == nullptr)
                return;
            for (int error = 0; error < 256; error++)
                XESetWireToError(display, error, ignoreError);
            loadKeys();
            selectRawEvents();
        }

        ~Connection()
        {
            if (display != nullptr)
                XCloseDisplay(display);
        }

        Connection(const Connection&) = delete;
        Connection& operator=(const Connection&) = delete;

        Display*                          display        = nullptr;
        int                               extension      = 0;
        bool                              hasRawEvents   = false;
        bool                              grabbed        = false;
        bool                              pointerKnown   = false;
        std::bitset<keyCodeCount>         keysDown;
        std::vector<uint32_t>             pressedKeys;
        std::array<KeySym, keyCodeCount>  symbols = {};
        std::array<uint8_t, keyCodeCount> windowsCodes = {};
        std::optional<bool>               focused;

        std::map<std::string, KeySym>         hotkeys;
        std::chrono::steady_clock::time_point lastGrabAttempt = {};
        std::chrono::steady_clock::time_point lastKeyMapRead  = {};

        void loadKeys()
        {
            int first = 8;
            int last  = keyCodeCount - 1;
            XDisplayKeycodes(display, &first, &last);
            symbols.fill(NoSymbol);
            windowsCodes.fill(0);
            for (int code = first; code <= last && code < keyCodeCount; code++)
            {
                symbols[code]      = XkbKeycodeToKeysym(display, static_cast<KeyCode>(code), 0, 0);
                windowsCodes[code] = windowsKeyCode(symbols[code]);
            }
        }

        void selectRawEvents()
        {
            int firstEvent = 0;
            int firstError = 0;
            int major      = 2;
            int minor      = 2;
            if (!XQueryExtension(display, "XInputExtension", &extension, &firstEvent, &firstError)
                || XIQueryVersion(display, &major, &minor) != Success)
            {
                Logger::warn("this X server has no raw input, keys are polled instead");
                return;
            }

            std::array<unsigned char, XIMaskLen(XI_LASTEVENT)> bits = {};
            for (int event : {XI_RawKeyPress, XI_RawKeyRelease, XI_RawButtonPress, XI_RawButtonRelease})
                XISetMask(bits.data(), event);
            XIEventMask mask = {XIAllMasterDevices, static_cast<int>(bits.size()), bits.data()};
            hasRawEvents     = XISelectEvents(display, DefaultRootWindow(display), &mask, 1) == Success;
        }

        Window topLevelOf(Window window) const
        {
            for (int depth = 0; depth < deepestWindowTree && window != None; depth++)
            {
                Window       root     = None;
                Window       parent   = None;
                Window*      children = nullptr;
                unsigned int count    = 0;
                if (!XQueryTree(display, window, &root, &parent, &children, &count))
                    return None;
                if (children != nullptr)
                    XFree(children);
                if (parent == None || parent == root)
                    return window;
                window = parent;
            }
            return None;
        }

        Window focusedWindow() const
        {
            Window window = None;
            int    revert = 0;
            XGetInputFocus(display, &window, &revert);
            return window;
        }

        bool isFocused(Window game)
        {
            if (focused)
                return *focused;
            focused             = true;
            const Window active = focusedWindow();
            if (game == None || active == PointerRoot || active == game)
                return true;
            if (active == None)
                return *(focused = false);
            const Window gameTop   = topLevelOf(game);
            const Window activeTop = topLevelOf(active);
            focused                = gameTop == None || activeTop == None || gameTop == activeTop;
            return *focused;
        }

        uint32_t typedCharacter(uint32_t keyCode) const
        {
            XkbStateRec state = {};
            if (XkbGetState(display, XkbUseCoreKbd, &state) != Success)
                return 0;
            if ((state.mods & (ControlMask | Mod1Mask)) != 0)
                return 0;
            unsigned int consumed = 0;
            KeySym       symbol   = NoSymbol;
            if (!XkbLookupKeySym(display, static_cast<KeyCode>(keyCode), XkbBuildCoreState(state.mods, state.group), &consumed, &symbol))
                return 0;
            return characterOf(symbol);
        }

        KeySym hotkey(const std::string& name)
        {
            const auto [entry, isNew] = hotkeys.try_emplace(name, NoSymbol);
            if (isNew)
            {
                entry->second = XStringToKeysym(name.c_str());
                if (entry->second == NoSymbol)
                    Logger::warn("the key " + name + " does not exist");
            }
            return entry->second;
        }
    };

    GameInput::GameInput() = default;

    GameInput::~GameInput() = default;

    void GameInput::connect()
    {
        connected        = true;
        const char* name = std::getenv("DISPLAY");
        if (name == nullptr || *name == '\0')
        {
            Logger::warn("there is no X11 display, the menu key does not work");
            return;
        }
        auto opened = std::make_unique<Connection>(name);
        if (opened->display == nullptr)
        {
            Logger::warn("the X11 display cannot be opened, the menu key does not work");
            return;
        }
        connection = std::move(opened);
    }

    void GameInput::setWindow(uint64_t window)
    {
        gameWindow = window;
    }

    void GameInput::setMenuOpen(bool open)
    {
        menuOpen = open;
        updateGrab();
    }

    void GameInput::setGameBlocked(bool blocked)
    {
        gameBlocked = blocked;
        updateGrab();
    }

    void GameInput::update(bool effectsUseInput)
    {
        currentState.keysPressed.fill(false);
        currentState.buttonsPressed.fill(false);
        currentState.mouseDeltaX = 0.0f;
        currentState.mouseDeltaY = 0.0f;
        currentState.mouseWheel  = 0.0f;
        menuEvents.clear();
        lastKeyName.clear();

        if (!connected)
            connect();
        if (!connection)
            return;

        const bool wasWatching = watching;
        watching               = menuOpen || effectsUseInput;
        if (wasWatching && !watching)
            releaseEverything();
        connection->pressedKeys.clear();
        connection->focused.reset();

        readEvents();
        const auto now = std::chrono::steady_clock::now();
        if (!connection->hasRawEvents || (connection->keysDown.any() && now - connection->lastKeyMapRead >= heldKeyCheckDelay))
        {
            connection->lastKeyMapRead = now;
            readKeyMap();
        }
        if (watching)
            readPointer();
        if (menuOpen)
            updateGrab();
    }

    void GameInput::releaseEverything()
    {
        if (connection->hasRawEvents)
            connection->keysDown.reset();
        connection->pointerKnown = false;
        currentState             = {};
    }

    bool GameInput::wasPressed(const std::string& keyName)
    {
        if (!connection || connection->pressedKeys.empty())
            return false;
        const KeySym symbol = connection->hotkey(keyName);
        if (symbol == NoSymbol)
            return false;
        const KeyCode keyCode = XKeysymToKeycode(connection->display, symbol);
        for (uint32_t pressed : connection->pressedKeys)
            if (pressed == keyCode || connection->symbols[pressed] == symbol)
                return connection->isFocused(gameWindow);
        return false;
    }

    void GameInput::readEvents()
    {
        Display* display = connection->display;
        while (XPending(display) > 0)
        {
            XEvent event;
            XNextEvent(display, &event);
            if (event.type == MappingNotify)
            {
                XRefreshKeyboardMapping(&event.xmapping);
                connection->loadKeys();
                continue;
            }
            if (event.type != GenericEvent || event.xcookie.extension != connection->extension || !XGetEventData(display, &event.xcookie))
                continue;

            const auto&    raw    = *static_cast<const XIRawEvent*>(event.xcookie.data);
            const uint32_t detail = static_cast<uint32_t>(raw.detail);
            switch (event.xcookie.evtype)
            {
                case XI_RawKeyPress: keyChanged(detail, true, (raw.flags & XIKeyRepeat) != 0); break;
                case XI_RawKeyRelease: keyChanged(detail, false, false); break;
                case XI_RawButtonPress: buttonChanged(detail, true); break;
                case XI_RawButtonRelease: buttonChanged(detail, false); break;
                default: break;
            }
            XFreeEventData(display, &event.xcookie);
        }
    }

    void GameInput::keyChanged(uint32_t keyCode, bool down, bool repeated)
    {
        if (keyCode >= keyCodeCount)
            return;
        if (down && !repeated)
            connection->pressedKeys.push_back(keyCode);
        if (!watching)
        {
            connection->keysDown[keyCode] = down && !connection->hasRawEvents;
            return;
        }
        if (!down && !connection->keysDown[keyCode])
            return;
        connection->keysDown[keyCode] = down;
        if (down && !connection->isFocused(gameWindow))
            return;

        const uint8_t windowsCode = connection->windowsCodes[keyCode];
        for (uint8_t code : {windowsCode, sharedKeyCode(windowsCode)})
        {
            if (code == 0)
                continue;
            currentState.keysDown[code] = down;
            if (down && !repeated)
                currentState.keysPressed[code] = true;
        }

        if (!menuOpen)
            return;
        const KeySym symbol = connection->symbols[keyCode];
        if (!repeated)
            menuEvents.push_back({InputEvent::Kind::Key, static_cast<uint32_t>(symbol), down});
        if (!down)
            return;
        if (const uint32_t character = connection->typedCharacter(keyCode))
            menuEvents.push_back({InputEvent::Kind::Character, character, true});
        const char* name = !repeated && !isModifier(symbol) ? XKeysymToString(symbol) : nullptr;
        if (name != nullptr)
            lastKeyName = name;
    }

    void GameInput::buttonChanged(uint32_t button, bool down)
    {
        if (!watching || (down && !connection->isFocused(gameWindow)))
            return;
        if (button == 4 || button == 5)
        {
            if (!down)
                return;
            const float wheel = button == 4 ? 1.0f : -1.0f;
            currentState.mouseWheel += wheel;
            if (menuOpen)
                menuEvents.push_back({InputEvent::Kind::Wheel, 0, false, wheel});
            return;
        }
        const int index = buttonIndex(button);
        if (index < 0 || (!down && !currentState.buttonsDown[index]))
            return;
        currentState.buttonsDown[index] = down;
        if (down)
            currentState.buttonsPressed[index] = true;
        if (menuOpen)
            menuEvents.push_back({InputEvent::Kind::Button, static_cast<uint32_t>(index), down});
    }

    void GameInput::readKeyMap()
    {
        char keys[32] = {};
        XQueryKeymap(connection->display, keys);
        for (uint32_t code = 8; code < keyCodeCount; code++)
        {
            const bool down = (keys[code >> 3] & (1 << (code & 7))) != 0;
            if (down == connection->keysDown[code] || (down && connection->hasRawEvents))
                continue;
            keyChanged(code, down, false);
        }
    }

    void GameInput::readPointer()
    {
        Display*     display = connection->display;
        const Window target  = gameWindow != None ? static_cast<Window>(gameWindow) : connection->focusedWindow();
        Window       root    = None;
        Window       child   = None;
        int          rootX   = 0;
        int          rootY   = 0;
        int          x       = 0;
        int          y       = 0;
        unsigned int mask    = 0;
        const Window from    = target == None || target == PointerRoot ? DefaultRootWindow(display) : target;
        if (!XQueryPointer(display, from, &root, &child, &rootX, &rootY, &x, &y, &mask))
            return;

        if (connection->pointerKnown)
        {
            currentState.mouseDeltaX = static_cast<float>(x) - currentState.mouseX;
            currentState.mouseDeltaY = static_cast<float>(y) - currentState.mouseY;
        }
        connection->pointerKnown = true;
        currentState.mouseX      = static_cast<float>(x);
        currentState.mouseY      = static_cast<float>(y);

        const std::pair<uint32_t, unsigned int> buttons[] = {{1, Button1Mask}, {2, Button2Mask}, {3, Button3Mask}};
        for (const auto& [button, bit] : buttons)
        {
            const bool down = (mask & bit) != 0;
            if (down != currentState.buttonsDown[buttonIndex(button)] && (!down || !connection->hasRawEvents))
                buttonChanged(button, down);
        }
    }

    void GameInput::updateGrab()
    {
        if (!connection)
            return;
        Display*   display = connection->display;
        const bool wanted  = menuOpen && gameBlocked && connection->isFocused(gameWindow);
        if (wanted == connection->grabbed)
            return;

        if (!wanted)
        {
            XUngrabKeyboard(display, CurrentTime);
            XUngrabPointer(display, CurrentTime);
            XFlush(display);
            connection->grabbed = false;
            return;
        }

        const auto now = std::chrono::steady_clock::now();
        if (now - connection->lastGrabAttempt < grabRetryDelay)
            return;
        connection->lastGrabAttempt = now;

        const Window       root   = DefaultRootWindow(display);
        const unsigned int events = ButtonPressMask | ButtonReleaseMask | PointerMotionMask;
        const bool keyboard       = XGrabKeyboard(display, root, False, GrabModeAsync, GrabModeAsync, CurrentTime) == GrabSuccess;
        const bool pointer =
            XGrabPointer(display, root, False, events, GrabModeAsync, GrabModeAsync, None, None, CurrentTime) == GrabSuccess;
        connection->grabbed = keyboard && pointer;
        if (!connection->grabbed && keyboard)
            XUngrabKeyboard(display, CurrentTime);
        if (!connection->grabbed && pointer)
            XUngrabPointer(display, CurrentTime);
        XFlush(display);
    }
} // namespace vkBasalt
