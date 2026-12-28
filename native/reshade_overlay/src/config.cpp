#include "config.hpp"
#include "config_paths.hpp"

#include <cstdlib>
#include <fstream>
#include <sys/stat.h>

#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        std::vector<std::string> baseConfigPaths()
        {
            std::vector<std::string> paths;
            if (menuIsOff())
                return paths;
            const char* home = std::getenv("HOME");

            const auto addUserPath = [&](const char* variable, const char* folderInHome) {
                const char* directory = std::getenv(variable);
                if (directory && *directory)
                    paths.push_back(std::string(directory) + "/voidstrap-reshade/vkBasalt.conf");
                else if (home && *home)
                    paths.push_back(std::string(home) + folderInHome + "/voidstrap-reshade/vkBasalt.conf");
            };
            addUserPath("XDG_CONFIG_HOME", "/.config");
            addUserPath("XDG_DATA_HOME", "/.local/share");
            paths.push_back(std::string(SYSCONFDIR) + "/vkBasalt-overlay.conf");
            paths.push_back(std::string(SYSCONFDIR) + "/voidstrap-reshade/vkBasalt.conf");
            paths.push_back(std::string(DATADIR) + "/voidstrap-reshade/vkBasalt.conf");
            return paths;
        }
    } // namespace

    FileStamp stampOf(const std::string& path)
    {
        struct stat status;
        if (path.empty() || stat(path.c_str(), &status) != 0)
            return {};
        return {status.st_mtim.tv_sec, status.st_mtim.tv_nsec, static_cast<uint64_t>(status.st_size), static_cast<uint64_t>(status.st_ino)};
    }

    Config::Config()
    {
        for (const auto& path : baseConfigPaths())
        {
            if (!load(path))
                continue;
            Logger::info("base config: " + path);
            return;
        }
        Logger::warn("no vkBasalt.conf found, using the defaults");
    }

    Config::Config(const std::string& path)
    {
        configFilePath = path;
        if (load(path))
            Logger::info("config: " + path);
        else
            Logger::err("could not read the config: " + path);
    }

    bool Config::load(const std::string& path)
    {
        const FileStamp stamp = stampOf(path);
        std::ifstream   file(path);
        if (!file.good())
            return false;

        std::unordered_map<std::string, std::string> loaded;
        std::string                                  key;
        std::string                                  value;
        for (std::string line; std::getline(file, line);)
        {
            if (!parseConfigLine(line, key, value))
                continue;
            Logger::info(key + " = " + value);
            loaded[key] = value;
        }
        options        = std::move(loaded);
        configFilePath = path;
        loadedStamp    = stamp;
        pendingStamp   = stamp;
        return true;
    }

    bool Config::hasOption(const std::string& option) const
    {
        return options.find(option) != options.end() || (pFallback && pFallback->hasOption(option));
    }

    bool Config::hasConfigChanged()
    {
        const FileStamp current = stampOf(configFilePath);
        if (current == FileStamp{} || current == loadedStamp)
            return false;

        const bool settled = current == pendingStamp;
        pendingStamp       = current;
        return settled;
    }

    void Config::reload()
    {
        if (configFilePath.empty())
            return;
        if (load(configFilePath))
            Logger::info("reloaded the config: " + configFilePath);
        else
            Logger::err("could not reload the config: " + configFilePath);
    }

    bool Config::parseValue(const std::string& text, int32_t& result)
    {
        return parseNumber(text, result);
    }

    bool Config::parseValue(const std::string& text, uint32_t& result)
    {
        return parseNumber(text, result);
    }

    bool Config::parseValue(const std::string& text, float& result)
    {
        return parseNumber(text, result);
    }

    bool Config::parseValue(const std::string& text, bool& result)
    {
        return parseBoolean(text, result);
    }

    bool Config::parseValue(const std::string& text, std::string& result)
    {
        result = text;
        return true;
    }

    bool Config::parseValue(const std::string& text, std::vector<std::string>& result)
    {
        result = splitList(text);
        return true;
    }

    std::unordered_map<std::string, std::string> Config::getEffectDefinitions() const
    {
        std::unordered_map<std::string, std::string> effects;
        for (const auto& [key, value] : options)
            if (value.size() > 3 && value.compare(value.size() - 3, 3, ".fx") == 0)
                effects[key] = value;
        return effects;
    }

    std::map<std::string, std::string> Config::getOptionsWithPrefix(const std::string& prefix) const
    {
        auto found = pFallback ? pFallback->getOptionsWithPrefix(prefix) : std::map<std::string, std::string>();
        for (const auto& [option, value] : options)
            if (option.starts_with(prefix))
                found[option.substr(prefix.size())] = value;
        return found;
    }
} // namespace vkBasalt
