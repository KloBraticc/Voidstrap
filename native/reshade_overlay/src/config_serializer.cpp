#include "config_serializer.hpp"
#include "logger.hpp"
#include "util.hpp"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <set>

namespace vkBasalt
{
    namespace
    {
        constexpr int maxAutoApplyDelay = 5000;

        std::mutex& searchPathsMutex()
        {
            static std::mutex* const mutex = new std::mutex();
            return *mutex;
        }

        std::shared_ptr<const ShaderSearchPaths>& cachedSearchPaths()
        {
            static auto* const paths = new std::shared_ptr<const ShaderSearchPaths>();
            return *paths;
        }

        std::string joinEffects(const std::vector<std::string>& effects)
        {
            std::string result;
            for (const auto& effect : effects)
                result += (result.empty() ? "" : ":") + effect;
            return result;
        }

        std::string configEntry(const std::string& key, const std::string& value)
        {
            return quoteConfigText(key) + " = " + quoteConfigText(value) + "\n";
        }

        std::vector<std::pair<std::string, std::string>> describeSettings(const VkBasaltSettings& settings)
        {
            const auto text = [](bool value) { return value ? "true" : "false"; };
            return {
                {"overlayBlockInput", text(settings.overlayBlockInput)},
                {"autoApply", text(settings.autoApply)},
                {"autoApplyDelay", std::to_string(settings.autoApplyDelay)},
                {"toggleKey", settings.toggleKey},
                {"reloadKey", settings.reloadKey},
                {"overlayKey", settings.overlayKey},
                {"enableOnLaunch", text(settings.enableOnLaunch)},
                {"depthCapture", settings.depthCapture ? "on" : "off"},
                {"showDebugWindow", text(settings.showDebugWindow)},
            };
        }

        std::vector<std::string> readLines(const std::string& path)
        {
            std::vector<std::string> lines;
            std::ifstream            file(path);
            for (std::string line; std::getline(file, line);)
                lines.push_back(line);
            return lines;
        }

        bool writeShaderManagerConfig(const ShaderManagerConfig& config)
        {
            const std::string baseDir = ConfigSerializer::getBaseConfigDir();
            if (baseDir.empty())
            {
                Logger::err("Could not determine config directory");
                return false;
            }

            std::string contents = "# Shader Manager configuration\n"
                                   "# Parent directories are scanned recursively for Shaders/ and Textures/ subdirs\n\n"
                                   "# Parent directories (user-added)\n";
            for (const auto& dir : config.parentDirectories)
                contents += configEntry("parentDir", dir);
            contents += "\n# Discovered shader paths (auto-generated on scan)\n";
            for (const auto& path : config.discoveredShaderPaths)
                contents += configEntry("shaderPath", path);
            contents += "\n# Discovered texture paths (auto-generated on scan)\n";
            for (const auto& path : config.discoveredTexturePaths)
                contents += configEntry("texturePath", path);

            const std::string configPath = baseDir + "/shader_manager.conf";
            if (!writeFileAtomically(configPath, contents))
            {
                Logger::err("could not write the shader manager config: " + configPath);
                return false;
            }
            Logger::info("Saved shader manager config to: " + configPath);
            return true;
        }
    } // namespace

    std::string ConfigSerializer::getBaseConfigDir()
    {
        if (menuIsOff())
            return "";

        const char* xdgConfig = std::getenv("XDG_CONFIG_HOME");
        if (xdgConfig && *xdgConfig)
            return std::string(xdgConfig) + "/voidstrap-reshade";

        const char* home = std::getenv("HOME");
        if (home && *home)
            return std::string(home) + "/.config/voidstrap-reshade";

        return "";
    }

    std::string ConfigSerializer::getConfigsDir()
    {
        const std::string baseDir = getBaseConfigDir();
        return baseDir.empty() ? "" : baseDir + "/configs";
    }

    bool ConfigSerializer::isValidConfigName(const std::string& configName)
    {
        return !configName.empty() && configName[0] != '.' && configName.size() < 200
               && configName.find_first_of("/\n\r") == std::string::npos;
    }

    std::vector<std::string> ConfigSerializer::listConfigs()
    {
        std::vector<std::string> configs;
        std::error_code          error;
        for (std::filesystem::directory_iterator entry(getConfigsDir(), error), end; !error && entry != end; entry.increment(error))
            if (entry->path().extension() == ".conf")
                configs.push_back(entry->path().stem().string());

        std::sort(configs.begin(), configs.end());
        return configs;
    }

