#ifndef HOME_SCREEN_SIGNAL_HPP_INCLUDED
#define HOME_SCREEN_SIGNAL_HPP_INCLUDED

#include <chrono>
#include <cstdint>
#include <optional>
#include <string>

namespace vkBasalt
{
    // Voidstrap keeps changing one number in this file while Roblox shows its
    // home screen. Its lowest bit says "home", and a number that stopped
    // changing means Voidstrap is gone, so it never counts as home.
    class HomeScreenSignal
    {
    public:
        explicit HomeScreenSignal(std::string path) : path(std::move(path)) {}
        ~HomeScreenSignal();

        HomeScreenSignal(const HomeScreenSignal&) = delete;
        HomeScreenSignal& operator=(const HomeScreenSignal&) = delete;

        const std::string& filePath() const { return path; }

        bool isHome();

    private:
        using Clock = std::chrono::steady_clock;

        std::string                      path;
        int                              file = -1;
        std::optional<uint32_t>          lastValue;
        std::optional<Clock::time_point> lastChange;
        Clock::time_point                nextOpen = {};

        void                    closeFile();
        std::optional<uint32_t> read() const;
    };
} // namespace vkBasalt

#endif // HOME_SCREEN_SIGNAL_HPP_INCLUDED
