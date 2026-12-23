#include "effect_catalog.hpp"

#include <algorithm>
#include <cctype>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <set>

#include "config_serializer.hpp"
#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        std::set<std::string> unsupportedFiles()
        {
            std::set<std::string> files;
            const char*           directory = std::getenv("VOIDSTRAP_RESHADE_DIR");
            if (directory == nullptr)
                return files;
            const std::filesystem::path root = directory;
            std::ifstream               list(root / ".voidstrap-unsupported");
            for (std::string line; std::getline(list, line);)
                if (!line.empty() && line[0] != '#')
                    files.insert((root / "Shaders" / line).lexically_normal().string());
            return files;
        }

        std::string configSafe(std::string name)
        {
            for (char& character : name)
                if (character == ':' || character == '=' || character == '"' || character == '#')
                    character = '_';
            return name;
        }

        size_t voidstrapPrefixLength(const std::string& name)
        {
            if (name.compare(0, 2, "rs") != 0)
                return 0;
            size_t end = 2;
            while (end < name.size() && std::isdigit(static_cast<unsigned char>(name[end])))
                end++;
            return end > 2 && end < name.size() && name[end] == '_' ? end + 1 : 0;
        }
    } // namespace

    bool isVoidstrapEntry(const std::string& name)
    {
        return voidstrapPrefixLength(name) != 0;
    }

    std::string displayName(const std::string& name)
    {
        return name.substr(voidstrapPrefixLength(name));
    }

    std::vector<std::string> findShaderFiles()
    {
        std::vector<std::string> files;
        const auto               unsupported = unsupportedFiles();
        const auto               paths       = ConfigSerializer::shaderSearchPaths();
        for (const auto& directory : paths->shaders)
        {
            std::error_code          error;
            std::vector<std::string> found;
            for (std::filesystem::directory_iterator entry(directory, error), end; !error && entry != end; entry.increment(error))
            {
                std::error_code   typeError;
                const std::string path = entry->path().lexically_normal().string();
                if (toLower(entry->path().extension().string()) == ".fx" && entry->is_regular_file(typeError) && unsupported.count(path) == 0)
                    found.push_back(path);
            }
            std::sort(found.begin(), found.end());
            files.insert(files.end(), found.begin(), found.end());
        }
        return files;
    }

    std::vector<AvailableEffect> findAvailableEffects(const Config& config)
    {
        std::vector<AvailableEffect> effects;
        std::set<std::string>        names;
        std::set<std::string>        paths;
        const auto add = [&](const std::string& name, const std::string& path) {
            names.insert(name);
            paths.insert(path);
            effects.push_back({name, path, toLower(name)});
        };

        for (const auto& [name, path] : config.getEffectDefinitions())
            if (!isVoidstrapEntry(name))
                add(name, path);

        for (const auto& path : findShaderFiles())
        {
            if (paths.count(path) != 0)
                continue;
            const std::filesystem::path file = path;
            const std::string           stem = configSafe(file.stem().string());
            std::string                 name = stem;
            if (names.count(name) != 0)
                name = stem + " [" + configSafe(file.parent_path().filename().string()) + "]";
            for (int copy = 2; names.count(name) != 0; copy++)
                name = stem + " [" + std::to_string(copy) + "]";
            add(name, path);
        }
        std::sort(effects.begin(), effects.end(), [](const AvailableEffect& a, const AvailableEffect& b) { return a.searchText < b.searchText; });
        return effects;
    }
} // namespace vkBasalt
