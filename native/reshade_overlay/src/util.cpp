#include "util.hpp"

#include <algorithm>
#include <cctype>
#include <cerrno>
#include <climits>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <locale>
#include <unistd.h>

namespace vkBasalt
{
    bool menuIsOff()
    {
        static const bool off = [] {
            const char* value = std::getenv("VOIDSTRAP_RESHADE_MENU");
            return value != nullptr && std::strcmp(value, "0") == 0;
        }();
        return off;
    }

    bool containsCString(const std::vector<const char*>& strings, const char* wanted)
    {
        return std::any_of(strings.begin(), strings.end(), [wanted](const char* text) { return std::strcmp(text, wanted) == 0; });
    }

    void addUniqueCString(std::vector<const char*>& stringVector, const char* addString)
    {
        if (!containsCString(stringVector, addString))
            stringVector.push_back(addString);
    }

    std::string toLower(std::string text)
    {
        std::transform(text.begin(), text.end(), text.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
        return text;
    }

    std::string trimmed(const std::string& text)
    {
        const size_t start = text.find_first_not_of(" \t\r\n");
        if (start == std::string::npos)
            return "";
        return text.substr(start, text.find_last_not_of(" \t\r\n") - start + 1);
    }

    bool parseConfigLine(const std::string& line, std::string& key, std::string& value)
    {
        std::string  parts[2];
        size_t       keptLength[2] = {0, 0};
        size_t       part          = 0;
        bool         inQuotes      = false;

        for (char c : line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                keptLength[part] = parts[part].size();
                continue;
            }
            if (!inQuotes)
            {
                if (c == '#')
                    break;
                if (c == '=' && part == 0)
                {
                    part = 1;
                    continue;
                }
                if (c == ' ' || c == '\t' || c == '\r')
                {
                    if (!parts[part].empty())
                        parts[part] += ' ';
                    continue;
                }
            }
            parts[part] += c;
            keptLength[part] = parts[part].size();
        }

        for (size_t i = 0; i < 2; i++)
            parts[i].resize(keptLength[i]);
        if (parts[0].empty() || parts[1].empty())
            return false;
        key   = parts[0];
        value = parts[1];
        return true;
    }

    std::string quoteConfigText(const std::string& text)
    {
        std::string clean;
        for (char c : text)
            if (c != '"' && c != '\n' && c != '\r')
                clean += c;
        if (clean.find_first_of(" \t#=") == std::string::npos)
            return clean;
        return '"' + clean + '"';
    }

    bool parseNumber(const std::string& text, int32_t& result)
    {
        errno            = 0;
        char*      end   = nullptr;
        const long value = std::strtol(text.c_str(), &end, 10);
        if (end == text.c_str() || errno == ERANGE || value < INT32_MIN || value > INT32_MAX)
            return false;
        result = static_cast<int32_t>(value);
        return true;
    }

    bool parseNumber(const std::string& text, uint32_t& result)
    {
        errno                      = 0;
        char*               end    = nullptr;
        const unsigned long value  = std::strtoul(text.c_str(), &end, 10);
        if (end == text.c_str() || errno == ERANGE || value > UINT32_MAX || text.find('-') != std::string::npos)
            return false;
        result = static_cast<uint32_t>(value);
        return true;
    }

    bool parseNumber(const std::string& text, float& result)
    {
        std::stringstream stream(text);
        stream.imbue(std::locale::classic());
        float value = 0.0f;
        stream >> value;
        if (stream.fail() || !std::isfinite(value))
            return false;
        std::string rest;
        stream >> rest;
        if (!rest.empty() && rest != "f")
            return false;
        result = value;
        return true;
    }

    bool parseBoolean(const std::string& text, bool& result)
    {
        const std::string value = toLower(text);
        if (value == "true" || value == "1" || value == "on" || value == "yes")
            result = true;
        else if (value == "false" || value == "0" || value == "off" || value == "no")
            result = false;
        else
            return false;
        return true;
    }

    std::vector<std::string> splitList(const std::string& text)
    {
        std::vector<std::string> items;
        std::stringstream        stream(text);
        for (std::string item; std::getline(stream, item, ':');)
        {
            item = trimmed(item);
            if (!item.empty())
                items.push_back(item);
        }
        return items;
    }

    bool writeFileAtomically(const std::string& path, const std::string& contents)
    {
        std::error_code error;
        std::filesystem::create_directories(std::filesystem::path(path).parent_path(), error);

        const std::filesystem::path resolved  = std::filesystem::weakly_canonical(path, error);
        const std::string           target    = error || resolved.empty() ? path : resolved.string();
        const std::string           temporary = target + ".tmp" + std::to_string(getpid());

        std::ofstream file(temporary, std::ios::binary | std::ios::trunc);
        file << contents;
        file.close();
        if (file.fail() || std::rename(temporary.c_str(), target.c_str()) != 0)
        {
            std::remove(temporary.c_str());
            return false;
        }
        return true;
    }
} // namespace vkBasalt