    bool ConfigSerializer::saveConfig(
        const std::string& configName,
        const std::vector<std::string>& effects,
        const std::vector<std::string>& disabledEffects,
        const std::vector<ConfigParam>& params,
        const std::map<std::string, std::string>& effectPaths,
        const std::vector<PreprocessorDefinition>& preprocessorDefs)
    {
        const std::string configsDir = getConfigsDir();
        if (configsDir.empty() || !isValidConfigName(configName))
        {
            Logger::err("cannot save a config named " + configName);
            return false;
        }

        std::map<std::string, std::string> sections;
        for (const auto& [effectName, path] : effectPaths)
            if (!path.empty())
                sections[effectName] += configEntry(effectName, path);
        for (const auto& param : params)
            sections[param.effectName] += configEntry(param.effectName + "." + param.paramName, param.value);
        for (const auto& def : preprocessorDefs)
            sections[def.effectName] += configEntry(def.effectName + "@" + def.name, def.value);

        std::string contents;
        for (const auto& [effectName, entries] : sections)
            contents += "# " + effectName + "\n" + entries + "\n";
        contents += "effects = " + quoteConfigText(joinEffects(effects)) + "\n";
        if (!disabledEffects.empty())
            contents += "disabledEffects = " + quoteConfigText(joinEffects(disabledEffects)) + "\n";

        const std::string filePath = configsDir + "/" + configName + ".conf";
        if (!writeFileAtomically(filePath, contents))
        {
            Logger::err("could not write the config: " + filePath);
            return false;
        }
        Logger::info("Saved config to: " + filePath);
        return true;
    }

    bool ConfigSerializer::deleteConfig(const std::string& configName)
    {
        const std::string configsDir = getConfigsDir();
        if (configsDir.empty() || !isValidConfigName(configName))
            return false;

        const std::string filePath = configsDir + "/" + configName + ".conf";
        if (std::remove(filePath.c_str()) == 0)
        {
            Logger::info("Deleted config: " + filePath);
            return true;
        }
        Logger::err("Failed to delete config: " + filePath);
        return false;
    }

    std::string ConfigSerializer::getDefaultConfigPath()
    {
        const std::string baseDir = getBaseConfigDir();
        return baseDir.empty() ? "" : baseDir + "/default_config";
    }

    bool ConfigSerializer::setDefaultConfig(const std::string& configName)
    {
        const std::string path = getDefaultConfigPath();
        if (path.empty() || !writeFileAtomically(path, configName))
        {
            Logger::err("could not write the default config file: " + path);
            return false;
        }
        Logger::info("Set default config: " + configName);
        return true;
    }

    std::string ConfigSerializer::getDefaultConfig()
    {
        const auto lines = readLines(getDefaultConfigPath());
        return lines.empty() ? "" : trimmed(lines.front());
    }

    VkBasaltSettings ConfigSerializer::loadSettings()
    {
        VkBasaltSettings settings;
        std::string      key;
        std::string      value;
        for (const auto& line : readLines(getBaseConfigDir() + "/vkBasalt.conf"))
        {
            if (!parseConfigLine(line, key, value))
                continue;

            bool valid = true;
            if (key == "overlayBlockInput")
                valid = parseBoolean(value, settings.overlayBlockInput);
            else if (key == "toggleKey")
                settings.toggleKey = value;
            else if (key == "reloadKey")
                settings.reloadKey = value;
            else if (key == "overlayKey")
                settings.overlayKey = value;
            else if (key == "enableOnLaunch")
                valid = parseBoolean(value, settings.enableOnLaunch);
            else if (key == "depthCapture")
                valid = parseBoolean(value, settings.depthCapture);
            else if (key == "autoApply")
                valid = parseBoolean(value, settings.autoApply);
            else if (key == "autoApplyDelay")
                valid = parseNumber(value, settings.autoApplyDelay);
            else if (key == "showDebugWindow")
                valid = parseBoolean(value, settings.showDebugWindow);
            if (!valid)
                Logger::warn("ignoring the invalid setting " + key + ": " + value);
        }
        settings.autoApplyDelay = std::clamp(settings.autoApplyDelay, 0, maxAutoApplyDelay);
        return settings;
    }

    bool ConfigSerializer::saveSettings(const VkBasaltSettings& settings)
    {
        const std::string baseDir = getBaseConfigDir();
        if (baseDir.empty())
        {
            Logger::err("Could not determine config directory");
            return false;
        }

        const std::string configPath = baseDir + "/vkBasalt.conf";
        auto              lines      = readLines(configPath);
        if (lines.empty())
            lines.push_back("# vkBasalt configuration");

        const auto entries = describeSettings(settings);
        std::set<std::string> written;
        for (auto& line : lines)
        {
            std::string key;
            std::string value;
            if (!parseConfigLine(line, key, value))
                continue;
            const auto entry = std::find_if(entries.begin(), entries.end(), [&key](const auto& candidate) { return candidate.first == key; });
            if (entry == entries.end())
                continue;
            written.insert(key);
            if (trimmed(value) != entry->second)
                line = entry->first + " = " + quoteConfigText(entry->second);
        }
        for (const auto& [key, value] : entries)
            if (!written.count(key))
                lines.push_back(key + " = " + quoteConfigText(value));

        std::string contents;
        for (const auto& line : lines)
            contents += line + "\n";
        if (!writeFileAtomically(configPath, contents))
        {
            Logger::err("could not write the settings: " + configPath);
            return false;
        }
        Logger::info("Saved settings to: " + configPath);
        return true;
    }

