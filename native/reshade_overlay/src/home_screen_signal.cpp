#include "home_screen_signal.hpp"

#include <fcntl.h>
#include <unistd.h>

namespace vkBasalt
{
    namespace
    {
        constexpr auto silenceLimit = std::chrono::milliseconds(1000);
        constexpr auto reopenDelay  = std::chrono::milliseconds(500);
    } // namespace

    HomeScreenSignal::~HomeScreenSignal()
    {
        closeFile();
    }

    void HomeScreenSignal::closeFile()
    {
        if (file >= 0)
            close(file);
        file = -1;
    }

    std::optional<uint32_t> HomeScreenSignal::read() const
    {
        uint32_t value = 0;
        if (file < 0 || pread(file, &value, sizeof(value), 0) != static_cast<ssize_t>(sizeof(value)))
            return std::nullopt;
        return value;
    }

    bool HomeScreenSignal::isHome()
    {
        const auto now     = Clock::now();
        const bool isAlive = lastChange && now - *lastChange < silenceLimit;
        if (!isAlive && now >= nextOpen)
        {
            nextOpen = now + reopenDelay;
            closeFile();
            file = open(path.c_str(), O_RDONLY | O_CLOEXEC);
        }

        const auto value = read();
        if (!value)
            return false;
        if (lastValue && *lastValue != *value)
            lastChange = now;
        lastValue = value;
        return lastChange && now - *lastChange < silenceLimit && (*value & 1) != 0;
    }
} // namespace vkBasalt
