#ifndef CONFIG_HPP_INCLUDED
#define CONFIG_HPP_INCLUDED

#include <compare>
#include <cstdint>
#include <map>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

#include "logger.hpp"

namespace vkBasalt
{
    struct FileStamp
    {
        int64_t  modifiedSeconds     = 0;
        int64_t  modifiedNanoseconds = 0;
        uint64_t size                = 0;
        uint64_t inode               = 0;

        auto operator<=>(const FileStamp&) const = default;
    };

    FileStamp stampOf(const std::string& path);

    class Config
    {
    public:
        Config();
        explicit Config(const std::string& path);

        void setFallback(std::shared_ptr<const Config> fallback) { pFallback = std::move(fallback); }

        template<typename T>
        T getOption(const std::string& option, const T& defaultValue = {}) const
        {
            const auto found = options.find(option);
            if (found == options.end())
                return pFallback ? pFallback->getOption<T>(option, defaultValue) : defaultValue;

            T result = defaultValue;
            if (!parseValue(found->second, result))
                Logger::warn("ignoring the invalid value of " + option + ": " + found->second);
            return result;
        }

        template<typename T>
        T getInstanceOption(const std::string& effectName, const std::string& paramName, const T& defaultValue = {}) const
        {
            return getOption<T>(effectName + "." + paramName, defaultValue);
        }

        bool        hasOption(const std::string& option) const;
        bool        hasConfigChanged();
        void        reload();
        std::string getConfigFilePath() const { return configFilePath; }

        std::unordered_map<std::string, std::string> getEffectDefinitions() const;
        std::map<std::string, std::string>           getOptionsWithPrefix(const std::string& prefix) const;

    private:
        std::unordered_map<std::string, std::string> options;
        std::string                                  configFilePath;
        FileStamp                                    loadedStamp;
        FileStamp                                    pendingStamp;
        std::shared_ptr<const Config>                pFallback;

        bool load(const std::string& path);

        static bool parseValue(const std::string& text, int32_t& result);
        static bool parseValue(const std::string& text, uint32_t& result);
        static bool parseValue(const std::string& text, float& result);
        static bool parseValue(const std::string& text, bool& result);
        static bool parseValue(const std::string& text, std::string& result);
        static bool parseValue(const std::string& text, std::vector<std::string>& result);
    };
} // namespace vkBasalt

#endif // CONFIG_HPP_INCLUDED