    void ConfigSerializer::ensureConfigExists()
    {
        const std::string baseDir = getBaseConfigDir();
        if (baseDir.empty())
            return;

        std::error_code error;
        if (std::filesystem::exists(baseDir + "/vkBasalt.conf", error) || error)
            return;
        if (saveSettings({}))
            Logger::info("Created default vkBasalt.conf");
    }

    void ConfigSerializer::scanForShaders(const std::string& directory, ShaderManagerConfig& config)
    {
        const std::filesystem::path root       = std::filesystem::path(directory).lexically_normal();
        const std::string           rootName   = toLower((root.has_filename() ? root : root.parent_path()).filename().string());
        const auto                  addFolder  = [&](const std::filesystem::path& folder) {
            bool inShaders  = rootName == "shaders";
            bool inTextures = rootName == "textures";
            for (const auto& part : folder.lexically_relative(root))
            {
                const std::string name = toLower(part.string());
                inShaders |= name == "shaders";
                inTextures |= name == "textures";
            }
            auto* target = inShaders ? &config.discoveredShaderPaths : inTextures ? &config.discoveredTexturePaths : nullptr;
            if (target != nullptr && std::find(target->begin(), target->end(), folder.string()) == target->end())
                target->push_back(folder.string());
        };

        std::error_code error;
        if (!std::filesystem::is_directory(root, error))
            return;
        addFolder(root);
        for (std::filesystem::recursive_directory_iterator entry(root, std::filesystem::directory_options::skip_permission_denied, error), end;
             !error && entry != end;
             entry.increment(error))
        {
            std::error_code typeError;
            if (entry->is_directory(typeError) && !typeError)
                addFolder(entry->path());
        }
        if (error)
            Logger::warn("could not finish scanning " + directory + ": " + error.message());
    }

    ShaderManagerConfig ConfigSerializer::loadShaderManagerConfig()
    {
        ShaderManagerConfig config;
        const std::string   baseDir = getBaseConfigDir();
        if (baseDir.empty())
            return config;

        const std::string configPath = baseDir + "/shader_manager.conf";
        std::error_code   error;
        if (!std::filesystem::exists(configPath, error))
        {
            const std::string defaultReshadeDir = baseDir + "/reshade";
            std::filesystem::create_directories(defaultReshadeDir + "/Shaders", error);
            std::filesystem::create_directories(defaultReshadeDir + "/Textures", error);

            config.parentDirectories.push_back(defaultReshadeDir);
            scanForShaders(defaultReshadeDir, config);
            writeShaderManagerConfig(config);
            return config;
        }

        std::string key;
        std::string value;
        for (const auto& line : readLines(configPath))
        {
            if (!parseConfigLine(line, key, value))
                continue;
            if (key == "parentDir")
                config.parentDirectories.push_back(value);
            else if (key == "shaderPath")
                config.discoveredShaderPaths.push_back(value);
            else if (key == "texturePath")
                config.discoveredTexturePaths.push_back(value);
        }
        return config;
    }

    bool ConfigSerializer::saveShaderManagerConfig(const ShaderManagerConfig& config)
    {
        forgetShaderSearchPaths();
        return writeShaderManagerConfig(config);
    }

    std::shared_ptr<const ShaderSearchPaths> ConfigSerializer::shaderSearchPaths()
    {
        std::lock_guard<std::mutex> lock(searchPathsMutex());
        auto&                       cached = cachedSearchPaths();
        if (cached)
            return cached;

        ShaderManagerConfig found;
        const char*         voidstrapDir = std::getenv("VOIDSTRAP_RESHADE_DIR");
        if (voidstrapDir && *voidstrapDir)
            scanForShaders(voidstrapDir, found);

        const auto addMissing = [](std::vector<std::string>& target, const std::vector<std::string>& paths) {
            for (const auto& path : paths)
                if (std::find(target.begin(), target.end(), path) == target.end())
                    target.push_back(path);
        };
        const ShaderManagerConfig added = loadShaderManagerConfig();
        addMissing(found.discoveredShaderPaths, added.discoveredShaderPaths);
        addMissing(found.discoveredTexturePaths, added.discoveredTexturePaths);

        cached = std::make_shared<const ShaderSearchPaths>(
            ShaderSearchPaths{std::move(found.discoveredShaderPaths), std::move(found.discoveredTexturePaths)});
        return cached;
    }

    void ConfigSerializer::forgetShaderSearchPaths()
    {
        std::lock_guard<std::mutex> lock(searchPathsMutex());
        cachedSearchPaths().reset();
    }

} // namespace vkBasalt
