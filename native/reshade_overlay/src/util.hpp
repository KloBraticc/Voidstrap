#ifndef UTIL_HPP_INCLUDED
#define UTIL_HPP_INCLUDED

#include <cstdint>
#include <string>
#include <sstream>
#include <vector>

namespace vkBasalt
{
    bool containsCString(const std::vector<const char*>& strings, const char* wanted);
    void addUniqueCString(std::vector<const char*>& stringVector, const char* addString);

    std::string toLower(std::string text);
    std::string trimmed(const std::string& text);

    bool parseConfigLine(const std::string& line, std::string& key, std::string& value);
    std::string quoteConfigText(const std::string& text);

    bool parseNumber(const std::string& text, int32_t& result);
    bool parseNumber(const std::string& text, uint32_t& result);
    bool parseNumber(const std::string& text, float& result);
    bool parseBoolean(const std::string& text, bool& result);
    std::vector<std::string> splitList(const std::string& text);

    bool writeFileAtomically(const std::string& path, const std::string& contents);

    // Voidstrap turns the menu off when it only uses the layer for its own
    // effects. The menu's keys and its settings folder are then left alone.
    bool menuIsOff();

    template<typename T>
    std::string convertToString(T object)
    {
        std::stringstream ss;
        ss << object;
        return ss.str();
    }
} // namespace vkBasalt

#endif // UTIL_HPP_INCLUDED
