#ifndef LOGGER_HPP_INCLUDED
#define LOGGER_HPP_INCLUDED

#include <array>
#include <atomic>
#include <deque>
#include <fstream>
#include <iostream>
#include <mutex>
#include <string>
#include <memory>
#include <functional>
#include <vector>

namespace vkBasalt
{

    enum class LogLevel : uint32_t
    {
        Trace = 0,
        Debug = 1,
        Info  = 2,
        Warn  = 3,
        Error = 4,
        None  = 5,
    };

    // Log entry for history
    struct LogEntry
    {
        LogLevel level;
        std::string message;
    };

    class Logger
    {

    public:
        Logger();
        ~Logger();

        static void trace(const std::string& message);
        static void debug(const std::string& message);
        static void info(const std::string& message);
        static void warn(const std::string& message);
        static void err(const std::string& message);
        static void log(LogLevel level, const std::string& message);

        static LogLevel logLevel()
        {
            return instance().m_minLevel;
        }

        static bool wants(LogLevel level)
        {
            return level >= instance().m_minLevel || instance().m_historyEnabled.load(std::memory_order_relaxed);
        }

        // Get log history (thread-safe copy)
        static std::vector<LogEntry> getHistory();

        // Clear log history
        static void clearHistory();

        // Enable/disable history storage (disabled by default to save memory)
        static void setHistoryEnabled(bool enabled);
        static bool isHistoryEnabled();

        // Get level name string
        static const char* levelName(LogLevel level);

    private:
        static Logger& instance();
        static constexpr size_t MAX_HISTORY_SIZE = 1000;

        const LogLevel m_minLevel;

        std::mutex m_mutex;

        std::unique_ptr<std::ostream, std::function<void(std::ostream*)>> m_outStream;

        std::deque<LogEntry> m_history;
        std::atomic<bool> m_historyEnabled = false;  // Disabled by default to save memory

        void emitMsg(LogLevel level, const std::string& message);

        static LogLevel getMinLogLevel();

        static std::string getFileName();
    };

} // namespace vkBasalt

#endif // LOGGER_HPP_INCLUDED
